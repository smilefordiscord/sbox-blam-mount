using Blam.Gen3;
using Halo2.Combat;
using Halo2.Data;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Gen3;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// The scene owns shots so a dropped, switched or destroyed weapon can't cancel them.
// All machines simulate the visuals. Only the host applies damage and impulses.
public sealed partial class Gen3Shots : GameObjectSystem<Gen3Shots>
{
	// Who fired what, and the Gen3 game (mount ident) the shot's tags come from.
	readonly record struct Source( GameObject Attacker, GameObject Weapon, string Path, string Game );

	sealed class Shot
	{
		public Source Source;
		public GameObject Model, Trail, Attached, Ignore;
		public WeaponProjectile Projectile;
		public Guid Target;
		public Vector3 Position, PrevPosition, Velocity, Normal, Offset;
		public float Distance, Elapsed, Fuse, Timer, TurnRate, DamageScale, Limit;
		public bool TimerRunning, Resting, Contact, Floor, Super, Spent, FlybyPlayed, Tethered;
		public int Generation, LatchTicks;
		public HaloRandom Random;
		public string Burn;
		public ProjectileDrawing Drawing;
		public ModelRenderer Renderer;
		public GameObject Controls, Countdown;
		public WeaponProjectile.Attachment Attachment, SoundAttachment;
		public Gen3SoundPlayer.ActiveLoop FlightSound;
		public bool Tracer, DrawEffects;
		bool _wasResting;

		public void Destroy( bool finish = false )
		{
			if ( FlightSound is not null )
			{
				FlightSound.Stop( Position, playEnd: false );
				FlightSound = null;
			}
			if ( Trail.IsValid() && finish && Tracer )
			{
				// Let the particle tick sample the exact endpoint even for a first-step hit.
				var trail = Trail;
				trail.WorldPosition = Position;
				trail.Transform.ClearInterpolation();
				HaloTickSystem.After( trail.Scene, Dt * 2, () => { if ( trail.IsValid() ) trail.Destroy(); } );
			}
			else if ( Trail.IsValid() ) Trail.Destroy();
			if ( Countdown.IsValid() ) Countdown.Destroy();
			if ( Model.IsValid() ) Model.Destroy();
		}

		public void Draw( float fraction )
		{
			var pos = Resting ? Position : PrevPosition.LerpTo( Position, fraction );
			if ( Countdown.IsValid() ) Countdown.WorldPosition = pos;
			if ( _wasResting != Resting )
			{
				_wasResting = Resting;
				var next = Projectile.TrailAttachment( Resting );
				if ( next != Attachment )
				{
					if ( Trail.IsValid() ) Trail.Destroy();
					Attachment = next;
					Trail = Gen3Weapon.Play( Source.Game, next?.Type, pos, Normal, looping: true );
					Controls = Trail.IsValid() ? EffectControls.Find( Trail, Gen3ParticleEffects.ControlsName ) : null;
				}
				var nextSound = Projectile.SoundAttachment( Resting );
				if ( nextSound != SoundAttachment )
				{
					FlightSound?.Stop( pos, playEnd: false );
					FlightSound = null;
					SoundAttachment = nextSound;
				}
			}
			if ( SoundAttachment?.Type is { } lsnd )
			{
				if ( FlightSound is null || !FlightSound.IsActive )
					FlightSound = Gen3SoundPlayer.StartLoop( Source.Game, lsnd, pos, firstPerson: false, source: this );
				FlightSound?.Update( pos, 1f );
			}
			if ( !DrawEffects ) return;
			var drawn = Drawing?.Drawn( pos, Contact ) ?? pos;
			var orientation = Velocity.LengthSquared > 0 ? Rotation.LookAt( Velocity.Normal )
				: Model.IsValid() ? Model.WorldRotation : Rotation.LookAt( Normal.LengthSquared > 0 ? Normal : Vector3.Up );
			if ( Model.IsValid() )
			{
				Model.WorldPosition = drawn;
				Model.WorldRotation = orientation;
				Drawing?.LeaveViewModel( Model, pos, Contact, true );
			}
			if ( !Trail.IsValid() ) return;
			var marker = Renderer.IsValid() && !string.IsNullOrEmpty( Attachment?.Marker )
				? Renderer.GetAttachmentObject( Attachment.Marker ) : null;
			Trail.WorldPosition = marker.IsValid() ? marker.WorldPosition : drawn;
			Trail.WorldRotation = marker.IsValid() ? marker.WorldRotation : orientation;
			if ( Controls.IsValid() )
			{
				var distance = WorldUnits.ToWorldUnits( Distance );
				Controls.LocalPosition = new Vector3( Projectile.EffectScale( Attachment.PrimaryScale, Resting, distance ),
					Projectile.EffectScale( Attachment.SecondaryScale, Resting, distance ), 0 );
			}
		}
	}

