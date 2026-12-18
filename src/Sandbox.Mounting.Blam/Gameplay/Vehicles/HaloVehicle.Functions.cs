using System;
using Halo;
using Halo.Combat;
using Halo.Data;
using Halo.Vehicles;

using HaloShared;

namespace HaloWeapons;

// The object state the vehicle's looks and sounds follow, from halo1sbox's Vehicle.Functions, ticked at Halo's 30 Hz on every machine
// from synced state: seat power, wheels and treads, thrust, suspension, slip and antigravity effects, crashes, blur and the A-D function exports.
// The host syncs velocities, speed, turn, hover, braking and airborne ticks; everything else derives from those.
public sealed partial class HaloVehicle {
	// The jump key, or pushing against the motion; exported as "jump".
	[Sync( SyncFlags.FromHost )] public bool Braking { get; set; }

	// How much of the Ghost is held up by its antigravity.
	[Sync( SyncFlags.FromHost )] public float Hover { get; set; }

	// Ticks since a mass point last touched the ground, for the "engine hack" blend.
	[Sync( SyncFlags.FromHost )] public int AirborneTicks { get; set; }

	// Radians per second about the axis.
	[Sync( SyncFlags.FromHost )] public Vector3 SimAngularVelocity { get; set; }

	bool DriverSeated => Driver.IsValid();
	bool GunnerSeated => Gunner.IsValid();

	readonly ObjectFunctionState _functions = new();
	VehicleObjectData _objectData;
	string _objectDataFor;
	ObjectAttachments _attachments;
	bool _attachmentsBuilt;

	long _gameTicks;
	int _objectIndex;

	float _seatPower;
	float _wheel;
	float _leftTread;
	float _rightTread;
	float _thrust;
	byte[] _suspension = Array.Empty<byte>();
	readonly float[] _seatAcceleration = { 0.5f, 0.5f, 0.5f };
	readonly float[] _seatPreviousAcceleration = { 0.5f, 0.5f, 0.5f };
	readonly float[] _seatDesiredAcceleration = { 0.5f, 0.5f, 0.5f };
	Vector3 _seatLastPosition;
	Vector3 _seatLastVelocity;
	long _seatLastTick;
	float _seatLastElapsed;
	bool _seatTracked;

	float _previousWheel;
	byte[] _previousSuspension = Array.Empty<byte>();

	float _barrelRateOfFire;
	float _lastBarrelShot = -100;

	// Functions A to D and whether each is active.
	public ObjectFunctionState Functions => _functions;

	// Every machine, on a shot from the vehicle's gun: the fire overlay, and the barrels spin up.
	public void AnimateGunShot( int trigger ) {
		if ( trigger == 0 ) _lastBarrelShot = Time.Now;
		StartFireOverlay( trigger );
	}

	// Host, after its tick: the state other machines can't derive themselves.
	void PublishObjectState() {
		if ( _sim is null ) return;
		Braking = _sim.Braking;
		Hover = _sim.Hover;
		AirborneTicks = Math.Min( _sim.AirborneTicks, 255 );
		SimAngularVelocity = _sim.Body.AngularVelocity * HaloUnits.TicksPerSecond;
	}

	// Every machine, once a Halo tick after the vehicle moved.
	internal void TickObject() {
		var def = Definition;
		if ( def is null || !_renderer.IsValid() ) return;
		if ( Networking.IsHost ) PublishObjectState();
		if ( _objectDataFor != def.Path ) {
			_objectDataFor = def.Path;
			_objectData = VehicleObjectData.For( def.Path, def.WeaponPath );
			_objectIndex = (int)((uint)GameObject.Id.GetHashCode() % 1024);
		}

		_gameTicks++;
		_previousWheel = _wheel;
		if ( _previousSuspension.Length != _suspension.Length ) _previousSuspension = new byte[_suspension.Length];
		Array.Copy( _suspension, _previousSuspension, _suspension.Length );

		// The driver's seat powers up while it has a driver, down otherwise.
		var powered = def.Tag.PoweredSeats?.FirstOrDefault();
		if ( powered is not null ) {
			if ( DriverSeated )
				_seatPower = MathF.Min( 1, _seatPower + 1f / (MathF.Max( powered.DriverPowerupTime, 0.001f ) * HaloUnits.TicksPerSecond) );
			else if ( _seatPower != 0 )
				_seatPower = MathF.Max( 0, _seatPower - 1f / (MathF.Max( powered.DriverPowerdownTime, 0.001f ) * HaloUnits.TicksPerSecond) );
		}

		TickAnimation();
		TickSeatAcceleration( def );
		TickVehicleVariables( def );
		var suspensionSound = TickSuspension( def );
		TickSlipping( def );
		TickAntigravityEffect( def );
		TickCrash( def, suspensionSound );
		TickBarrels( def );
		TickBlur( def );

		ExportFunctions( def );
		_functions.Compute( _objectData?.Functions, _gameTicks, _objectIndex );
	}

