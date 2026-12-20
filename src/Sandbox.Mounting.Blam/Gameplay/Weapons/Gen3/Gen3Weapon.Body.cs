using System;
using Halo.Vehicles;
using Halo2.Combat;
using Halo2.Data;
using HaloShared;

namespace HaloWeapons;

// Third-person body animation retargeting (for ALL Halo 3 weapons via mp_masterchief.jmad over HaloBodyPose)
// and Halo 3's over-the-shoulder support-weapon camera (camera\biped_support_camera.trak via HaloObserver).
public sealed partial class Gen3Weapon
{
	SpartanAnimation BodyAnimation => Body?.Halo2Animation;
	bool _bodyIsElite;

	protected override string BodyGameIdent => GameIdent;

	protected override HaloBodyPose CreateBody()
	{
		_bodyIsElite = HaloBodyPose.IsEliteModel( Owner?.Controller?.Renderer?.Model );
		return HaloBodyPose.CreateGen3( GameIdent, Owner?.Controller?.Renderer?.Model );
	}

	protected override void SyncBodyForRenderer( SkinnedModelRenderer renderer )
	{
		if ( !string.Equals( GameIdent, "haloreach", StringComparison.OrdinalIgnoreCase ) ) return;
		var elite = HaloBodyPose.IsEliteModel( renderer?.Model );
		if ( Body is not null && elite != _bodyIsElite )
			ResetBody();
	}

	// Without Halo 3's Spartan model mounted, weapons still fall back to Sandbox's hold bone.
	protected override bool HoldsWithoutBody => true;

	protected override bool ApplyBody( SkinnedModelRenderer renderer, Transform root, PlayerController controller, Vector2 throttle, float yaw, Vector3 local )
	{
		SpartanAnimation.AbilityInput ability = default;
		var upperBody = true;
		if ( string.Equals( GameIdent, "haloreach", StringComparison.OrdinalIgnoreCase )
			&& ReachArmorAbilityController.For( controller ) is { } reachAbility
			&& reachAbility.TryGetBodyAnimation( out var abilityInput, out var rootRotOverride ) )
		{
			ability = abilityInput;
			upperBody = !ability.FullBody;
			if ( rootRotOverride is { } rot )
			{
				root = root.WithRotation( rot );
				yaw = ((controller.EyeAngles.yaw - rot.Yaw()) % 360 + 540) % 360 - 180;
				local = rot.Inverse * controller.Velocity;
				throttle = new Vector2( local.x, local.y ) / (2.25f * WorldUnits.WorldScale);
				if ( throttle.Length > 1 ) throttle = throttle.Normal;
			}
		}

		var input = new SpartanAnimation.Input(
			throttle,
			new Angles( controller.EyeAngles.pitch, yaw, 0 ),
			local / HaloUnits.WorldScale,
			!controller.IsOnGround,
			controller.IsDucking,
			Tag,
			Overheated,
			DualWielding ? LeftWeapon?.Tag : null,
			DualWielding && LeftWeapon?.Overheated == true,
			ability );
		return Body.Apply( renderer, root, input, upperBody );
	}

	protected override void PlaceOnHand( SkinnedModelRenderer renderer )
	{
		if ( HeldPlacement( WorldModel, Tag, left: false ) is { } placed ) WorldModel.WorldTransform = placed;
		else PlaceOnHoldBone( renderer );
	}