	readonly List<Shot> _flying = new();
	readonly record struct Pending( Source Source, string Path, Vector3 Origin, Vector3 Direction, float Speed,
		int Seed, float Scale, int Generation, int Delay );
	readonly List<Pending> _pending = new();
	static Gen3CombatData DataOf( Source source ) => Gen3Mount.Find( source.Game )?.Combat;
	const float Dt = WorldUnits.TickInterval;
	const string GrenadeRoot = "objects/weapons/grenade/";
	static readonly string[] Grenades = [
		GrenadeRoot + "frag_grenade/frag_grenade.proj",
		GrenadeRoot + "plasma_grenade/plasma_grenade.proj",
		GrenadeRoot + "claymore_grenade/claymore_grenade.proj",
		GrenadeRoot + "firebomb_grenade/projectiles/firebomb_grenade.proj"
	];

	public Gen3Shots( Scene scene ) : base( scene ) =>
		Listen( Stage.StartUpdate, 12, Tick, "Halo3.Projectiles" );

	void Tick()
	{
		if ( _flying.Count == 0 && _pending.Count == 0 ) return;
		DropOrphans();
		for ( var tick = 0; tick < HaloTick.Advanced; tick++ )
		{
			for ( var i = _pending.Count - 1; i >= 0; i-- )
			{
				var part = _pending[i];
				if ( part.Delay > 1 ) _pending[i] = part with { Delay = part.Delay - 1 };
				else
				{
					_pending.RemoveAt( i );
					SpawnPart( part );
				}
			}
			for ( var i = _flying.Count - 1; i >= 0; i-- )
			{
				var shot = _flying[i];
				shot.PrevPosition = shot.Position;
				if ( !shot.Spent && Advance( shot ) )
					continue;
				shot.Destroy( finish: true );
				_flying.RemoveAt( i );
			}
		}
		if ( !Application.IsDedicatedServer )
		{
			var fraction = HaloTick.Fraction;
			for ( var i = 0; i < _flying.Count; i++ )
				_flying[i].Draw( fraction );
		}
	}

	// Shots of a game whose mount has gone go with it.
	void DropOrphans()
	{
		for ( var i = _flying.Count - 1; i >= 0; i-- )
		{
			if ( DataOf( _flying[i].Source ) is not null ) continue;
			_flying[i].Destroy();
			_flying.RemoveAt( i );
		}
		_pending.RemoveAll( p => DataOf( p.Source ) is null );
	}

	void ClearShots()
	{
		foreach ( var shot in _flying ) shot.Destroy();
		_flying.Clear();
		_pending.Clear();
	}

	public override void Dispose()
	{
		ClearShots();
		base.Dispose();
	}

	internal void DetachFrom( GameObject target )
	{
		if ( !target.IsValid() ) return;
		for ( var i = 0; i < _flying.Count; i++ )
		{
			var shot = _flying[i];
			if ( shot.Attached != target ) continue;
			if ( shot.Projectile?.ProjectileFlags.Contains( "cannot be detached by equipment" ) == true ) continue;
			shot.Attached = null;
			shot.Resting = false;
			shot.Velocity = Vector3.Down * 24f;
		}
	}

	internal void BreakTrackingOn( GameObject target )
	{
		if ( !target.IsValid() ) return;
		var id = target.Id;
		for ( var i = 0; i < _flying.Count; i++ )
			if ( _flying[i].Target == id ) _flying[i].Target = default;
	}

	// Returns true while a tethered grenade from weapon is still live, with its distance in metres and arming state.
	internal bool TetheredStatus( GameObject weapon, Vector3 eye, out float distanceMeters, out bool armed )
	{
		distanceMeters = 0f;
		armed = false;
		if ( !weapon.IsValid() ) return false;
		for ( var i = _flying.Count - 1; i >= 0; i-- )
		{
			var shot = _flying[i];
			if ( shot.Spent || !shot.Tethered || shot.Source.Weapon != weapon ) continue;
			distanceMeters = WorldUnits.ToWorldUnits( (shot.Position - eye).Length ) * 3.048f;
			armed = shot.LatchTicks > WorldUnits.SecondsToTicks( shot.Projectile.MaximumLatchTimeToArm );
			return true;
		}
		return false;
	}