	// Each frame after posing: the functions drive the shaders and the attachments (lights, flares, looping effects, particles).
	void DrawObject() {
		if ( !_renderer.IsValid() ) return;
		if ( !_attachmentsBuilt && _renderer.Model is not null ) {
			_attachmentsBuilt = true;
			_attachments = ObjectAttachments.Create( VehicleTag, _renderer, firstPerson: false, skipKind: kind => kind is "looping_sound" or "contrail" );
			BuildObjectAttachments( Definition );
		}

		for ( var i = 0; i < _functions.FunctionCount; i++ )
			HaloResources.SetFunction( _renderer, (char)('A' + i), _functions.Outputs[i] );
		_attachments?.Update( _functions.OutputsOrNull(), 1, _functions.Active );
		UpdateObjectAttachments( Definition );
	}

	// vehicle variables

	void TickVehicleVariables( VehicleDefinition def ) {
		var tag = def.Tag;
		var circumference = tag.WheelCircumference;
		var speed = Speed;
		var turn = Turn;

		if ( circumference > 0 ) {
			if ( def.Kind == VehicleKind.Jeep ) {
				// The wheel turns by the speed variable.
				_wheel = Wrap( _wheel + speed, circumference );
			}
			else if ( def.Kind == VehicleKind.Tank ) {
				// Each tread moves by the speed minus or plus the turn.
				_leftTread = Wrap( _leftTread + speed - turn, circumference );
				_rightTread = Wrap( _rightTread + speed + turn, circumference );
			}
		}

		if ( def.Kind == VehicleKind.Fighter ) {
			// Thrust follows spin over turn rate, rising up to 0.05 a tick (slower near 1) and falling at least 0.005.
			var turnRate = tag.TurnRate > 0 ? tag.TurnRate : 1;
			var spin = SimAngularVelocity.Length / HaloUnits.TicksPerSecond / turnRate;
			float delta;
			if ( spin > _thrust ) {
				delta = Math.Clamp( (1 - _thrust) * (1 - _thrust) * 0.2f, 0.01f, 0.05f );
				delta = MathF.Min( spin - _thrust, delta );
			}
			else {
				delta = -MathF.Max( _thrust * _thrust * 0.05f, 0.005f );
				delta = MathF.Max( spin - _thrust, delta );
			}
			_thrust += delta;
		}
	}

	static float Wrap( float value, float range ) {
		value %= range;
		return value < 0 ? value + range : value;
	}

	// Acceleration along forward, left and up times the seat acceleration scale, centred on 0.5 and clamped.
	// The overlays move 30% of the way toward it each tick; a tick the vehicle didn't move keeps the last desired acceleration.
	void TickSeatAcceleration( VehicleDefinition def ) {
		if ( Graph?.Acceleration is not { Length: > 0 } ) return;
		Array.Copy( _seatAcceleration, _seatPreviousAcceleration, 3 );

		var pose = WorldTransform;
		var now = HaloTick.Count;
		var position = pose.PointToWorld( VehicleDefinition.Point( def.Physics?.CenterOfMass ) ) / HaloUnits.WorldScale;
		if ( !_seatTracked ) {
			_seatTracked = true;
			_seatLastPosition = position;
			_seatLastVelocity = Vector3.Zero;
			_seatLastTick = now;
			_seatLastElapsed = 1;
		}

		var elapsed = (float)(now - _seatLastTick);
		if ( elapsed > 0 && position != _seatLastPosition ) {
			var scale = def.Tag.SeatAccelerationScale is { Length: >= 3 } s ? s : new float[] { 0, 0, 0 };
			var lastVelocity = (position - _seatLastPosition) / elapsed;
			var acceleration = (lastVelocity - _seatLastVelocity) / ((elapsed + _seatLastElapsed) * 0.5f);
			var rotation = pose.Rotation;
			var left = Vector3.Cross( rotation.Up, rotation.Forward );
			_seatDesiredAcceleration[0] = Math.Clamp( Vector3.Dot( acceleration, rotation.Forward ) * scale[0] + 0.5f, 0, 1 );
			_seatDesiredAcceleration[1] = Math.Clamp( Vector3.Dot( acceleration, left ) * scale[1] + 0.5f, 0, 1 );
			_seatDesiredAcceleration[2] = Math.Clamp( Vector3.Dot( acceleration, rotation.Up ) * scale[2] + 0.5f, 0, 1 );
			_seatLastPosition = position;
			_seatLastVelocity = lastVelocity;
			_seatLastTick = now;
			_seatLastElapsed = elapsed;
		}
		else if ( elapsed > 0 && SimVelocity.LengthSquared < 0.01f ) {
			// Parked: no acceleration.
			for ( var i = 0; i < 3; i++ ) _seatDesiredAcceleration[i] = 0.5f;
			_seatLastVelocity = Vector3.Zero;
			_seatLastTick = now;
		}

		for ( var i = 0; i < 3; i++ )
			_seatAcceleration[i] = _seatDesiredAcceleration[i] * 0.3f + _seatAcceleration[i] * 0.7f;
	}