	// Halo 3 attaches a held weapon to the biped's "right_hand" / "left_hand" marker by preferred_gun_node ("right_hand_mc")
	// if the weapon has it, else by weapon.handle_node, else at the weapon model's origin (units.cpp:2466-2491).
	Transform? HeldPlacement( GameObject modelObject, WeaponTag tag, bool left )
	{
		if ( Body is null || !modelObject.IsValid() || modelObject.GetComponent<ModelRenderer>()?.Model is not { } weapon )
			return null;
		var posed = left ? Body.LeftHandMarker( "left_hand" ) : Body.HandMarker( "right_hand" );
		if ( posed is null ) return null;
		var by = !left ? weapon.Attachments?.Get( "right_hand_mc" ) : null;
		if ( by is null && !string.IsNullOrEmpty( tag?.HandleNode ) ) by = weapon.Attachments?.Get( tag.HandleNode );
		return by is null ? posed.Value.WithScale( 1 ) : posed.Value.WithScale( 1 ).ToWorld( by.WorldTransform.ToLocal( global::Transform.Zero ) );
	}

	// Third-person body action events mirrored across all machines (same pattern as Halo2Weapon.Body.cs).
	enum BodyAct { Reload, Chamber, Ready, PutAway, Overheat, Throw, Melee }

	void BodyAction( BodyAct act, Hand hand = Hand.Right, string label = null )
	{
		PlayBodyAction( act, hand, label );
		BroadcastBodyAction( (int)act, (int)hand, label );
	}

	[Rpc.Broadcast( NetFlags.Unreliable )]
	void BroadcastBodyAction( int act, int hand, string label )
	{
		if ( Rpc.Caller == Connection.Local ) return;
		PlayBodyAction( (BodyAct)act, (Hand)hand, label );
	}

	void PlayBodyAction( BodyAct act, Hand hand, string label )
	{
		var animation = EnsureBody()?.Halo2Animation;
		if ( animation is null ) return;
		switch ( act )
		{
			case BodyAct.Reload: animation.Reloaded( hand ); break;
			case BodyAct.Chamber: animation.Chambered( hand ); break;
			case BodyAct.Ready: animation.Readied( hand ); break;
			case BodyAct.PutAway: animation.PutAway( hand ); break;
			case BodyAct.Overheat: animation.Overheating( hand ); break;
			case BodyAct.Throw: animation.ThrewGrenade(); break;
			case BodyAct.Melee: if ( !string.IsNullOrEmpty( label ) ) animation.Melee( label ); break;
		}
	}

	// ---- Halo 3 Support Weapon Third-Person Camera (camera\biped_support_camera.trak) ----

	// Control points from Halo 3's camera\biped_support_camera.trak (world units in heading frame: +x fwd, +y left, +z up),
	// and each point's authored pitch in radians (up positive, matching compute_t_from_pitch).
	static readonly Vector3[] SupportCameraPoints =
	[
		new(  0.1202f, -0.1750f,  0.3039f ), // -90 deg
		new( -0.1279f, -0.1750f,  0.3245f ), // -60 deg
		new( -0.3039f, -0.1750f,  0.3189f ), // -45 deg
		new( -0.4462f, -0.1750f,  0.2824f ), // -30 deg
		new( -0.5548f, -0.1750f,  0.2129f ), // -20 deg
		new( -0.6480f, -0.1750f,  0.0899f ), // -10 deg
		new( -0.6922f, -0.1750f, -0.0513f ), //   0 deg (level: ~71.5" back, ~18" right shoulder)
		new( -0.6895f, -0.1750f, -0.1410f ), // +10 deg
		new( -0.6724f, -0.1750f, -0.2354f ), // +20 deg
		new( -0.6117f, -0.1750f, -0.3328f ), // +30 deg
		new( -0.4923f, -0.1750f, -0.4254f ), // +45 deg
		new( -0.3411f, -0.1750f, -0.4724f ), // +60 deg
		new( -0.0936f, -0.1750f, -0.4844f ), // +90 deg
	];

	static readonly float[] SupportCameraPitches =
	[
		-90f.DegreeToRadian(), -60f.DegreeToRadian(), -45f.DegreeToRadian(), -30f.DegreeToRadian(),
		-20f.DegreeToRadian(), -10f.DegreeToRadian(),   0f,                   10f.DegreeToRadian(),
		 20f.DegreeToRadian(),  30f.DegreeToRadian(), 45f.DegreeToRadian(),  60f.DegreeToRadian(),
		 90f.DegreeToRadian(),
	];