	// Releases a weapon's tethered grenade: armed holds super-detonate with EMP, short taps unlatch to their normal bounce fuse.
	internal void ReleaseTether( GameObject weapon, int heldTicks )
	{
		if ( !weapon.IsValid() ) return;
		for ( var i = _flying.Count - 1; i >= 0; i-- )
		{
			var shot = _flying[i];
			if ( shot.Spent || !shot.Tethered || shot.Source.Weapon != weapon ) continue;
			shot.Tethered = false;
			var armTicks = WorldUnits.SecondsToTicks( shot.Projectile.MaximumLatchTimeToArm );
			if ( Math.Max( shot.LatchTicks, heldTicks ) > armTicks )
			{
				shot.Super = true;
				Detonate( shot, shot.Resting );
				shot.Spent = true;
				shot.Destroy( finish: true );
				_flying.RemoveAt( i );
			}
		}
	}

	internal void Grenade( Gen3Weapon weapon, int type, Vector3 aim, int seed )
	{
		if ( (uint)type >= Grenades.Length ) return;
		var source = new Source( weapon.Owner.GameObject, weapon.GameObject, Grenades[type], weapon.GameIdent );
		if ( DataOf( source ) is not { } data || data.Projectile( Grenades[type] ) is not { } p ) return;
		// Grenade proj tags have zero initial speed. The multiplayer biped supplies the throw speed.
		var velocity = aim * WorldUnits.ToInches( data.GrenadeVelocity ) + (weapon.Owner.Controller?.Velocity ?? Vector3.Zero);
		Launch( source, p, weapon.EyePosition, velocity, seed, weapon.EyePosition, true );
	}

	internal void Fire( Gen3Weapon weapon, BarrelTag barrel, WeaponProjectile projectile, Vector3 aim,
		int seed, float error, Vector3 muzzle, bool tracer, Guid target = default, float damageScale = 1,
		bool left = false, string weaponPath = null, float dual = 0 )
	{
		var eye = weapon.EyePosition;
		var weaponObj = left && weapon.LeftWeapon.IsValid() ? weapon.LeftWeapon.GameObject : weapon.GameObject;
		var source = new Source( weapon.Owner.GameObject, weaponObj, weaponPath ?? weapon.WeaponTag, weapon.GameIdent );
		var origin = eye;
		if ( barrel.FirstPersonOffsets?.FirstOrDefault()?.FirstPersonOffset is { } offset )
		{
			var local = WorldUnits.ToWorld( offset );
			if ( left ) local.y = -local.y;
			var at = eye + Rotation.LookAt( aim ) * local;
			if ( !UnitTrace.Trace( Scene, eye, at ).IgnoreGameObjectHierarchy( source.Attacker ).Run().Hit ) origin = at;
		}

		var velocity = weapon.Owner.Controller?.Velocity ?? Vector3.Zero;
		var cone = projectile.ConicalSpread.FirstOrDefault();
		var count = cone?.Count ?? Math.Max( 1, barrel.ProjectilesPerShot );
		var identicalError = barrel.HasFlag( "projectiles have identical error" );
		Vector3 sharedDir = aim;
		if ( identicalError && cone is null && error >= 0 && barrel.ErrorAngle is { Length: >= 2 } )
		{
			var sharedRand = new HaloRandom( seed );
			var (low, high) = barrel.ErrorAngleBounds( dual );
			sharedDir = sharedRand.InCone( aim, barrel.MinimumError, low + error * (high - low) );
		}
		for ( var i = 0; i < count; i++ )
		{
			var random = new HaloRandom( seed + i * 7919 );
			var direction = identicalError ? sharedDir : aim;
			if ( cone is not null )
			{
				var (radius, azimuth) = cone.Sample( i, random.Float(), random.Float() );
				var (sin, cos) = MathF.SinCos( azimuth );
				var angle = radius.DegreeToRadian();
				direction = Rotation.LookAt( aim ) * new Vector3( MathF.Cos( angle ), cos * MathF.Sin( angle ), sin * MathF.Sin( angle ) );
			}
			else if ( !identicalError && error >= 0 && barrel.ErrorAngle is { Length: >= 2 } )
			{
				var (low, high) = barrel.ErrorAngleBounds( dual );
				direction = random.InCone( aim, barrel.MinimumError, low + error * (high - low) );
			}

			var speed = WorldUnits.ToInches( projectile.InitialVelocity ) + MathF.Max( 0f, Vector3.Dot( velocity, direction ) );
			Launch( source, projectile, origin, direction * speed, (int)random.NextUInt(), muzzle, tracer, target, damageScale );
		}
	}

