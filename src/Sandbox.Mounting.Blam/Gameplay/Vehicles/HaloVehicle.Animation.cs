using System;
using Halo;
using Halo.Combat;
using Halo.Data;
using Halo.Vehicles;

using HaloShared;

namespace HaloWeapons;

// The vehicle's model posed as Halo does, from halo1sbox's Vehicle.Animation: a base animation (idle, opening or closing), then overlays.
// Overlays are object functions, firing, acceleration, the aiming screen, steering, roll, throttle, velocity, wheels and suspension.
// A new animation state blends in over 6 ticks. Every input is synced or derived the same on each machine, so all see the same pose.
public sealed partial class HaloVehicle {
	enum AnimationState { None, Idle, Opening, Closing }

	// The world direction the gunner looks, set by the host from their controls; zero for none.
	[Sync( SyncFlags.FromHost )] public Vector3 GunAimDirection { get; set; }

	// The drawn aim relative to the vehicle, in degrees with s&box pitch (down positive).
	public float AimYaw { get; private set; }
	public float AimPitch { get; private set; }

	VehicleGraphData _graph;
	string _graphFor;
	AnimationState _animationState;
	VehicleAnimationClip _baseClip;
	int _baseFrame;

	VehicleAnimationClip _fireClip;
	int _fireFrame;

	Transform[] _interpolationFrom;
	int _interpolationIndex;
	int _interpolationCount;

	bool _hadDriver;

	Transform[] _locals = Array.Empty<global::Transform>();
	Transform[] _drawnLocals = Array.Empty<global::Transform>();
	Transform[] _drawnPose;
	float _drawnPoseTime = -1;

	// The model space node transforms this frame, computed once a frame; seats, muzzles and cameras can read them.
	public Transform[] CurrentPose {
		get {
			var def = Definition;
			if ( def is null ) return Array.Empty<global::Transform>();
			if ( _drawnPose is null || _drawnPoseTime != Time.Now || _drawnPose.Length != def.NodeCount ) {
				_drawnPoseTime = Time.Now;
				_drawnPose = def.PoseFromLocals( ComputeLocals(), _drawnPose );
			}
			return _drawnPose;
		}
	}

	// A marker as drawn this frame, in the world; the model root if the model lacks it.
	public Transform PosedMarker( string name, int instance = 0 ) {
		var def = Definition;
		var root = _renderer.IsValid() ? _renderer.WorldTransform : WorldTransform;
		var marker = def?.Marker( name, instance );
		return marker is null ? root : root.ToWorld( VehicleDefinition.MarkerTransform( marker, CurrentPose ) );
	}

	VehicleGraphData Graph {
		get {
			var graph = Definition?.Tag.AnimationGraph;
			if ( _graphFor != graph ) {
				_graphFor = graph;
				_graph = VehicleGraphData.For( graph, Definition?.Weapon?.Label );
			}
			return _graph;
		}
	}

	readonly Dictionary<string, VehicleAnimationClip> _clips = new();
	string _clipsFor;

	VehicleAnimationClip Clip( string animation ) {
		if ( animation is null ) return null;
		var graph = Definition?.Tag.AnimationGraph;
		if ( _clipsFor != graph ) {
			_clipsFor = graph;
			_clips.Clear();
		}
		if ( _clips.TryGetValue( animation, out var clip ) ) return clip;
		clip = VehicleAnimationClip.Load( graph, animation );
		_clips[animation] = clip;
		return clip;
	}

	// A new state blends from the current pose over 6 ticks, except the first idle.
	void SetAnimationState( AnimationState state ) {
		if ( state == _animationState ) return;
		var graph = Graph;
		_baseClip = state switch {
			AnimationState.Idle => Clip( graph?.Idle ),
			AnimationState.Opening => Clip( graph?.Opening ),
			AnimationState.Closing => Clip( graph?.Closing ),
			_ => null,
		};
		_baseFrame = 0;

		if ( _animationState != AnimationState.None && _drawnLocals.Length > 0 ) {
			_interpolationFrom = _drawnLocals.ToArray();
			_interpolationIndex = 0;
			_interpolationCount = 6;
		}
		_animationState = state;
	}