	// Control points from Halo: Reach's camera\biped_turret_camera.trak (15 uniform pitch steps from -90 to +90 deg).
	static readonly Vector3[] ReachSupportCameraPoints =
	[
		new(  0.0500f, -0.1800f,  0.4500f ),
		new( -0.0761f, -0.1800f,  0.4986f ),
		new( -0.2148f, -0.1800f,  0.5048f ),
		new( -0.3518f, -0.1800f,  0.4673f ),
		new( -0.4737f, -0.1800f,  0.3895f ),
		new( -0.5691f, -0.1800f,  0.2786f ),
		new( -0.6295f, -0.1800f,  0.1447f ),
		new( -0.6500f, -0.1800f,  0.0000f ),
		new( -0.6302f, -0.1800f, -0.1417f ),
		new( -0.5745f, -0.1800f, -0.2676f ),
		new( -0.4909f, -0.1800f, -0.3680f ),
		new( -0.3901f, -0.1800f, -0.4368f ),
		new( -0.2837f, -0.1800f, -0.4716f ),
		new( -0.1836f, -0.1800f, -0.4741f ),
		new( -0.1000f, -0.1800f, -0.4500f ),
	];

	static readonly float[] ReachSupportCameraPitches = Enumerable.Range( 0, 15 ).Select( i => (-90f + i * (180f / 14f)).DegreeToRadian() ).ToArray();

	readonly HaloObserver _supportObserver = new();
	readonly HaloObserver.Command _supportPending = new();
	float _lastSupportCamera = -1;

	void ResetSupportObserver()
	{
		_lastSupportCamera = -1;
		_supportObserver.Clear();
	}

	// Evaluates the support-weapon camera track at up-positive pitch (radians) using piecewise pitch-to-t mapping
	// and Halo's 4-point Newton forward-difference cubic spline.
	Vector3 SampleSupportTrack( float pitch )
	{
		var reach = string.Equals( GameIdent, "haloreach", StringComparison.OrdinalIgnoreCase );
		var points = reach ? ReachSupportCameraPoints : SupportCameraPoints;
		var pitches = reach ? ReachSupportCameraPitches : SupportCameraPitches;
		var count = points.Length;
		var t = 0f;
		if ( pitch <= pitches[0] )
		{
			t = 0f;
		}
		else if ( pitch >= pitches[^1] )
		{
			t = 1f;
		}
		else
		{
			for ( var i = 0; i < count - 1; i++ )
			{
				if ( pitch <= pitches[i + 1] )
				{
					var seg = (pitch - pitches[i]) / MathF.Max( 1e-6f, pitches[i + 1] - pitches[i] );
					t = (i + seg) / (count - 1);
					break;
				}
			}
		}

		var frame = (int)((count - 1) * t);
		var index = Math.Clamp( frame - 1, 0, count - 4 );
		var h = 1f / (count - 1);
		var t0 = index * h;
		return new Vector3(
			NewtonCubic( points[index].x, points[index + 1].x, points[index + 2].x, points[index + 3].x, t0, h, t ),
			NewtonCubic( points[index].y, points[index + 1].y, points[index + 2].y, points[index + 3].y, t0, h, t ),
			NewtonCubic( points[index].z, points[index + 1].z, points[index + 2].z, points[index + 3].z, t0, h, t ) );
	}

	static float NewtonCubic( float f0, float f1, float f2, float f3, float t0, float h, float t )
	{
		f3 -= f2;
		f2 -= f1;
		f1 -= f0;
		f3 -= f2;
		f2 -= f1;
		return f0 + (t - t0) / h * (f1 + (t - (t0 + h)) * (f2 + (t - (t0 + 2 * h)) * (f3 - f2) / (3 * h)) / (2 * h));
	}