	// suspension

	// Run through WalkThroughCollision.Run: Halo 3's walk-through collision is no ground for the wheels, and the tag list is full.
	SceneTrace StructureTrace( Vector3 from, Vector3 to ) => Scene.Trace.Ray( from, to )
		.IgnoreGameObjectHierarchy( GameObject )
		.WithoutTags( "player", "playercontroller", "trigger", "projectile", "debris", "ragdoll", "viewmodel", "item", Tag );

	// Traces each suspension's mass point from full compression out to twice its travel.
	// Compression is twice the unused share of the trace, averaged with last tick's.
	// The suspension sound plays when one compresses more than 0.3 in a tick, scaled up to 0.9. Returns whether it played.
	bool TickSuspension( VehicleDefinition def ) {
		var suspensions = Graph?.Suspensions;
		var physics = def.Physics;
		if ( suspensions is not { Count: > 0 } || physics?.MassPoints is not { } points ) return false;
		if ( _suspension.Length != suspensions.Count ) _suspension = new byte[suspensions.Count];

		var rotation = WorldRotation;
		var centerOfMass = physics.CenterOfMass is { Length: >= 3 } c ? c : new float[] { 0, 0, 0 };
		var objectPosition = WorldTransform.PointToWorld( VehicleDefinition.Point( centerOfMass ) );
		var maximumShift = 0f;

		for ( var i = 0; i < suspensions.Count; i++ ) {
			var suspension = suspensions[i];
			if ( suspension.MassPoint < 0 || suspension.MassPoint >= points.Count ) continue;
			var point = points[suspension.MassPoint];

			var current = _suspension[i] == 255 ? 1 : _suspension[i] / 255f;
			var position = objectPosition + rotation * VehicleDefinition.Point( point.Position );
			var normal = rotation * (point.Up is { Length: >= 3 } u ? new Vector3( u[0], u[1], u[2] ) : Vector3.Up);

			var extent = suspension.FullExtensionGroundDepth - suspension.FullCompressionGroundDepth;
			var offset = suspension.FullCompressionGroundDepth - centerOfMass[2] - extent;
			var start = position + normal * HaloUnits.ToInches( offset );
			var end = start + normal * HaloUnits.ToInches( extent + extent );
			var tr = Sandbox.Mounting.Blam.WalkThroughCollision.Run( StructureTrace( start, end ) );
			var t = tr.Hit ? tr.Fraction : 1;

			var shift = Math.Clamp( (1 - t) + (1 - t), 0, 1 );
			if ( shift - current > maximumShift ) maximumShift = shift - current;
			_suspension[i] = (byte)Math.Clamp( (int)((shift + current) * 0.5f * 255), 0, 255 );
		}

		var sound = def.Tag.SuspensionSound;
		if ( string.IsNullOrEmpty( sound ) || maximumShift <= 0.3f ) return false;
		HaloSounds.Play( sound, objectPosition, source: GameObject.Id, scale: Math.Clamp( (maximumShift - 0.3f) * (1f / (0.9f - 0.3f)), 0, 1 ) );
		return true;
	}

	// slipping

	// Material effects tag entries for a slipping mass point and a metallic one.
	const int SlipEffect = 9, MetallicSlipEffect = 10;