	// One Halo tick of the base animation, aiming, the fire overlay and the state blend.
	void TickAnimation() {
		var graph = Graph;

		// Closed while a driver sits in it (the Banshee's canopy), open once they leave.
		var closed = DriverSeated;
		if ( _animationState == AnimationState.None ) {
			SetAnimationState( AnimationState.Idle );
			_hadDriver = closed;
			if ( closed && Clip( graph?.Closing ) is { } shut ) {
				SetAnimationState( AnimationState.Closing );
				_interpolationCount = 0;
				_baseFrame = shut.FrameCount - 1;
			}
		}

		if ( closed != _hadDriver ) {
			_hadDriver = closed;
			var next = closed ? AnimationState.Closing : AnimationState.Opening;
			if ( Clip( closed ? graph?.Closing : graph?.Opening ) is not null )
				SetAnimationState( next );
		}

		// Idle loops, opening and closing hold their last frame.
		if ( _baseClip is not null ) {
			_baseFrame++;
			if ( _baseFrame >= _baseClip.FrameCount )
				_baseFrame = _animationState == AnimationState.Idle ? 0 : _baseClip.FrameCount - 1;
		}

		TickAiming();

		if ( _fireClip is not null && ++_fireFrame >= _fireClip.FrameCount )
			_fireClip = null;

		if ( _interpolationCount > 0 && ++_interpolationIndex >= _interpolationCount )
			_interpolationCount = 0;
	}

	// The fire-1 or fire-2 overlay on a shot, such as the Scorpion's cannon recoil.
	void StartFireOverlay( int trigger ) {
		var graph = Graph;
		var clip = Clip( trigger == 0 ? graph?.Fire1 : graph?.Fire2 );
		if ( clip is null ) return;
		_fireClip = clip;
		_fireFrame = 0;
	}

	(float Yaw, float Pitch) RelativeAim( float fraction ) {
		if ( _aimingVector == Vector3.Zero ) return (0, 0);
		var aim = Vector3.Lerp( _previousAimingVector, _aimingVector, fraction ).Normal;

		// Relative to the vehicle as drawn this frame, between its ticks like the aim; against the last tick's rotation the gun
		// was off by the vehicle's turn since then and snapped back each tick (jitter while turning).
		var drawn = Renderer.IsValid() ? Renderer.WorldRotation : WorldRotation;
		return Euler( drawn.Inverse * aim );
	}

	// aiming

	Vector3 _aimingVector;
	Vector3 _previousAimingVector;
	Vector3 _aimingVelocity;

	// The aim turns toward the gunner's look, else straight ahead, within the tag's velocity and acceleration limits.
	// So the Warthog's chaingun trails a fast turn and swings forward once its gunner leaves; with no limits it snaps.
	void TickAiming() {
		var rotation = WorldRotation;
		if ( _aimingVector == Vector3.Zero ) _aimingVector = rotation.Forward;
		_previousAimingVector = _aimingVector;

		var desired = GunnerSeated && GunAimDirection.LengthSquared > 0.0001f ? GunAimDirection.Normal : rotation.Forward;

		var graph = Graph;
		if ( graph?.AimStill is null || Definition?.Tag is not { } tag ) {
			_aimingVector = desired;
			_aimingVelocity = Vector3.Zero;
			return;
		}

		var screen = graph.AimingScreen;
		var bounds = (X0: -screen.NegativeYawFrames * screen.NegativeYawDelta, X1: screen.PositiveYawFrames * screen.PositiveYawDelta,
			Y0: -screen.NegativePitchFrames * screen.NegativePitchDelta, Y1: screen.PositivePitchFrames * screen.PositivePitchDelta);
		var velocityLimit = tag.AimingVelocityMaximum.DegreeToRadian() / HaloUnits.TicksPerSecond;
		var accelerationLimit = tag.AimingAccelerationMaximum.DegreeToRadian() / (HaloUnits.TicksPerSecond * HaloUnits.TicksPerSecond);

		if ( velocityLimit == 0 && accelerationLimit == 0 ) {
			var (yaw, pitch) = Euler( rotation.Inverse * desired );
			_aimingVector = rotation * FromEuler( Math.Clamp( yaw, bounds.X0, bounds.X1 ), Math.Clamp( pitch, bounds.Y0, bounds.Y1 ) );
			_aimingVelocity = Vector3.Zero;
			return;
		}

		EulerAimingUpdate( rotation, ref _aimingVector, desired, ref _aimingVelocity, bounds, velocityLimit, accelerationLimit );
	}

