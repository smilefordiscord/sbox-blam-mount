using System;
using Blam;
using Sandbox.Movement;

namespace HaloWeapons;

// Enables climbing Halo CE and Halo 2 BSP ladder surfaces (physics surfaces tagged "climbable",
// e.g. halo_<type>_climbable and halo2_<material>_climbable) for s&box PlayerControllers.
// Attaches a local non-networked MoveModeHaloLadder to every locally owned PlayerController, so
// climbing runs on the owning client identically to s&box's built-in MoveModeLadder / MoveModeWalk.
public sealed class HaloLadders : GameObjectSystem<HaloLadders> {
	const float ScanIntervalSeconds = 0.25f;

	TimeUntil _nextScan;

	public HaloLadders( Scene scene ) : base( scene ) {
		Listen( Stage.StartUpdate, 0, Tick, "Halo.Ladders" );
	}

	void Tick() {
		if ( !Game.IsPlaying || Scene.IsEditor ) return;
		if ( _nextScan > 0 ) return;
		_nextScan = ScanIntervalSeconds;

		foreach ( var player in Scene.GetAllComponents<PlayerController>() ) {
			if ( !player.IsValid() || !player.Active || player.IsProxy ) continue;
			if ( player.GameObject.Components.Get<MoveModeHaloLadder>( FindMode.EverythingInSelf ) is { IsValid: true } )
				continue;

			var mode = player.GameObject.AddComponent<MoveModeHaloLadder>();
			mode.Flags |= ComponentFlags.Hidden | ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
		}
	}
}

// Custom MoveMode for climbing Halo CE / Halo 2 BSP collision surfaces marked climbable.
// Unlike s&box's trigger-based MoveModeLadder, Halo ladders are solid BSP faces that can span
// wide grates or curved columns, so this mode traces for climbable surfaces, hugs the face plane,
// allows vertical climbing + lateral strafing along the ladder, cresting at the top, and jump-off.
public sealed class MoveModeHaloLadder : MoveMode {
	// Above MoveModeLadder (15) and MoveModeSwim (10), well below NoclipMoveMode (1000).
	const int Priority = 16;

	// Halo CE / Halo 2 ladder climb speed (~1.7 wu/s ≈ 175 in/s).
	const float ClimbSpeed = 175f;
	const float StrafeSpeed = 95f;
	const float DuckMultiplier = 0.55f;

	// How far from the player center to probe for a climbable face (added to BodyRadius).
	const float AttachReach = 12f;
	const float StayReach = 18f;
	const float IdealStandoffPadding = 2.5f;
	const float RungSoundInterval = 28f;

	static readonly string[] ProbeSkipTags = ["player", "playercontroller", "trigger", "projectile", "debris", "ragdoll", "viewmodel"];

	bool _attached;
	Vector3 _ladderNormal = Vector3.Forward;
	Vector3 _ladderPoint;
	Surface _ladderSurface;
	float _reattachCooldown;
	float _rungDistance;
	bool _leftFoot;
	bool _crestingTop;

	public Rotation ClimbingRotation => Rotation.LookAt( -_ladderNormal, Vector3.Up );

	public override int Score( PlayerController controller ) {
		if ( _attached && controller.IsValid() && !controller.IsSeated && controller.Health > 0 )
			return Priority;
		return -100;
	}

	public override void UpdateRigidBody( Rigidbody body ) {
		body.Gravity = false;
		body.LinearDamping = 12f;
		body.AngularDamping = 1f;
	}

	public override void OnModeBegin() {
		Controller.IsClimbing = true;
		_rungDistance = 0f;
		_crestingTop = false;
		if ( Controller.Body.IsValid() )
			Controller.Body.Velocity *= 0.25f;
	}

	public override void OnModeEnd( MoveMode next ) {
		Controller.IsClimbing = false;
		if ( Controller.Body.IsValid() ) {
			if ( _crestingTop ) {
				// Gentle step-up boost over the top edge of the ladder onto the platform.
				Controller.Body.Velocity = (-_ladderNormal * 125f) + Vector3.Up * 155f;
			}
			else {
				Controller.Body.Velocity = Controller.Body.Velocity.ClampLength( Controller.RunSpeed );
			}
		}
		_crestingTop = false;
	}

	public override void OnJump() {
		Detach( 0.35f );
	}

	protected override void OnFixedUpdate() {
		if ( IsProxy || !Controller.IsValid() || !Controller.Body.IsValid() )
			return;

		if ( _reattachCooldown > 0f )
			_reattachCooldown = MathF.Max( 0f, _reattachCooldown - Time.Delta );

		if ( Controller.IsSeated || Controller.Health <= 0 || !Controller.Body.MotionEnabled || Controller.Body.Tags.Has( "noclip" ) ) {
			if ( _attached ) Detach( 0.2f );
			return;
		}

		if ( _attached )
			UpdateAttached();
		else if ( _reattachCooldown <= 0f )
			TryAttach();
	}