	// Without the mount's scale flags, spawning one in three at full scale keeps the dust about as thick as Halo's one per tick.
	const float SlipEffectShare = 1f / 3;

	// Our own culling distance from the camera for slip dust, in world units; Halo has none.
	const float SlipEffectDistance = 40;

	float[] _slipCredit = Array.Empty<float>();

	// A grounded mass point sliding over 0.03 WU a tick makes its ground's slip effect, scaled by the excess.
	// The slide leaves out a powered point's drive, so a rolling tire barely slides and only skids or spins make dust.
	void TickSlipping( VehicleDefinition def ) {
		var effectsTag = def.Tag.MaterialEffects;
		var points = def.Physics?.MassPoints;
		if ( string.IsNullOrEmpty( effectsTag ) || points is null || points.Count == 0 ) return;
		if ( WorldUnitsPerTick( SimVelocity ).Length <= 0.03f && SimAngularVelocity.Length < 0.5f ) return;

		var camera = Scene.Camera;
		if ( !camera.IsValid() || HaloUnits.ToWorldUnits( camera.WorldPosition.Distance( WorldPosition ) ) > SlipEffectDistance + def.Tag.BoundingRadius ) return;

		var effects = MaterialEffectsFile.For( effectsTag )?.Effects;
		if ( effects is null ) return;
		if ( _slipCredit.Length != points.Count ) _slipCredit = new float[points.Count];

		var transform = WorldTransform;
		var down = -transform.Rotation.Up;
		var groundDepth = HaloUnits.ToInches( def.Physics.GroundDepth );
		var simulated = _sim is not null && _sim.Body.Points.Length == points.Count ? _sim.Body.Points : null;

		for ( var i = 0; i < points.Count; i++ ) {
			var point = points[i];
			var center = transform.PointToWorld( VehicleDefinition.Point( point.Position ) );
			var radius = HaloUnits.ToInches( point.Radius );

			Vector3 slide;
			if ( simulated is not null ) {
				if ( !simulated[i].OnGround ) continue;
				slide = simulated[i].VelocityRelativeToGround;
			}
			else {
				// Grounded when the sphere reaches into the ground.
				var reach = Sandbox.Mounting.Blam.WalkThroughCollision.Run( StructureTrace( center, center + down * (radius + 4) ) );
				if ( !reach.Hit || reach.Distance > radius ) continue;
				slide = SlideVelocity( def, point, center );
			}

			var speed = slide.Length;
			if ( speed <= 0.03f ) continue;
			var scale = Math.Clamp( (speed - 0.03f) * 4.5454545f, 0, 1 );

			var tr = Sandbox.Mounting.Blam.WalkThroughCollision.Run( StructureTrace( center, center + down * (radius + groundDepth) ) );
			if ( !tr.Hit || tr.StartedSolid ) continue;

			// Halo places it 0.003 WU above the ground under the point.
			var ground = tr.HitPosition + tr.Normal * HaloUnits.ToInches( 0.003f );

			var metallic = point.Flags?.Contains( "metallic" ) ?? false;
			var entry = metallic ? MetallicSlipEffect : SlipEffect;
			var materials = entry < effects.Count ? effects[entry].Materials : null;
			var material = HaloSurfaces.MaterialOf( tr.Surface );
			var effect = materials is not null && material >= 0 && material < materials.Count ? materials[material] : null;
			if ( effect is null ) continue;

			var scales = EffectScales.For( effect.Effect );
			if ( scales is null ) {
				_slipCredit[i] += scale * SlipEffectShare;
				if ( _slipCredit[i] < 1 ) continue;
				_slipCredit[i] -= 1;
			}

			// Along the slide and half up the normal, unnormalized, as Halo does; lifted 0.01 WU clear of the ground.
			var direction = slide * (0.8660254f / speed) + tr.Normal * 0.5f;
			var at = ground + direction * HaloUnits.ToInches( 0.01f );
			if ( !string.IsNullOrEmpty( effect.Effect ) && (scales is null || EffectScales.MakesParticles( scales, scale )) )
				HaloEffects.SetScales( HaloEffects.SpawnEffect( effect.Effect, at, direction ), scale );
			if ( !string.IsNullOrEmpty( effect.Sound ) ) HaloSounds.Play( effect.Sound, at, scale: scale );
		}
	}