	// Yaw left positive, pitch up positive.
	static (float Yaw, float Pitch) Euler( Vector3 v ) => (MathF.Atan2( v.y, v.x ), MathF.Atan2( v.z, MathF.Sqrt( v.x * v.x + v.y * v.y ) ));

	static Vector3 FromEuler( float yaw, float pitch ) => new( MathF.Cos( yaw ) * MathF.Cos( pitch ), MathF.Sin( yaw ) * MathF.Cos( pitch ), MathF.Sin( pitch ) );

	// Steps the vehicle relative aim one tick toward the desired aim, clipped to the bounds.
	// Each axis accelerates, coasts at the velocity limit, then decelerates to stop on target; the quicker axis waits for the other.
	static void EulerAimingUpdate( Rotation orientation, ref Vector3 aimingVector, Vector3 desiredAimingVector, ref Vector3 aimingVelocity,
		(float X0, float X1, float Y0, float Y1) bounds, float velocityLimit, float accelerationLimit ) {
		const float Tau = MathF.PI * 2;
		var inverse = orientation.Inverse;
		var local = inverse * aimingVector;
		var yawWraps = bounds.X1 - bounds.X0 - Tau > -0.0001f;
		var (yaw, pitch) = Euler( local );
		var (desiredYaw, desiredPitch) = Euler( inverse * desiredAimingVector );

		var yawInBounds = true;
		if ( yawWraps ) {
			if ( desiredYaw < bounds.X0 ) desiredYaw += Tau;
			else if ( desiredYaw > bounds.X1 ) desiredYaw -= Tau;
		}
		else if ( desiredYaw < bounds.X0 || desiredYaw > bounds.X1 ) {
			desiredYaw = Math.Clamp( desiredYaw, bounds.X0, bounds.X1 );
			yawInBounds = false;
		}

		var clampedDesired = desiredAimingVector;
		if ( desiredPitch < bounds.Y0 || desiredPitch > bounds.Y1 || !yawInBounds ) {
			desiredPitch = Math.Clamp( desiredPitch, bounds.Y0, bounds.Y1 );
			clampedDesired = (orientation * FromEuler( desiredYaw, desiredPitch )).Normal;
		}

		float yawVelocity = 0, pitchVelocity = 0;
		var speed = aimingVelocity.Length;
		if ( speed != 0 ) {
			var (rotatedYaw, rotatedPitch) = Euler( RotateAboutAxis( local, aimingVelocity / speed, MathF.Sin( speed ), MathF.Cos( speed ) ) );
			yawVelocity = rotatedYaw - yaw;
			pitchVelocity = rotatedPitch - pitch;
			// The short way round, so turning through straight behind isn't a whole turn.
			if ( yawWraps ) yawVelocity = WrapAngle( yawVelocity );
		}

		var yawError = yaw - desiredYaw;
		var pitchError = pitch - desiredPitch;
		if ( yawWraps ) yawError = WrapAngle( yawError );

		var yawPlan = AxisPlan.Build( yawError, yawVelocity, velocityLimit, accelerationLimit );
		var pitchPlan = AxisPlan.Build( pitchError, pitchVelocity, velocityLimit, accelerationLimit );
		AxisPlan.Couple( ref yawPlan, ref pitchPlan, accelerationLimit );

		var yawComplete = yawPlan.Run( ref yawError, ref yawVelocity );
		var pitchComplete = pitchPlan.Run( ref pitchError, ref pitchVelocity );
		if ( yawComplete && pitchComplete ) {
			aimingVector = clampedDesired;
			aimingVelocity = Vector3.Zero;
			return;
		}

		var endYaw = yawError + desiredYaw;
		var endPitch = Math.Clamp( pitchError + desiredPitch, bounds.Y0, bounds.Y1 );
		if ( yawWraps ) {
			if ( endYaw < bounds.X0 ) endYaw += Tau;
			else if ( endYaw > bounds.X1 ) endYaw -= Tau;
		}
		else {
			endYaw = Math.Clamp( endYaw, bounds.X0, bounds.X1 );
		}

		var end = FromEuler( endYaw, endPitch );
		var further = FromEuler( endYaw + yawVelocity, endPitch + pitchVelocity );
		var axis = Vector3.Cross( end, further );
		var angle = MathF.Min( MathF.Acos( Math.Clamp( Vector3.Dot( end, further ), -1, 1 ) ), velocityLimit );
		aimingVelocity = axis.Length > 0 ? axis.Normal * angle : Vector3.Zero;
		aimingVector = (orientation * end).Normal;
	}