	bool SupportLevelTest( Vector3 from, Vector3 to, out float fraction )
	{
		var start = from * HaloUnits.WorldScale;
		var end = to * HaloUnits.WorldScale;
		var tr = Scene.Trace.Ray( start, end )
			.WithoutTags( "player", "trigger", "viewmodel", "firstperson", "projectile" )
			.IgnoreGameObjectHierarchy( Owner?.GameObject )
			.Run();
		fraction = tr.Fraction;
		return tr.Hit;
	}

	void ApplySupportCamera( CameraComponent camera, ref CameraView view )
	{
		if ( !IsSupportWeapon || Owner?.Controller is not { } controller )
		{
			_lastSupportCamera = -1;
			return;
		}

		// Clamp look pitch to the weapon's support_third_person_camera_range (Halo up-positive -> s&box down-positive).
		var eyes = controller.EyeAngles;
		if ( Tag?.SupportThirdPersonCameraRange is { Length: >= 2 } range && range[1] > range[0] )
		{
			var clamped = Math.Clamp( eyes.pitch, -range[1], -range[0] );
			if ( clamped != eyes.pitch )
			{
				eyes.pitch = clamped;
				controller.EyeAngles = eyes;
			}
		}

		var dt = Time.Delta;
		var starting = _lastSupportCamera < 0 || Time.Now - _lastSupportCamera > 0.5f;
		if ( starting )
		{
			// Seed the observer right at the player's eye so transitioning into 3P eases out smoothly over 0.5s.
			_supportObserver.Clear();
			_supportPending.Clear();
			_supportPending.Valid = true;
			_supportPending.FocusPosition = EyePosition / HaloUnits.WorldScale;
			_supportPending.Forward = eyes.Forward;
			_supportPending.Up = eyes.ToRotation().Up;
			_supportPending.FocusDistance = 0f;
			_supportPending.Fov = view.FieldOfView.DegreeToRadian();
			_supportObserver.Update( _supportPending, 0f, SupportLevelTest );
		}
		_lastSupportCamera = Time.Now;

		var yaw = eyes.yaw.DegreeToRadian();
		var pitch = Math.Clamp( -eyes.pitch.DegreeToRadian(), -MathF.PI / 2f, MathF.PI / 2f );
		var forward = new Vector3( MathF.Cos( yaw ) * MathF.Cos( pitch ), MathF.Sin( yaw ) * MathF.Cos( pitch ), MathF.Sin( pitch ) );
		var right = new Vector3( forward.y, -forward.x, 0 );
		right = right.Length > 0 ? right.Normal : new Vector3( 1, 0, 0 );
		var up = Vector3.Cross( right, forward );

		var track = SampleSupportTrack( pitch );
		var depth = track.Length;

		_supportPending.Clear();
		_supportPending.Valid = true;
		_supportPending.FocusPosition = EyePosition / HaloUnits.WorldScale;
		_supportPending.FocusOffset = new Vector3( depth * MathF.Cos( pitch ) + track.x, -track.y, depth * MathF.Sin( pitch ) + track.z );
		_supportPending.FocusDistance = depth;
		_supportPending.Forward = forward;
		_supportPending.Up = up;
		_supportPending.FocusVelocity = controller.Velocity / (HaloUnits.WorldScale * HaloUnits.TicksPerSecond);
		_supportPending.Fov = view.FieldOfView.DegreeToRadian();
		if ( starting )
		{
			_supportPending.Timer = 0.5f;
			_supportPending.ForceTime = true;
		}

		_supportObserver.Update( _supportPending, dt, SupportLevelTest );
		view.Position = _supportObserver.Position * HaloUnits.WorldScale;
		view.Rotation = Rotation.LookAt( _supportObserver.ResultForward, _supportObserver.ResultUp );

		// Keep the camera's own transform (and audio listener) synced with the over-the-shoulder view.
		camera.WorldPosition = view.Position;
		camera.WorldRotation = view.Rotation;
	}
}