	// A mass point's slide in WU per tick from synced state, with the vehicle's up as the ground normal.
	// A powered point with ground friction subtracts its forward times its drive speed.
	Vector3 SlideVelocity( VehicleDefinition def, MassPointTag point, Vector3 center ) {
		var rotation = WorldRotation;
		var normal = rotation.Up;
		var centerOfMass = WorldTransform.PointToWorld( VehicleDefinition.Point( def.Physics.CenterOfMass ) );
		var velocity = WorldUnitsPerTick( SimVelocity + Vector3.Cross( SimAngularVelocity, center - centerOfMass ) );
		var slide = velocity - normal * Vector3.Dot( velocity, normal );

		var powered = point.PoweredMassPoint is int p && p >= 0 && p < (def.Physics.PoweredMassPoints?.Count ?? 0) ? def.Physics.PoweredMassPoints[p] : null;
		if ( powered is null || !(powered.Flags?.Contains( "ground friction" ) ?? false) ) return slide;

		var index = point.PoweredMassPoint.Value;
		float drive;
		var forward = rotation * (point.Forward is { Length: >= 3 } f ? new Vector3( f[0], f[1], f[2] ) : Vector3.Forward);
		switch ( def.Kind ) {
			case VehicleKind.Jeep:
				// The front pair steers by half the turn, the back pair the other way.
				drive = Speed;
				forward = Rotation.FromAxis( normal, (index == 0 ? Turn : -Turn).RadianToDegree() * 0.5f ) * forward;
				break;
			case VehicleKind.Tank:
				drive = index == 0 ? Speed - Turn : Speed + Turn;
				break;
			default:
				return slide;
		}
		if ( drive == 0 ) return slide;

		var drivePush = forward * -drive;
		return slide + drivePush - normal * Vector3.Dot( drivePush, normal );
	}

	// the antigravity effect

	float _antigravityCredit;

	// While the seat has power, traces 1 WU from each "hover thrusters" marker in a random direction near its forward.
	// A hit spawns the vehicle's effect, scaled by how far down the marker points, hit closeness and seat power (the Banshee's four markers).
	void TickAntigravityEffect( VehicleDefinition def ) {
		var effect = def.Tag.Effect;
		if ( string.IsNullOrEmpty( effect ) || _seatPower <= 0 ) return;
		if ( def.Kind is not (VehicleKind.Scout or VehicleKind.Fighter) ) return;

		var markers = def.MarkerCount( "hover thrusters" );
		if ( markers == 0 ) return;
		var camera = Scene.Camera;
		if ( !camera.IsValid() || HaloUnits.ToWorldUnits( camera.WorldPosition.Distance( WorldPosition ) ) > 30 ) return;

		for ( var m = 0; m < markers; m++ ) {
			var marker = PosedMarker( "hover thrusters", m );
			var forward = marker.Rotation.Forward;
			// Halo's cone is 15 radians, not degrees, so the trace can point almost anywhere.
			var direction = RandomInCone( forward, 15f );
			var tr = Sandbox.Mounting.Blam.WalkThroughCollision.Run( StructureTrace( marker.Position, marker.Position + direction * HaloUnits.ToInches( 1 ) ) );
			if ( !tr.Hit ) continue;

			var scale = Math.Clamp( -forward.z * (1 - tr.Fraction) * _seatPower, 0, 1 );
			if ( scale <= 0 ) continue;
			var scales = EffectScales.For( effect );
			if ( scales is null ) {
				_antigravityCredit += scale * SlipEffectShare;
				if ( _antigravityCredit < 1 ) continue;
				_antigravityCredit -= 1;
			}
			else if ( !EffectScales.MakesParticles( scales, scale ) ) {
				continue;
			}

			var reflected = direction - 2 * Vector3.Dot( direction, tr.Normal ) * tr.Normal;
			if ( HaloEffects.SpawnEffect( effect, tr.HitPosition, reflected ) is not { } spawned ) continue;
			HaloEffects.SetScales( spawned, scale, scale );
			foreach ( var location in spawned.Children ) {
				if ( !location.Tags.Has( "halo_effect_location" ) ) continue;
				var aim = location.Name switch {
					"incident" => -direction,
					"normal" => tr.Normal,
					_ => reflected,
				};
				location.WorldPosition = location.Name == "midpoint" ? (marker.Position + tr.HitPosition) * 0.5f : tr.HitPosition;
				location.WorldRotation = Rotation.LookAt( aim );
				location.Transform.ClearInterpolation();
			}
		}
	}