	static float WrapAngle( float angle ) => angle > MathF.PI ? angle - MathF.PI * 2 : angle < -MathF.PI ? angle + MathF.PI * 2 : angle;

	static Vector3 RotateAboutAxis( Vector3 v, Vector3 n, float sine, float cosine ) =>
		v * cosine + n * (Vector3.Dot( n, v ) * (1 - cosine)) - Vector3.Cross( v, n ) * sine;

	// Drives one axis's error to zero.
	struct AxisPlan {
		public bool AtRest;
		public float InitialVelocity;
		public float Acceleration, AccelerationTime, CoastTime, Deceleration, DecelerationTime;

		public static AxisPlan Build( float position, float velocity, float maximumVelocity, float maximumAcceleration ) {
			var plan = new AxisPlan { InitialVelocity = velocity, AtRest = MathF.Abs( position ) < 0.001f && MathF.Abs( velocity ) < 0.001f };
			if ( plan.AtRest ) return plan;

			var time = MathF.Abs( velocity ) / maximumAcceleration;
			var movingPositive = velocity > 0;
			if ( time * 0.5f * velocity * 0.5f + position < 0 ) {
				plan = Build( -position, -velocity, maximumVelocity, maximumAcceleration );
				plan.InitialVelocity = -plan.InitialVelocity;
				plan.Acceleration = -plan.Acceleration;
				plan.Deceleration = -plan.Deceleration;
				return plan;
			}

			var stoppingPosition = velocity * 0.5f * time + position;
			if ( stoppingPosition < 0 ) {
				plan.Deceleration = velocity * velocity / (position + position);
				plan.DecelerationTime = -(velocity / plan.Deceleration);
				return plan;
			}

			float accelerationTime;
			if ( movingPositive ) {
				accelerationTime = MathF.Sqrt( stoppingPosition / maximumAcceleration );
			}
			else {
				var negative = -maximumAcceleration;
				var twiceVelocity = velocity + velocity;
				var root = MathF.Sqrt( MathF.Max( 0, twiceVelocity * twiceVelocity - negative * stoppingPosition * 4 ) );
				var first = (-twiceVelocity - root) / (negative + negative);
				var second = (root - twiceVelocity) / (negative + negative);
				if ( first >= 0 && (second < 0 || first < second) ) accelerationTime = first;
				else if ( second < 0 ) accelerationTime = 0;
				else accelerationTime = second;
			}

			var actual = accelerationTime;
			if ( maximumVelocity > 0 ) {
				var limitTime = MathF.Max( 0, (movingPositive ? maximumVelocity : maximumVelocity + velocity) / maximumAcceleration );
				actual = MathF.Min( accelerationTime, limitTime );
			}

			plan.Acceleration = -maximumAcceleration;
			plan.Deceleration = maximumAcceleration;
			plan.AccelerationTime = movingPositive ? actual + time : actual;
			plan.DecelerationTime = movingPositive ? actual : actual + time;

			if ( actual < accelerationTime ) {
				var coastingVelocity = plan.Acceleration * plan.AccelerationTime + velocity;
				var extra = accelerationTime - actual;
				plan.CoastTime = (extra * coastingVelocity * 2 - extra * extra * maximumAcceleration) / coastingVelocity;
			}
			return plan;
		}