	void Launch( Source source, WeaponProjectile p, Vector3 position, Vector3 velocity, int seed, Vector3 muzzle,
		bool tracer, Guid target = default, float scale = 1, int generation = 0 )
	{
		if ( DataOf( source ) is not { } data ) return;
		var random = new HaloRandom( seed );
		if ( p.SupportsTethering && source.Weapon.IsValid() )
		{
			for ( var i = 0; i < _flying.Count; i++ )
				if ( _flying[i].Source.Weapon == source.Weapon && _flying[i].Tethered ) _flying[i].Tethered = false;
		}
		var shot = new Shot {
			Source = source, Projectile = p, Position = position, PrevPosition = position, Velocity = velocity,
			DamageScale = scale, Target = target, Generation = generation, Tethered = p.SupportsTethering,
			Limit = p.MaximumRange > 0 ? WorldUnits.ToInches( p.MaximumRange ) : float.PositiveInfinity,
			TurnRate = random.Float( p.GuidedAngularVelocityLower, p.GuidedAngularVelocityUpper ),
			Fuse = p.Fuse( random.Float(), false ), Random = random
		};
		// Only some effect attachments carry repeating damage, such as firebomb patches.
		if ( Networking.IsHost && p.Timer is [> 0, ..] )
			foreach ( var attachment in p.Attachments )
				if ( attachment.Type?.EndsWith( ".effe" ) == true )
					foreach ( var (part, _) in data.ShotParts( attachment.Type ) )
						if ( part.Type.Class.ToString() == "jpt!" ) shot.Burn = part.Type.ToString().Replace( '\\', '/' );

		if ( !Application.IsDedicatedServer )
		{
			shot.Attachment = p.TrailAttachment( false );
			if ( shot.Attachment?.Type is { } trail )
			{
				var token = Gen3ParticleLibrary.Token( source.Game, HaloPaths.WithoutExtension( trail ).Replace( '/', '\\' ) );
				var events = Gen3ParticleLibrary.Of( token )?.Get( token )?.Tag?.Events;
				// Tracer spacing applies to ribbons. A plasma bolt's light volume is the bolt itself.
				shot.Tracer = events is { Count: > 0 } && events.All( e => e.ParticleSystems.Count == 0
					&& e.Parts.Count > 0 && e.Parts.All( part => part.Type?.Class.ToString() == "cntl" ) );
				if ( (tracer || !shot.Tracer) && events?.Any( e => e.ParticleSystems.Count > 0 || e.Parts.Count > 0 ) != false )
					shot.Trail = Gen3Weapon.Play( source.Game, trail, muzzle, velocity.Normal, looping: true );
				if ( shot.Trail.IsValid() )
				{
					shot.Controls = EffectControls.Find( shot.Trail, Gen3ParticleEffects.ControlsName );
					if ( shot.Tracer ) Gen3ParticleWorld.SeedTracer( shot.Trail, muzzle );
				}
			}
			if ( MountResources.LoadModel( source.Game, p.Model ) is { } model )
			{
				shot.Model = Scene.CreateLocalObject( "projectile" );
				shot.Model.Tags.Add( "projectile" );
				shot.Renderer = shot.Model.AddComponent<ModelRenderer>();
				shot.Renderer.Model = model;
			}
			shot.SoundAttachment = p.SoundAttachment( false );
			shot.DrawEffects = shot.Trail.IsValid() || shot.Model.IsValid() || p.Attachments.Length > 1 || shot.Attachment is null && p.Attachments.Length > 0;
			if ( shot.DrawEffects && muzzle != position && p.MaximumRange > 0 )
			{
				var level = Scene.Trace.Ray( position, position + velocity.Normal * shot.Limit ).WithoutTags( Halo2Unit.NotLevel ).Run();
				shot.Drawing = new ProjectileDrawing();
				shot.Drawing.DrawFrom( position, muzzle, level.Hit ? level.Distance : shot.Limit );
			}
			if ( shot.Model.IsValid() && Halo2Unit.For( source.Attacker ) is { IsLocalPlayer: true } )
			{
				shot.Drawing ??= new ProjectileDrawing();
				shot.Drawing.BehindViewModel = true;
				shot.Drawing.ShowRenderers( shot.Model, false );
			}
		}
		// Fast rounds get a movement step on their firing tick.
		if ( data.MovesOnFiringTick( p ) && !Advance( shot ) ) { shot.Destroy( finish: true ); return; }
		shot.Draw( 1f );
		_flying.Add( shot );
	}