	// Forward turned by a random angle, up to angle radians, about a random axis across it.
	static Vector3 RandomInCone( Vector3 forward, float angle ) {
		var across = Vector3.Cross( forward, MathF.Abs( forward.z ) < 0.9f ? Vector3.Up : Vector3.Forward ).Normal;
		var axis = Rotation.FromAxis( forward, Game.Random.Float( 0, 360 ) ) * across;
		return Rotation.FromAxis( axis, Game.Random.Float( 0, angle ).RadianToDegree() ) * forward;
	}

	// crashing

	Vector3 _crashLastVelocity;
	bool _crashTracked;

	// Host: a velocity change over 0.02 WU per tick with a point grounded plays the crash sound for everyone, scaled from 0.02 to 0.042.
	// It's skipped if the suspension sound played this tick.
	void TickCrash( VehicleDefinition def, bool suspensionSound ) {
		if ( !Networking.IsHost || _sim is null ) { _crashTracked = false; return; }
		var velocity = _sim.Body.Velocity;
		var last = _crashLastVelocity;
		_crashLastVelocity = velocity;
		if ( !_crashTracked ) { _crashTracked = true; return; }
		if ( suspensionSound || string.IsNullOrEmpty( def.Tag.CrashSound ) ) return;

		var speed = (velocity - last).Length;
		if ( speed <= 0.02f ) return;
		if ( !_sim.Body.Points.Any( p => p.OnGround ) ) return;
		BroadcastCrash( Math.Clamp( (speed - 0.02f) * 45.454544f, 0, 1 ) );
	}

	[Rpc.Broadcast( NetFlags.Unreliable | NetFlags.HostOnly )]
	void BroadcastCrash( float scale ) {
		var sound = Definition?.Tag.CrashSound;
		if ( string.IsNullOrEmpty( sound ) ) return;
		HaloSounds.Play( sound, Center, source: GameObject.Id, scale: scale );
	}

	// blur

	bool _blurred;
	bool _barrelsBlurred;

	// "~blur" (tires, treads) shows while the speed is at or above the tag's blur speed.
	// "~primary-blur" (gun barrels) shows above the trigger's blurred rate of fire and hides below it.
	void TickBlur( VehicleDefinition def ) {
		var blurred = MathF.Abs( Speed ) >= def.Tag.BlurSpeed && def.Tag.BlurSpeed > 0;
		if ( blurred != _blurred ) {
			_blurred = blurred;
			PermuteRegions( "~blur", blurred );
		}

		var threshold = def.Weapon?.Triggers?.FirstOrDefault()?.BlurredRateOfFire ?? 0;
		if ( threshold == 0 ) return;
		if ( !_barrelsBlurred && _barrelRateOfFire > threshold ) {
			_barrelsBlurred = true;
			PermuteRegions( "~primary-blur", true );
		}
		else if ( _barrelsBlurred && _barrelRateOfFire < threshold ) {
			_barrelsBlurred = false;
			PermuteRegions( "~primary-blur", false );
		}
	}

	sealed class ModelFile {
		public List<RegionFile> Regions { get; set; } = new();
	}

	sealed class RegionFile {
		public string Name { get; set; }
		public List<PermutationFile> Permutations { get; set; } = new();
	}

	sealed class PermutationFile {
		public string Name { get; set; }
	}

	static readonly Dictionary<string, ModelFile> ModelFiles = new( StringComparer.OrdinalIgnoreCase );

	// Each region with a permutation of that name shows it, or its first permutation when off.
	// Regions are body groups; a permutation's index in the model tag is its body group choice.
	void PermuteRegions( string permutation, bool on ) {
		var modelTag = Definition?.Tag.Model;
		if ( !_renderer.IsValid() || string.IsNullOrEmpty( modelTag ) ) return;
		if ( !ModelFiles.TryGetValue( modelTag, out var file ) )
			ModelFiles[modelTag] = file = HaloDataStore.Tag<ModelFile>( modelTag );
		if ( file?.Regions is null ) return;

		foreach ( var region in file.Regions ) {
			var index = region.Permutations?.FindIndex( p => string.Equals( p.Name, permutation, StringComparison.OrdinalIgnoreCase ) ) ?? -1;
			if ( index > 0 ) HaloResources.SetBodyGroup( _renderer, region.Name, on ? index : 0 );
		}
	}