		// Slows the axis that would arrive first so it arrives with the other.
		public static void Couple( ref AxisPlan first, ref AxisPlan second, float maximumAcceleration ) {
			if ( first.AtRest || second.AtRest ) return;
			var firstTotal = first.DecelerationTime + first.CoastTime + first.AccelerationTime;
			var secondTotal = second.DecelerationTime + second.CoastTime + second.AccelerationTime;
			if ( first.AccelerationTime > 0 && firstTotal < secondTotal )
				first.Stretch( secondTotal - firstTotal, maximumAcceleration );
			else if ( second.AccelerationTime > 0 && secondTotal < firstTotal )
				second.Stretch( firstTotal - secondTotal, maximumAcceleration );
		}

		void Stretch( float extension, float maximumAcceleration ) {
			var factor = (extension + CoastTime) * maximumAcceleration;
			var peak = AccelerationTime * Acceleration + InitialVelocity;
			var discriminant = factor * factor + extension * MathF.Abs( peak ) * maximumAcceleration * 4;
			var adjustment = MathF.Min( (MathF.Sqrt( discriminant ) - factor) / (maximumAcceleration + maximumAcceleration), MathF.Min( AccelerationTime, DecelerationTime ) );
			if ( !(adjustment > 0) ) return;

			AccelerationTime -= adjustment;
			DecelerationTime -= adjustment;
			peak = AccelerationTime * Acceleration + InitialVelocity;
			if ( peak != 0 ) CoastTime = (peak + peak + adjustment * Acceleration) * adjustment / peak;
		}

		// Runs one tick of the plan; true once it finishes inside the tick.
		public readonly bool Run( ref float position, ref float velocity ) {
			if ( AtRest ) return true;
			var remaining = 1f;
			if ( AccelerationTime > 0 ) {
				var t = MathF.Min( remaining, AccelerationTime );
				position += (t * Acceleration * 0.5f + velocity) * t;
				velocity += t * Acceleration;
				remaining -= t;
			}
			if ( remaining > 0 && CoastTime > 0 ) {
				var t = MathF.Min( remaining, CoastTime );
				position += velocity * t;
				remaining -= t;
			}
			if ( remaining > 0 && DecelerationTime > 0 ) {
				var t = MathF.Min( remaining, DecelerationTime );
				position += (0.5f * t * Deceleration + velocity) * t;
				velocity += t * Deceleration;
				remaining -= t;
			}
			return remaining > 0;
		}
	}

	// The model's nodes this frame, local to their parents, posed in the order the class comment gives.
	Transform[] ComputeLocals() {
		var def = Definition;
		var count = def.NodeCount;
		if ( _locals.Length != count ) _locals = new global::Transform[count];
		var locals = _locals;
		for ( var i = 0; i < count; i++ ) locals[i] = def.DefaultLocal( i );

		var graph = Graph;
		var fraction = HaloTick.Fraction;

		_baseClip?.ApplyBase( locals, _baseFrame, _animationState == AnimationState.Idle || _baseFrame < _baseClip.FrameCount - 1 ? fraction : 0 );

		if ( graph is not null ) {
			// Object overlays, by function.
			foreach ( var overlay in graph.ObjectOverlays ) {
				var clip = Clip( overlay.Animation );
				if ( clip is null || overlay.Function < 0 || overlay.Function >= _functions.FunctionCount ) continue;
				var value = _functions.Outputs[overlay.Function];
				var function = _objectData?.Functions.ElementAtOrDefault( overlay.Function );
				if ( overlay.ControlsScale ) {
					var frame = (int)((_objectIndex + _gameTicks) % clip.FrameCount);
					clip.ApplyScaled( locals, frame, value );
				}
				else {
					clip.ApplyContinuous( locals, (function?.Additive ?? false ? clip.FrameCount : clip.FrameCount - 1) * value );
				}
			}

			// Unit overlays: firing, acceleration, then aiming.
			_fireClip?.ApplyOverlay( locals, _fireFrame );

			for ( var i = 0; i < graph.Acceleration.Length && i < 3; i++ ) {
				var clip = Clip( graph.Acceleration[i] );
				clip?.ApplyContinuous( locals, (clip.FrameCount - 1) * MathX.Lerp( _seatPreviousAcceleration[i], _seatAcceleration[i], fraction ) );
			}

			if ( Clip( graph.AimStill ) is { } aim ) {
				var (yaw, pitch) = RelativeAim( fraction );
				AimYaw = yaw.RadianToDegree();
				AimPitch = -pitch.RadianToDegree();
				aim.ApplyAimingScreen( locals, graph.AimingScreen, yaw, pitch );
			}

			ApplyVehicleOverlays( def, graph, locals, fraction );
		}

		if ( _interpolationCount > 0 && _interpolationFrom is { } from && from.Length == count ) {
			var t = (_interpolationIndex + 1 + fraction) / (_interpolationCount + 1f);
			for ( var i = 0; i < count; i++ )
				locals[i] = UnitAnimation.Blend( from[i], locals[i], Math.Clamp( t, 0, 1 ) );
		}

		if ( _drawnLocals.Length != count ) _drawnLocals = new global::Transform[count];
		Array.Copy( locals, _drawnLocals, count );
		return locals;
	}