	public override Vector3 UpdateMove( Rotation eyes, Vector3 input ) {
		if ( !_attached )
			return Vector3.Zero;

		if ( Input.Pressed( "jump" ) || Input.Down( "jump" ) ) {
			var jumpAway = _ladderNormal * 210f + Vector3.Up * (Controller.JumpSpeed * 0.65f);
			Detach( 0.35f );
			Controller.Jump( jumpAway );
			return Vector3.Zero;
		}

		input = input.ClampLength( 1f );
		var speedScale = Controller.IsDucking ? DuckMultiplier : 1f;

		// Halo-style ladder aim: pressing forward climbs up unless looking sharply downward.
		var verticalSign = eyes.Pitch() > 35f ? -1f : 1f;
		var climb = Vector3.Up * (input.x * verticalSign * ClimbSpeed * speedScale);

		// Allow smooth lateral movement across wide Halo ladders (e.g. Boarding Action, Damnation, Headlong).
		var tangentLeft = Vector3.Cross( Vector3.Up, -_ladderNormal );
		if ( tangentLeft.LengthSquared > 1e-4f )
			tangentLeft = tangentLeft.Normal;
		var strafe = tangentLeft * (input.y * StrafeSpeed * speedScale);

		return climb + strafe;
	}

	public override void AddVelocity() {
		if ( !_attached || !Controller.Body.IsValid() )
			return;

		var body = Controller.Body;
		var wish = Controller.WishVelocity;

		// Hug the ladder plane smoothly without locking to a single vertical line.
		var scale = MathF.Abs( WorldTransform.UniformScale );
		var idealDist = Controller.BodyRadius * scale + IdealStandoffPadding;
		var currentDist = (Controller.WorldPosition - _ladderPoint).Dot( _ladderNormal );
		var pullSpeed = Math.Clamp( (idealDist - currentDist) * 8f, -120f, 120f );
		var target = wish + _ladderNormal * pullSpeed;

		var blend = 1f - MathF.Exp( -Time.Delta / 0.06f );
		body.Velocity = Vector3.Lerp( body.Velocity, target, blend );

		// Play subtle rung footsteps as the player climbs up or down.
		var verticalMove = MathF.Abs( body.Velocity.z ) * Time.Delta;
		if ( verticalMove > 0.01f ) {
			_rungDistance += verticalMove;
			if ( _rungDistance >= RungSoundInterval ) {
				_rungDistance -= RungSoundInterval;
				PlayRungSound();
			}
		}
	}

	protected override void OnUpdateAnimatorVelocity( SkinnedModelRenderer renderer ) {
		base.OnUpdateAnimatorVelocity( renderer );

		var velocity = Controller.Velocity;
		if ( velocity.IsNearlyZero( 1f ) )
			velocity = Vector3.Zero;

		var rot = ClimbingRotation;
		var forward = rot.Forward.Dot( velocity );
		var right = rot.Right.Dot( velocity );
		var up = rot.Up.Dot( velocity );

		SetAnimatorParameter( renderer, "move_x", forward );
		SetAnimatorParameter( renderer, "move_y", right );
		SetAnimatorParameter( renderer, "move_z", up );
		SetAnimatorParameter( renderer, "move_groundspeed", new Vector2( forward, right ).Length );
	}

	protected override void OnRotateRenderBody( SkinnedModelRenderer renderer ) {
		renderer.WorldRotation = Rotation.Lerp( renderer.WorldRotation, ClimbingRotation, Time.Delta * 8f );
	}

	void TryAttach() {
		var move = Input.AnalogMove;
		var eyeRot = Controller.EyeAngles.ToRotation();
		var eyeFlat = eyeRot.Forward.WithZ( 0 );
		if ( eyeFlat.LengthSquared < 1e-4f ) eyeFlat = Vector3.Forward;
		else eyeFlat = eyeFlat.Normal;

		var wishFlat = (eyeRot * move).WithZ( 0 );
		var probeDir = wishFlat.LengthSquared > 0.04f ? wishFlat.Normal : eyeFlat;

		var scale = MathF.Abs( WorldTransform.UniformScale );
		var radius = Controller.BodyRadius * scale;
		var height = Controller.CurrentHeight * scale;
		var reach = radius + AttachReach;

		// Probe at chest and waist height along our movement / facing direction.
		if ( ProbeLadder( WorldPosition + Vector3.Up * (height * 0.65f), probeDir, reach, out var hit )
			|| ProbeLadder( WorldPosition + Vector3.Up * (height * 0.3f), probeDir, reach, out hit ) ) {
			// Require intentional movement toward the ladder (or airborne contact) so brushing past doesn't snag.
			var movingInto = wishFlat.LengthSquared > 0.04f && wishFlat.Normal.Dot( -hit.Normal ) > 0.25f;
			var fallingNear = !Controller.IsOnGround && Controller.Body.Velocity.WithZ( 0 ).Dot( -hit.Normal ) > -30f;
			if ( movingInto || fallingNear ) {
				Attach( hit );
				return;
			}
		}

		// Top-of-ladder entry: if walking off a ledge while looking down, probe just below feet.
		if ( !Controller.IsOnGround && eyeRot.Pitch() > 25f ) {
			var below = WorldPosition + Vector3.Up * 6f;
			if ( ProbeLadder( below, -eyeFlat, reach + 6f, out hit ) || ProbeLadder( below, eyeFlat, reach + 6f, out hit ) )
				Attach( hit );
		}
	}