	// The gun's rate of fire, exported into the vehicle to spin the barrels: ramped by the trigger's rates while shots keep coming.
	void TickBarrels( VehicleDefinition def ) {
		var trigger = def.Weapon?.Triggers?.FirstOrDefault();
		if ( trigger is null ) return;

		var interval = 1.5f / MathF.Max( 1, MathF.Min( trigger.InitialRateOfFire, trigger.FinalRateOfFire ) );
		var firing = GunnerSeated && Time.Now - _lastBarrelShot < MathF.Max( interval, 2 * HaloUnits.TickInterval );
		_barrelRateOfFire = firing
			? MathF.Min( 1, _barrelRateOfFire + trigger.FiringAccelerationRate )
			: MathF.Max( 0, _barrelRateOfFire - trigger.FiringDecelerationRate );
	}

	// exporting

	// Each input takes its last source's value, clamped to 0..1, so later exporters win.
	void ExportFunctions( VehicleDefinition def ) {
		var inputs = _objectData?.Inputs;
		if ( inputs is null ) return;
		for ( var i = 0; i < ObjectFunctionState.Count && i < inputs.Length; i++ ) {
			foreach ( var source in inputs[i] )
				_functions.Inputs[i] = Math.Clamp( Export( def, source ), 0, 1 );
		}
	}

	float Export( VehicleDefinition def, string source ) {
		var tag = def.Tag;
		var forwardSpeed = MathF.Abs( tag.MaximumForwardSpeed );
		var maximumSpeed = MathF.Max( forwardSpeed, MathF.Abs( tag.MaximumReverseSpeed ) );
		var velocity = WorldUnitsPerTick( SimVelocity );
		var speed = Speed;

		static float Over( float value, float range ) => range > 0 ? value / range : 0;

		return source switch {
			// Halo CE's multiplayer vehicles can't be destroyed.
			"object:body vitality" => 1,
			"object:alive" => 1,
			"object:random constant" => (_objectIndex % 997) / 996f,

			"unit:driver seat power" => _seatPower,

			"vehicle:speed absolute" => Over( MathF.Abs( speed ), maximumSpeed ),
			"vehicle:jump" => Braking ? 1 : 0,
			"vehicle:left tread position" => Over( _leftTread, tag.WheelCircumference ),
			"vehicle:right tread position" => Over( _rightTread, tag.WheelCircumference ),
			"vehicle:hover" => def.Kind == VehicleKind.Scout ? Hover : 0,
			"vehicle:thrust" => _thrust,

			// Forward velocity, blended toward the speed variable as airborne ticks pass; half each on the ground.
			"vehicle:engine hack" => EngineHack( velocity, speed, maximumSpeed, forwardSpeed ),

			// The Banshee's boost: speed over maximum times thrust, mapped from 0.05..0.9.
			"vehicle:wingtip contrail new" => (Over( velocity.Length, tag.MaximumForwardSpeed ) * _thrust - 0.05f) * (1f / (0.9f - 0.05f)),

			"weapon:primary rate of fire" => _barrelRateOfFire,

			_ => 0,
		};
	}

	float EngineHack( Vector3 velocity, float speed, float maximumSpeed, float forwardSpeed ) {
		var dotSpeed = maximumSpeed > 0 ? MathF.Abs( Vector3.Dot( velocity, WorldRotation.Forward ) ) / maximumSpeed : 0;
		var forwardValue = forwardSpeed > 0 ? MathF.Abs( speed ) / forwardSpeed : 0;
		var blend = Math.Clamp( (AirborneTicks * 0.2f + 1) * 0.5f, 0, 1 );
		return dotSpeed * (1 - blend) + forwardValue * blend;
	}

	// A material effects tag (foot): an effect and sound per material type, for each kind of event.
	sealed class MaterialEffectsFile {
		public List<Entry> Effects { get; set; } = new();

		public sealed class Entry {
			public List<Material> Materials { get; set; } = new();
		}

		public sealed class Material {
			public string Effect { get; set; }
			public string Sound { get; set; }
		}

		static readonly Dictionary<string, MaterialEffectsFile> Cache = new();

		public static MaterialEffectsFile For( string path ) {
			if ( string.IsNullOrEmpty( path ) ) return null;
			if ( Cache.TryGetValue( path, out var cached ) ) return cached;
			var tag = HaloDataStore.Tag<MaterialEffectsFile>( path );
			if ( tag is not null ) Cache[path] = tag;
			return tag;
		}
	}
}