	void ApplyVehicleOverlays( VehicleDefinition def, VehicleGraphData graph, Transform[] locals, float fraction ) {
		var tag = def.Tag;
		var forwardSpeed = MathF.Abs( tag.MaximumForwardSpeed ) > 0 ? tag.MaximumForwardSpeed : 1;

		// Steering.
		Clip( graph.VehicleAnimation( 0 ) )?.ApplyAimingScreen( locals, graph.SteeringScreen, Turn, 0 );

		var rotation = WorldRotation;
		var velocity = WorldUnitsPerTick( SimVelocity );

		// Roll: sideways velocity over the maximum forward speed.
		if ( Clip( graph.VehicleAnimation( 1 ) ) is { } roll ) {
			var value = (Vector3.Dot( rotation.Up, Vector3.Cross( rotation.Forward, velocity ) ) / forwardSpeed + 1) * 0.5f;
			roll.ApplyContinuous( locals, Math.Clamp( value, 0, 1 ) * (roll.FrameCount - 1) );
		}

		// Throttle: reverse is below the middle frame.
		if ( Clip( graph.VehicleAnimation( 2 ) ) is { } throttle ) {
			var speed = Speed;
			var reverse = tag.MaximumReverseSpeed != 0 ? tag.MaximumReverseSpeed : 1;
			var value = speed < 0 ? 0.5f - speed / reverse * 0.5f : (speed / forwardSpeed + 1) * 0.5f;
			throttle.ApplyContinuous( locals, value * (throttle.FrameCount - 1) );
		}

		// Velocity: forward velocity over the maximum forward speed.
		if ( Clip( graph.VehicleAnimation( 3 ) ) is { } forward ) {
			var value = Math.Clamp( Vector3.Dot( velocity, rotation.Forward ), 0, 1 ) / MathF.Abs( forwardSpeed );
			forward.ApplyContinuous( locals, Math.Clamp( value, 0, 1 ) * (forward.FrameCount - 1) );
		}

		// Wheels: one full turn per wheel circumference travelled.
		if ( Clip( graph.VehicleAnimation( 5 ) ) is { } wheels ) {
			var circumference = tag.WheelCircumference;
			var value = circumference > 0 ? DrawnWheel( circumference, fraction ) / circumference : 0;
			wheels.ApplyContinuous( locals, value * wheels.FrameCount );
		}

		for ( var i = 0; i < graph.Suspensions.Count; i++ ) {
			if ( Clip( graph.Suspensions[i].Animation ) is not { } clip ) continue;
			var value = i < _suspension.Length ? Compression( _suspension[i] ) : 0;
			if ( i < _previousSuspension.Length ) value = Compression( _previousSuspension[i] ).LerpTo( value, fraction );
			clip.ApplyContinuous( locals, value * (clip.FrameCount - 1) );
		}
	}

	static float Compression( byte value ) => value == 255 ? 1 : value / 255f;

	// The wheel position between the last two ticks', the short way round the wheel.
	float DrawnWheel( float circumference, float fraction ) {
		var delta = _wheel - _previousWheel;
		if ( delta > circumference * 0.5f ) delta -= circumference;
		else if ( delta < -circumference * 0.5f ) delta += circumference;
		return Wrap( _previousWheel + delta * fraction, circumference );
	}

	// Inches per second to world units per tick.
	static Vector3 WorldUnitsPerTick( Vector3 inchesPerSecond ) => inchesPerSecond / HaloUnits.ToInches( 1 ) / HaloUnits.TicksPerSecond;
}