	void UpdateAttached() {
		var scale = MathF.Abs( WorldTransform.UniformScale );
		var radius = Controller.BodyRadius * scale;
		var height = Controller.CurrentHeight * scale;
		var reach = radius + StayReach;
		var intoWall = -_ladderNormal;

		var chestHit = ProbeLadder( WorldPosition + Vector3.Up * (height * 0.72f), intoWall, reach, out var chest );
		var waistHit = ProbeLadder( WorldPosition + Vector3.Up * (height * 0.32f), intoWall, reach, out var waist );
		var feetHit = ProbeLadder( WorldPosition + Vector3.Up * 6f, intoWall, reach, out var feet );

		// Climbing down onto solid ground: dismount smoothly onto the floor.
		if ( Controller.WishVelocity.z < -10f ) {
			var ground = Scene.Trace.Ray( WorldPosition + Vector3.Up * 4f, WorldPosition + Vector3.Down * 6f )
				.WithoutTags( ProbeSkipTags )
				.IgnoreGameObjectHierarchy( GameObject )
				.Run();
			if ( ground.Hit && !ground.StartedSolid && ground.Normal.z >= 0.7f && !IsClimbable( ground.Surface ) ) {
				Detach( 0.25f );
				return;
			}
		}

		// Reaching the top of the ladder while climbing up: crest smoothly over the ledge.
		if ( Controller.WishVelocity.z > 10f && !chestHit && !waistHit ) {
			_crestingTop = true;
			Detach( 0.3f );
			return;
		}

		if ( chestHit ) {
			UpdateAnchor( chest );
			return;
		}
		if ( waistHit ) {
			UpdateAnchor( waist );
			return;
		}
		if ( feetHit ) {
			UpdateAnchor( feet );
			return;
		}

		// Lost contact with the climbable surface (walked off the side or bottom).
		Detach( 0.15f );
	}

	void Attach( in SceneTraceResult hit ) {
		UpdateAnchor( hit );
		_attached = true;
		_crestingTop = false;
		Controller.PreventGrounding( 0.1f );
	}

	void UpdateAnchor( in SceneTraceResult hit ) {
		var flatNormal = hit.Normal.WithZ( 0 );
		if ( flatNormal.LengthSquared > 1e-4f )
			_ladderNormal = flatNormal.Normal;
		_ladderPoint = hit.HitPosition;
		_ladderSurface = hit.Surface;
	}

	void Detach( float cooldown ) {
		_attached = false;
		_reattachCooldown = MathF.Max( _reattachCooldown, cooldown );
	}

	bool ProbeLadder( Vector3 origin, Vector3 direction, float distance, out SceneTraceResult result ) {
		var tr = Scene.Trace.Ray( origin, origin + direction * distance )
			.Radius( 4f )
			.WithoutTags( ProbeSkipTags )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		if ( tr.Hit && !tr.StartedSolid && IsClimbable( tr.Surface ) && MathF.Abs( tr.Normal.z ) < 0.7f ) {
			result = tr;
			return true;
		}

		result = default;
		return false;
	}

	static bool IsClimbable( Surface surface ) {
		if ( surface is null ) return false;
		return surface.HasTag( "climbable" )
			|| ClimbableSurfaces.IsClimbableSurface( surface.ResourceName, surface.Tags );
	}

	void PlayRungSound() {
		if ( _ladderSurface is null ) return;
		var sound = _leftFoot ? _ladderSurface.SoundCollection.FootLeft : _ladderSurface.SoundCollection.FootRight;
		sound ??= _ladderSurface.SoundCollection.FootLeft ?? _ladderSurface.SoundCollection.FootRight;
		_leftFoot = !_leftFoot;
		if ( sound is null ) return;

		var handle = Sound.Play( sound, WorldPosition + Vector3.Up * 20f );
		if ( handle is not null )
			handle.Volume *= 0.65f;
	}
}