	bool Advance( Shot shot )
	{
		var p = shot.Projectile;
		shot.Elapsed += Dt;
		shot.LatchTicks++;
		if ( shot.Elapsed > 20 ) return false; // A zero-range thrown object may fall out of the level.
		if ( shot.Tethered && p.MaximumLatchTimeToDetonate > 0 && shot.Elapsed >= p.MaximumLatchTimeToDetonate )
		{
			shot.Super = true;
			shot.Tethered = false;
			return Detonate( shot, shot.Resting );
		}
		if ( shot.Attached.IsValid() )
			shot.Position = shot.Attached.WorldPosition + shot.Attached.WorldRotation * shot.Offset;

		var canTickTimer = !shot.Tethered;
		if ( canTickTimer && !shot.TimerRunning && shot.Fuse > 0 && p.StartsTimer( shot.Contact, shot.Floor, shot.Resting ) )
		{
			shot.TimerRunning = true;
			shot.Countdown = Gen3Weapon.Play( shot.Source.Game, p.DetonationStarted, shot.Position, shot.Normal );
		}
		if ( shot.TimerRunning && canTickTimer ) shot.Timer += Dt;
		if ( shot.Burn is not null && shot.Resting )
			Area( shot.Source, shot.Burn, shot.Position, shot.Normal, shot.DamageScale, (int)shot.Random.NextUInt() );
		if ( shot.TimerRunning && canTickTimer && shot.Timer >= shot.Fuse && (shot.Super || shot.Elapsed >= p.ArmingTime) )
			return Detonate( shot, shot.Resting );
		if ( shot.Resting ) return true;

		var speed = shot.Velocity.Length;
		if ( speed < 0.001f ) return Detonate( shot, false );
		var distance = WorldUnits.ToWorldUnits( shot.Distance );
		var acceleration = p.Speed( distance + WorldUnits.ToWorldUnits( speed * Dt ) ) - p.Speed( distance );
		shot.Velocity += shot.Velocity.Normal * WorldUnits.ToInches( acceleration );
		Guide( shot );
		var gravity = HaloUnits.Gravity * p.AirGravityScale * Dt;
		shot.Velocity.z -= gravity * 0.5f;
		var time = Dt;
		for ( var i = 0; i < 8 && time > 0 && !shot.Resting; i++ )
		{
			var length = MathF.Min( shot.Limit - shot.Distance, shot.Velocity.Length * time );
			if ( !(length > 0) ) return Detonate( shot, false );
			var end = shot.Position + shot.Velocity.Normal * length;
			var trace = UnitTrace.Trace( Scene, shot.Position, end );
			if ( p.CollisionRadius > 0 ) trace = trace.Radius( WorldUnits.ToInches( p.CollisionRadius ) );
			if ( !shot.Contact && shot.Generation == 0 && shot.Source.Attacker.IsValid() )
				trace = trace.IgnoreGameObjectHierarchy( shot.Source.Attacker );
			if ( shot.Ignore.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( shot.Ignore );
			var hit = trace.Run();
			var segStart = shot.Position;
			var segEnd = hit.Hit ? hit.HitPosition : end;
			CheckFlyby( shot, segStart, segEnd - segStart );
			if ( !hit.Hit )
			{
				shot.Position = end;
				shot.Distance += length;
				if ( shot.Distance >= shot.Limit ) return Detonate( shot, false );
				break;
			}
			shot.Distance += hit.Distance;
			time -= hit.Distance / shot.Velocity.Length;
			if ( !Contact( shot, hit ) ) return false;
		}
		if ( !shot.Resting ) shot.Velocity.z -= gravity * 0.5f;
		return true;
	}

	void Guide( Shot shot )
	{
		if ( shot.TurnRate <= 0 || shot.Target == Guid.Empty ) return;
		Vector3 center, moveVelocity;
		if ( Halo2Unit.Find( shot.Target ) is { IsAlive: true } target )
		{
			if ( ReachArmorAbilityController.BlocksTracking( target.GameObject ) )
			{
				shot.Target = default;
				return;
			}
			center = target.Center;
			moveVelocity = target.MoveVelocity;
		}
		else if ( Scene?.Directory.FindByGuid( shot.Target ) is { } go && go.IsValid() )
		{
			if ( go.GetComponent<HavokVehicle>() is { IsValid: true } havok )
			{
				center = havok.Center;
				moveVelocity = havok.SimVelocity;
			}
			else if ( go.GetComponent<HaloVehicle>() is { IsValid: true } halo )
			{
				center = halo.WorldPosition + Vector3.Up * 36f;
				moveVelocity = halo.GetComponent<Rigidbody>()?.Velocity ?? Vector3.Zero;
			}
			else return;
		}
		else return;

		var delta = center - shot.Position;
		var speed = shot.Velocity.Length;
		if ( speed <= 0.001f ) return;
		var desired = (delta + moveVelocity * (shot.Projectile.TargetedLeadingFraction * delta.Length / speed)).Normal;
		var heading = shot.Velocity.Normal;
		var dot = Math.Clamp( Vector3.Dot( heading, desired ), -1, 1 );
		if ( dot < 0 && !shot.Projectile.ProjectileFlags.Contains( "can track behind itself" ) ) return;
		var axis = Vector3.Cross( heading, desired );
		if ( axis.LengthSquared < 0.000001f ) return;
		var angle = MathF.Min( shot.TurnRate * Dt, MathF.Acos( dot ).RadianToDegree() );
		shot.Velocity = Rotation.FromAxis( axis.Normal, angle ) * shot.Velocity;
	}

	void CheckFlyby( Shot shot, Vector3 start, Vector3 movement )
	{
		if ( Application.IsDedicatedServer || shot.FlybyPlayed || string.IsNullOrEmpty( shot.Projectile.FlybySound ) ) return;
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		// Shooter does not hear their own flyby until after a bounce/contact, matching Halo 2/3.
		if ( !shot.Contact && Halo2Unit.For( shot.Source.Attacker ) is { IsLocalPlayer: true } ) return;
		if ( ProjectileDrawing.FlybyPoint( start, movement, camera.WorldPosition, shot.Projectile.FlybySound, tag => Gen3SoundPlayer.MaximumDistance( shot.Source.Game, tag ) ) is not { } nearest ) return;
		shot.FlybyPlayed = true;
		Gen3SoundPlayer.Play( shot.Source.Game, shot.Projectile.FlybySound, nearest, firstPerson: false, source: shot );
	}

	bool Contact( Shot shot, SceneTraceResult hit )
	{
		var p = shot.Projectile;
		var data = DataOf( shot.Source );
		var unit = Halo2Unit.For( hit.GameObject );
		var vehicle = hit.GameObject?.GetComponentInParent<HaloVehicle>();
		var havokVehicle = hit.GameObject?.GetComponentInParent<HavokVehicle>();
		var isVehicle = vehicle.IsValid() || havokVehicle.IsValid();
		var target = unit?.GameObject ?? havokVehicle?.GameObject ?? vehicle?.GameObject ?? hit.GameObject;
		var velocity = shot.Velocity;
		var direction = velocity.Normal;
		var normal = hit.Normal.LengthSquared > 0 ? hit.Normal : -direction;
		var point = hit.HitPosition;
		var scale = shot.DamageScale * p.DamageScale( WorldUnits.ToWorldUnits( shot.Distance ) );
		var material = Surface( data, hit, unit );
		var angle = MathF.Asin( Math.Clamp( -Vector3.Dot( direction, normal ), 0, 1 ) ).RadianToDegree();
		var rule = p.MatchResponse( material, data.ParentMaterial, unit is not null || isVehicle, unit is not null, isVehicle,
			WorldUnits.ToWorldUnits( velocity.Length ), angle, shot.Random.Float(), shot.Tethered );
		var action = rule.Action;
		// Spike grenades have a separate attachment probe in addition to the biped response.
		if ( action == "bounce" && p.BruteGrenade is [{ AttachSampleRadius: > 0 }, ..] )
			action = "attach";

		shot.Contact = true;
		shot.Normal = normal;
		shot.Position = point + normal * 0.5f;
		shot.Ignore = null;
		if ( p.ImpactDamage is not null && action is not ("bounce (dud)" or "fizzle (ricochet)") )
			Damage( shot.Source, target, p.ImpactDamage, point, direction, scale, (int)shot.Random.NextUInt(),
				"bullet", material, hit.Hitbox?.Tags?.Has( "head" ) == true );
		if ( -Vector3.Dot( velocity, normal ) > WorldUnits.ToInches( 0.25f )
			&& (action != "bounce" || !p.ProjectileFlags.Contains( "no impact effects on bounce" )) )
		{
			var detonating = action == "impact (detonate)" || action == "overpenetrate" && p.ProjectileFlags.Contains( "overpenetration detonation" );
			Impact( data, p.MaterialEffects, material, action, point, normal, velocity, detonating ? p.DetonationEffectGround : null );
			Gen3Weapon.Play( shot.Source.Game, p.ImpactEffect, point, normal, velocity );
		}

		switch ( action )
		{
			case "fizzle":
			case "fizzle (ricochet)":
				return false;
			case "overpenetrate":
				if ( p.ProjectileFlags.Contains( "overpenetration detonation" ) ) Detonate( shot, true );
				shot.Ignore = target;
				shot.Position = hit.EndPosition + direction;
				shot.Velocity *= 1 - rule.InitialFriction;
				if ( rule.MaximumDistance > 0 )
					shot.Limit = MathF.Min( shot.Limit, shot.Distance + WorldUnits.ToInches( rule.MaximumDistance ) );
				break;
			case "attach":
				shot.Resting = true;
				shot.Velocity = Vector3.Zero;
				if ( target.IsValid() )
				{
					shot.Attached = target;
					shot.Offset = target.WorldRotation.Inverse * (shot.Position - target.WorldPosition);
					if ( p.ProjectileFlags.Contains( "detonation maximum time if attached" ) ) shot.Fuse = p.Fuse( 1, true );
					if ( unit is not null || isVehicle ) Combine( shot );
				}
				return shot.Fuse > 0 || Detonate( shot, true );
			case "bounce":
			case "bounce (dud)":
			case "turn physical":
				shot.Floor |= normal.z > 0.5f;
				shot.Target = default;
				if ( action == "bounce (dud)" ) shot.DamageScale = 0;
				var into = normal * Vector3.Dot( velocity, normal );
				shot.Velocity = (velocity - into) * (1 - rule.ParallelFriction) - into * (1 - rule.PerpendicularFriction);
				shot.Position = hit.EndPosition + normal;
				if ( p.BounceMaximumRange > 0 )
					shot.Limit = MathF.Min( shot.Limit, shot.Distance + WorldUnits.ToInches( p.BounceMaximumRange ) );
				break;
			default:
				return Detonate( shot, true );
		}

		if ( rule.AngularNoise > 0 ) shot.Velocity = shot.Random.InCone( shot.Velocity.Normal, 0, rule.AngularNoise ) * shot.Velocity.Length;
		if ( rule.VelocityNoise > 0 )
			shot.Velocity += shot.Velocity.Normal * WorldUnits.ToInches( shot.Random.Float( -rule.VelocityNoise, rule.VelocityNoise ) );
		var speed = WorldUnits.ToWorldUnits( shot.Velocity.Length );
		if ( speed < p.MinimumVelocity ) return Detonate( shot, true );
		if ( speed < 0.2f && normal.z > 0.5f )
		{
			if ( shot.Fuse <= 0 ) return Detonate( shot, true );
			shot.Resting = true;
			shot.Velocity = Vector3.Zero;
		}
		return true;
	}

	void Combine( Shot shot )
	{
		var p = shot.Projectile;
		if ( DataOf( shot.Source ) is not { } data || !data.SuperCombines( p ) ) return;
		// Don't remove entries while iterating the simulation. A combined group contributes only once.
		bool Matches( Shot other ) => other != shot && other.Attached == shot.Attached && other.Projectile == p && !other.Super && !other.Spent;
		if ( _flying.Count( Matches ) + 1 < p.SuperDetonationProjectileCount ) return;
		foreach ( var other in _flying )
			if ( Matches( other ) ) other.Spent = true;
		shot.Super = shot.TimerRunning = true;
		shot.Fuse = p.SuperDetonationTime;
		shot.Timer = 0;
	}

	bool Detonate( Shot shot, bool ground )
	{
		var p = shot.Projectile;
		var normal = ground ? shot.Normal : Vector3.Up;
		var effect = shot.Super ? p.SuperDetonation : ground ? p.DetonationEffectGround ?? p.DetonationEffectAirborne : p.DetonationEffectAirborne;
		var attached = shot.Super ? p.SuperAttachedDetonationDamage : p.AttachedDetonationDamage;
		var damage = shot.Super ? p.SuperDetonationDamage : p.DetonationDamage;
		if ( shot.Attached.IsValid() && attached is not null )
			Damage( shot.Source, shot.Attached, attached, shot.Position, -normal, shot.DamageScale, (int)shot.Random.NextUInt(), "explosion" );
		if ( damage is not null )
			Area( shot.Source, damage, shot.Position, normal, shot.DamageScale, (int)shot.Random.NextUInt() );
		Gen3Weapon.Play( shot.Source.Game, effect, shot.Position, normal );
		Gen3Weapon.Play( shot.Source.Game, p.DetonationSound, shot.Position + normal * 6f, normal );
		if ( shot.Generation < 3 && effect is not null )
			EffectParts( shot.Source, effect, shot.Position, normal, ref shot.Random, shot.Generation, shot.DamageScale,
				p.FireBombGrenade.FirstOrDefault()?.ProjectionOffset ?? 0 );
		return false;
	}

	// Spike fragments, directional damage and firebomb patches are authored in the effect.
	void EffectParts( Source source, string effect, Vector3 position, Vector3 normal, ref HaloRandom random, int generation, float scale,
		float projection = 0 )
	{
		if ( DataOf( source ) is not { } data ) return;
		var rotation = Rotation.LookAt( normal );
		foreach ( var (part, delay) in data.ShotParts( effect ) )
		{
			var path = part.Type.ToString().Replace( '\\', '/' );
			var offset = part.RelativeOffset;
			var origin = position + rotation * new Vector3( offset.X, offset.Y, offset.Z ) * WorldUnits.WorldScale;
			var v = part.VelocityOrientation;
			var forward = rotation * new Angles( -v.Y.RadianToDegree(), v.X.RadianToDegree(), 0 ).Forward;
			var direction = random.InCone( forward, 0, part.VelocityConeAngle.RadianToDegree() );
			var speed = random.Float( part.VelocityBounds.X, part.VelocityBounds.Y );
			// Firebomb children project back toward the surface. Spread the secondary patches
			// around the impact, using the tag's projection distance as the footprint.
			if ( projection > 0 && speed > 0 )
			{
				origin += normal * WorldUnits.ToInches( projection );
				direction = path.EndsWith( "/primary_impact.proj" ) ? -normal : random.InCone( -normal, 0, 45 );
			}
			var pending = new Pending( source, path, origin, direction, speed, (int)random.NextUInt(), scale, generation + 1, delay );
			if ( delay > 0 ) _pending.Add( pending );
			else SpawnPart( pending );
		}
	}

	void SpawnPart( Pending part )
	{
		if ( DataOf( part.Source ) is not { } data ) return;
		if ( part.Path.EndsWith( ".jpt!" ) )
			Area( part.Source, part.Path, part.Origin, part.Direction, part.Scale, part.Seed );
		else if ( part.Speed == 0 && part.Path.EndsWith( "/tertiary_impact_spawn.proj" )
			&& data.Projectile( part.Path )?.DetonationEffectGround is { } patches )
		{
			var random = new HaloRandom( part.Seed );
			var projection = data.Projectile( Grenades[3] )?.FireBombGrenade.FirstOrDefault()?.ProjectionOffset ?? 0;
			EffectParts( part.Source, patches, part.Origin, part.Direction, ref random, part.Generation, part.Scale, projection );
		}
		else if ( data.Projectile( part.Path ) is { } p )
			Launch( part.Source, p, part.Origin, part.Direction * WorldUnits.ToInches( part.Speed ), part.Seed,
				part.Origin, true, scale: part.Scale, generation: part.Generation );
	}
}
