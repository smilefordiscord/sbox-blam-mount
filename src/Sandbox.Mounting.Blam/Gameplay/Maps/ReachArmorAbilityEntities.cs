using System;
using System.Linq;
using Blam.Halo3;
using HaloShared;
using Sandbox.Mounting.Blam.Halo3;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// Host-authoritative Halo: Reach Drop Shield dome spawned by drop_shield.eqip.
[Title( "Reach Drop Shield Dome" ), Icon( "shield" )]
public sealed class ReachDropShieldDome : Component, Component.IDamageable
{
	static readonly string[] SightSkip = ["playercontroller", "player", "npc", "trigger", "projectile", "debris", "ragdoll", "viewmodel"];

	[Sync( SyncFlags.FromHost )] public string GameIdent { get; set; } = "haloreach";
	[Sync( SyncFlags.FromHost )] public float ShieldFraction { get; set; } = 1f;
	[Sync( SyncFlags.FromHost )] public float Duration { get; set; }
	[Sync( SyncFlags.FromHost )] public float ActiveAge { get; set; }
	[Sync( SyncFlags.FromHost )] public float RadiusInches { get; set; }

	GameObject _modelGo;
	SkinnedModelRenderer _renderer;
	GameObject _shellGo;
	GameObject _activeFx;
	PointLight _glowLight;
	Halo3SoundPlayer.ActiveLoop _loopSound;
	float _shieldHp;
	float _maxShieldHp;
	float _stunTimer;
	float _healTickTimer;
	bool _finished;

	ReachArmorAbilityCatalog Catalog => Gen3Mount.Find( GameIdent )?.Combat?.ReachAbilities;
	ReachDropShieldDomeData DomeData => Catalog?.DropShieldDome;

	public static ReachDropShieldDome Spawn( Scene scene, string game, Vector3 position, Rotation rotation )
	{
		if ( !Networking.IsHost || scene is null ) return null;
		var domeData = Gen3Mount.Find( game )?.Combat?.ReachAbilities?.DropShieldDome;
		if ( domeData is null ) return null;

		var go = new GameObject( false, "reach_drop_shield_dome" );
		go.WorldPosition = position;
		go.WorldRotation = rotation;
		go.NetworkMode = NetworkMode.Object;
		go.Flags |= GameObjectFlags.NotSaved;
		go.Tags.Add( "removable" );
		go.Tags.Add( "halo_reach_drop_shield" );

		var comp = go.AddComponent<ReachDropShieldDome>();
		comp.GameIdent = game;
		comp.Duration = domeData.Equipment.ProximityMine?.SelfDestructTime ?? 0f;
		comp.RadiusInches = WorldUnits.ToInches( domeData.CollisionRadiusWu );
		comp._maxShieldHp = domeData.ShieldVitality > 0f ? domeData.ShieldVitality : domeData.MaxVitality;
		comp._shieldHp = comp._maxShieldHp;
		comp.ShieldFraction = 1f;

		go.NetworkSpawn( true, null );
		return comp;
	}

	protected override void OnStart()
	{
		BuildVisuals();
		BuildShell();
	}

	protected override void OnDestroy()
	{
		CleanupVisuals();
	}

	void BuildVisuals()
	{
		var dome = DomeData;
		if ( dome is null ) return;

		_modelGo = new GameObject( GameObject, true, "dome_model" );
		_modelGo.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		_renderer = _modelGo.AddComponent<SkinnedModelRenderer>();
		_renderer.UseAnimGraph = false;
		_renderer.CreateAttachments = true;

		var modelPath = !string.IsNullOrEmpty( dome.Equipment.ModelTagPath )
			? $"mount://{GameIdent}/{dome.Equipment.ModelTagPath}.vmdl"
			: null;
		var model = HaloMountAssets.LoadModel( modelPath );
		if ( model is not null )
		{
			_renderer.Model = model;
			for ( var i = 0; i < model.AnimationCount; i++ )
			{
				var name = model.GetAnimationName( i );
				if ( name is not null && name.EndsWith( "idle", StringComparison.OrdinalIgnoreCase ) )
				{
					_renderer.Sequence.Name = name;
					_renderer.Sequence.Looping = true;
					_renderer.PlaybackRate = 1f;
					break;
				}
			}
		}
		else if ( RadiusInches > 0f )
		{
			_renderer.Model = Model.Sphere;
			_modelGo.LocalScale = RadiusInches / 25f;
			_renderer.Tint = new Color( 0.25f, 0.78f, 1.0f, 0.24f );
			_renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}

		if ( !string.IsNullOrEmpty( dome.Equipment.CreationEffectTag ) )
			HaloExplosiveBarrel.SpawnEffectPrefab( GameIdent, dome.Equipment.CreationEffectTag, WorldPosition, WorldRotation, looping: false, muteSounds: false, parent: GameObject );

		foreach ( var att in dome.Equipment.Attachments )
		{
			if ( att.TagClass == "effe" && !_activeFx.IsValid() )
			{
				_activeFx = HaloExplosiveBarrel.SpawnEffectPrefab( GameIdent, att.TagPath, WorldPosition, WorldRotation, looping: true, muteSounds: false, parent: GameObject );
			}
			else if ( att.TagClass == "lsnd" && _loopSound is null && !Application.IsHeadless )
			{
				_loopSound = Halo3SoundPlayer.StartLoop( GameIdent, att.TagPath, WorldPosition, firstPerson: false, source: this );
			}
		}

		if ( !Application.IsHeadless && RadiusInches > 0f )
		{
			var lightGo = Scene.CreateLocalObject( "drop_shield_light" );
			lightGo.SetParent( GameObject, false );
			lightGo.LocalPosition = Vector3.Up * (RadiusInches * 0.5f);
			_glowLight = lightGo.AddComponent<PointLight>();
			_glowLight.Shadows = false;
			_glowLight.Radius = RadiusInches * 1.4f;
			_glowLight.LightColor = new Color( 0.25f, 0.78f, 1.0f ) * 2.5f;
		}
	}

	void BuildShell()
	{
		if ( _shellGo.IsValid() || !(RadiusInches > 0f) ) return;
		_shellGo = new GameObject( GameObject, true, "drop_shield_shell" );
		_shellGo.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		_shellGo.Tags.Add( "nocollide_props" );
		_shellGo.Tags.Add( "camera_entity" );
		_shellGo.Tags.Add( "halo_reach_drop_shield" );

		var shell = _shellGo.AddComponent<ModelCollider>();
		shell.Model = Halo3DeployedEquipment.GetBubbleShellColliderModel( RadiusInches );
		shell.Static = true;
		shell.IsTrigger = false;

		var wall = _shellGo.AddComponent<Halo3ShieldWall>();
		wall.Destructible = true;
		wall.OnShieldDamage = ReceiveShieldDamage;
	}

	void CleanupVisuals()
	{
		if ( _loopSound is not null )
		{
			_loopSound.Stop( WorldPosition, playEnd: true );
			_loopSound = null;
		}
		if ( _activeFx.IsValid() ) _activeFx.Destroy();
		if ( _shellGo.IsValid() ) _shellGo.Destroy();
		if ( _glowLight.IsValid() ) _glowLight.GameObject.Destroy();
		_activeFx = null;
		_shellGo = null;
		_glowLight = null;
	}

	public void OnDamage( in DamageInfo damage )
	{
		if ( Networking.IsHost && damage.Damage > 0f )
			ReceiveShieldDamage( damage.Damage, damage.Attacker );
	}

	void ReceiveShieldDamage( float amount, GameObject attacker )
	{
		if ( !Networking.IsHost || _finished || !(amount > 0f) ) return;
		var dome = DomeData;
		_stunTimer = dome?.StunTime ?? 0f;
		_shieldHp = MathF.Max( 0f, _shieldHp - amount );
		ShieldFraction = _maxShieldHp > 0f ? Math.Clamp( _shieldHp / _maxShieldHp, 0f, 1f ) : 0f;
		if ( _shieldHp <= 0f )
			Collapse( shattered: true );
	}

	protected override void OnUpdate()
	{
		if ( Application.IsHeadless ) return;
		var color = Color.Lerp( new Color( 1.0f, 0.25f, 0.18f ), new Color( 0.25f, 0.78f, 1.0f ), Math.Clamp( ShieldFraction, 0f, 1f ) );
		if ( _glowLight.IsValid() )
			_glowLight.LightColor = color * 2.5f;
		if ( _renderer.IsValid() && _renderer.Model == Model.Sphere )
			_renderer.Tint = color.WithAlpha( 0.24f );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || _finished || !Game.IsPlaying || Scene.IsEditor ) return;

		var dt = Time.Delta;
		ActiveAge += dt;

		var dome = DomeData;
		if ( dome is not null )
		{
			if ( _stunTimer > 0f )
			{
				_stunTimer = MathF.Max( 0f, _stunTimer - dt );
			}
			else if ( _shieldHp < _maxShieldHp && dome.RechargeTime > 0f )
			{
				_shieldHp = MathF.Min( _maxShieldHp, _shieldHp + (_maxShieldHp / dome.RechargeTime) * dt );
				ShieldFraction = _maxShieldHp > 0f ? Math.Clamp( _shieldHp / _maxShieldHp, 0f, 1f ) : 0f;
			}

			TickTreeOfLife( dome, dt );
		}

		if ( Duration > 0f && ActiveAge >= Duration )
			Collapse( shattered: false );
	}

	void TickTreeOfLife( ReachDropShieldDomeData dome, float dt )
	{
		var tol = dome.Equipment.TreeOfLife;
		if ( tol is null || !(tol.Radius > 0f) ) return;

		_healTickTimer -= dt;
		if ( _healTickTimer > 0f ) return;
		const float Interval = 0.25f;
		_healTickTimer = Interval;

		var bodyRechargeTime = Catalog?.SpartanBody?.RechargeTime ?? 0f;
		if ( !(bodyRechargeTime > 0f) ) return;

		var radius = WorldUnits.ToInches( tol.Radius );
		var radiusSq = radius * radius;
		var center = WorldPosition;

		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			if ( !player.IsValid() || !player.Active || player.Health <= 0f ) continue;
			var pCenter = player.WorldPosition + Vector3.Up * 36f;
			if ( pCenter.DistanceSquared( center ) > radiusSq || !HasSight( center, pCenter, player.GameObject ) ) continue;

			if ( tol.UnStunsBody )
			{
				var maxHp = HaloPlayerVitals.GetMaxHealth( player );
				HaloPlayerVitals.TryHeal( player, (maxHp / bodyRechargeTime) * Interval );
			}
		}

		foreach ( var npc in Scene.GetAllComponents<Sandbox.Npcs.BaseNpc>() )
		{
			if ( !npc.IsValid() || !npc.Active || npc.Health <= 0f ) continue;
			var nCenter = npc.WorldPosition + Vector3.Up * 36f;
			if ( nCenter.DistanceSquared( center ) > radiusSq || !HasSight( center, nCenter, npc.GameObject ) ) continue;

			if ( tol.UnStunsBody && npc.Health < npc.MaxHealth )
				npc.Health = MathF.Min( npc.MaxHealth, npc.Health + (npc.MaxHealth / bodyRechargeTime) * Interval );
		}
	}

	bool HasSight( Vector3 from, Vector3 to, GameObject target )
	{
		var tr = Scene.Trace.Ray( from, to )
			.WithoutTags( SightSkip )
			.IgnoreGameObjectHierarchy( GameObject )
			.IgnoreGameObjectHierarchy( target )
			.Run();
		return !tr.Hit || tr.Fraction > 0.96f;
	}

	void Collapse( bool shattered )
	{
		if ( _finished ) return;
		_finished = true;
		BroadcastCollapse( GameIdent, WorldPosition, shattered );
		GameObject.Destroy();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastCollapse( string game, Vector3 position, bool shattered )
	{
		HaloMountAssets.FlashLight( Game.ActiveScene, position + Vector3.Up * 48f,
			shattered ? new Color( 1.0f, 0.35f, 0.2f ) : new Color( 0.25f, 0.78f, 1.0f ), 240f, 0.22f );
	}
}

// Host-authoritative Halo: Reach Hologram decoy biped spawned by hologram.eqip.
[Title( "Reach Hologram Decoy" ), Icon( "accessibility_new" )]
public sealed class ReachHologramDecoy : Component, Component.IDamageable
{
	static readonly string[] EnvSkip = ["player", "playercontroller", "vehicle", "trigger", "projectile", "debris", "ragdoll", "viewmodel"];

	[Sync( SyncFlags.FromHost )] public string GameIdent { get; set; } = "haloreach";
	[Sync( SyncFlags.FromHost )] public Guid OwnerId { get; set; }
	[Sync( SyncFlags.FromHost )] public Vector3 TargetPosition { get; set; }
	[Sync( SyncFlags.FromHost )] public float MoveSpeedInches { get; set; }
	[Sync( SyncFlags.FromHost )] public bool Crouching { get; set; }
	[Sync( SyncFlags.FromHost )] public float Duration { get; set; }
	[Sync( SyncFlags.FromHost )] public float Shimmer { get; set; }
	[Sync( SyncFlags.FromHost )] public string ModelResourcePath { get; set; } = "";
	[Sync( SyncFlags.FromHost )] public string WeaponModelPath { get; set; } = "";
	[Sync( SyncFlags.FromHost )] public Color TintColor { get; set; } = Color.White;
	[Sync( SyncFlags.FromHost )] public bool NoShadow { get; set; } = true;
	[Sync( SyncFlags.FromHost )] public Vector3 SyncVelocity { get; set; }

	GameObject _bodyGo;
	SkinnedModelRenderer _bodyRenderer;
	GameObject _weaponGo;
	GameObject _attachedFx;
	float _age;
	float _hp;
	bool _stopped;
	bool _popped;

	ReachArmorAbilityCatalog Catalog => Gen3Mount.Find( GameIdent )?.Combat?.ReachAbilities;
	ReachHologramData HoloData => Catalog?.Get( ReachArmorAbilityKind.Hologram )?.Hologram;

	public static ReachHologramDecoy Spawn( Scene scene, string game, PlayerController owner, Vector3 targetPosition )
	{
		if ( !Networking.IsHost || scene is null || !owner.IsValid() ) return null;
		var catalog = Gen3Mount.Find( game )?.Combat?.ReachAbilities;
		var holo = catalog?.Get( ReachArmorAbilityKind.Hologram )?.Hologram;
		var biped = catalog?.HologramBiped;
		var sprint = catalog?.Sprint;
		if ( holo is null || biped is null || sprint is null ) return null;

		// Max one active hologram per player; spawning a new one pops the existing decoy.
		foreach ( var existing in scene.GetAllComponents<ReachHologramDecoy>().ToArray() )
		{
			if ( existing.IsValid() && existing.OwnerId == owner.GameObject.Id )
				existing.Pop();
		}

		var go = new GameObject( false, "reach_hologram_decoy" );
		go.WorldPosition = owner.WorldPosition;
		go.WorldRotation = Rotation.FromYaw( owner.EyeAngles.yaw );
		go.NetworkMode = NetworkMode.Object;
		go.Flags |= GameObjectFlags.NotSaved;
		go.Tags.Add( "removable" );
		go.Tags.Add( "nocollide_props" );
		go.Tags.Add( "halo_reach_hologram" );

		var comp = go.AddComponent<ReachHologramDecoy>();
		comp.GameIdent = game;
		comp.OwnerId = owner.GameObject.Id;
		comp.TargetPosition = targetPosition;
		comp.Crouching = owner.IsDucking;
		comp.MoveSpeedInches = WorldUnits.PerSecondToInchesPerSecond( comp.Crouching ? sprint.SneakForward : sprint.RunForward );
		comp.Duration = holo.Duration;
		comp._hp = biped.MaxVitality;
		comp.NoShadow = biped.DoesNotCastShadow;
		comp.ModelResourcePath = owner.Renderer?.Model?.ResourcePath ?? "";
		comp.TintColor = owner.Renderer?.Tint ?? Color.White;

		if ( owner.GameObject.GetComponentInChildren<BaseInventoryComponent>()?.ActiveItem is BaseCombatWeapon activeWeapon
			&& activeWeapon.WorldModel.IsValid()
			&& activeWeapon.WorldModel.GetComponent<ModelRenderer>()?.Model is { } weaponModel )
		{
			comp.WeaponModelPath = weaponModel.ResourcePath ?? "";
		}

		go.NetworkSpawn( true, null );
		BroadcastEffect( game, holo.CreationEffectTag, go.WorldPosition, go.WorldRotation );
		return comp;
	}

	protected override void OnStart()
	{
		BuildVisuals();
		BuildHitCollider();
	}

	protected override void OnDestroy()
	{
		if ( _attachedFx.IsValid() ) _attachedFx.Destroy();
		_attachedFx = null;
	}

	void BuildVisuals()
	{
		_bodyGo = new GameObject( GameObject, true, "hologram_body" );
		_bodyGo.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		_bodyRenderer = _bodyGo.AddComponent<SkinnedModelRenderer>();

		Model model = null;
		if ( !string.IsNullOrEmpty( ModelResourcePath ) )
			model = Model.Load( ModelResourcePath );
		if ( (model is null || model.IsError) && Catalog?.HologramBiped?.ModelTagPath is { Length: > 0 } fallbackPath )
			model = HaloMountAssets.LoadModel( $"mount://{GameIdent}/{fallbackPath}.vmdl" );

		if ( model is not null && !model.IsError )
		{
			_bodyRenderer.Model = model;
		}
		else
		{
			_bodyRenderer.Model = Model.Cube;
			_bodyGo.LocalPosition = Vector3.Up * 36f;
			_bodyGo.LocalScale = new Vector3( 0.5f, 0.5f, 1.4f );
		}

		_bodyRenderer.Tint = TintColor;
		if ( NoShadow )
			_bodyRenderer.RenderType = ModelRenderer.ShadowRenderType.Off;

		if ( !string.IsNullOrEmpty( WeaponModelPath ) && Model.Load( WeaponModelPath ) is { IsError: false } weaponModel )
		{
			_weaponGo = new GameObject( _bodyGo, true, "hologram_weapon" );
			_weaponGo.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			var mr = _weaponGo.AddComponent<ModelRenderer>();
			mr.Model = weaponModel;
			if ( NoShadow )
				mr.RenderType = ModelRenderer.ShadowRenderType.Off;
		}

		if ( HoloData?.AttachedEffectTag is { Length: > 0 } attachedFx )
			_attachedFx = HaloExplosiveBarrel.SpawnEffectPrefab( GameIdent, attachedFx, WorldPosition + Vector3.Up * 36f, WorldRotation, looping: true, muteSounds: false, parent: GameObject );
	}

	void BuildHitCollider()
	{
		var box = GetOrAddComponent<BoxCollider>();
		var r = Catalog?.SpartanCapsuleRadius is > 0f and var cr ? WorldUnits.ToInches( cr ) : 18f;
		var hWu = Crouching ? Catalog?.SpartanHeightCrouching : Catalog?.SpartanHeightStanding;
		var h = hWu is > 0f and var hv ? WorldUnits.ToInches( hv ) : (Crouching ? 48f : 72f);
		box.Center = new Vector3( 0f, 0f, h * 0.5f );
		box.Scale = new Vector3( r * 2f, r * 2f, h );
		box.IsTrigger = false;
	}

	public void OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || _popped || !(damage.Damage > 0f) ) return;
		var holo = HoloData;
		_hp -= damage.Damage;
		if ( holo is not null )
			Shimmer = Math.Clamp( Shimmer + holo.ShimmerBulletPing, 0f, 1f );
		var hitPos = damage.Position != Vector3.Zero ? damage.Position : WorldPosition + Vector3.Up * 36f;
		HaloMountAssets.FlashLight( Scene, hitPos, new Color( 0.35f, 0.85f, 1.0f ), 80f, 0.10f );
		if ( _hp <= 0f )
			Pop();
	}

	protected override void OnUpdate()
	{
		if ( Application.IsHeadless || !_bodyRenderer.IsValid() ) return;

		// Animate cloned body using s&box citizen/player animator parameters when present.
		var speed = SyncVelocity.WithZ( 0f ).Length;
		var forward = WorldRotation.Forward.Dot( SyncVelocity );
		var right = WorldRotation.Right.Dot( SyncVelocity );
		_bodyRenderer.Animation.Parameters.Set( "move_x", forward );
		_bodyRenderer.Animation.Parameters.Set( "move_y", right );
		_bodyRenderer.Animation.Parameters.Set( "move_groundspeed", speed );
		_bodyRenderer.Animation.Parameters.Set( "duck", Crouching ? 1f : 0f );

		if ( _weaponGo.IsValid() && _bodyRenderer.TryGetBoneTransform( "hold_R", out var hold ) )
			_weaponGo.WorldTransform = hold;

		// Apply bullet-hit shimmer flicker from hologram.eqip shimmer_to_camo_function.
		if ( Shimmer > 0.01f )
		{
			var holo = HoloData;
			var wave = holo is not null && !holo.ShimmerToCamo.IsEmpty
				? holo.ShimmerToCamo.Evaluate( Time.Now % 1f, 0.5f )
				: Shimmer;
			var alpha = Math.Clamp( 1f - Shimmer * Math.Clamp( wave, 0.18f, 0.9f ), 0.15f, 1f );
			_bodyRenderer.Tint = Color.Lerp( TintColor, new Color( 0.45f, 0.85f, 1.0f ), Shimmer * 0.6f ).WithAlpha( alpha );
		}
		else
		{
			_bodyRenderer.Tint = TintColor;
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || _popped || !Game.IsPlaying || Scene.IsEditor ) return;

		var dt = Time.Delta;
		_age += dt;
		if ( Duration > 0f && _age >= Duration )
		{
			Pop();
			return;
		}

		var holo = HoloData;
		if ( Shimmer > 0f && holo is { ShimmerDecreaseRate: > 0f } )
			Shimmer = MathF.Max( 0f, Shimmer - holo.ShimmerDecreaseRate * dt );

		if ( _stopped || !(MoveSpeedInches > 0f) )
		{
			SyncVelocity = Vector3.Zero;
			return;
		}

		var toTarget = (TargetPosition - WorldPosition).WithZ( 0f );
		var capsuleRadius = WorldUnits.ToInches( Catalog?.SpartanCapsuleRadius is > 0f and var cr ? cr : 0.175f );
		if ( toTarget.Length <= capsuleRadius )
		{
			_stopped = true;
			SyncVelocity = Vector3.Zero;
			return;
		}

		var dir = toTarget.Normal;
		WorldRotation = Rotation.LookAt( dir, Vector3.Up );
		var stepDist = MathF.Min( MoveSpeedInches * dt, toTarget.Length );

		// Environment-only sweep (collision group 2): collides with world geometry, passes through players and vehicles.
		var chest = WorldPosition + Vector3.Up * 36f;
		var wallHit = Scene.Trace.Ray( chest, chest + dir * (stepDist + capsuleRadius) )
			.Radius( capsuleRadius * 0.75f )
			.WithoutTags( EnvSkip )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();
		if ( wallHit.Hit && !wallHit.StartedSolid && wallHit.Normal.z < 0.6f )
		{
			_stopped = true;
			SyncVelocity = Vector3.Zero;
			return;
		}

		var nextPos = WorldPosition + dir * stepDist;
		var floorProbe = Scene.Trace.Ray( nextPos + Vector3.Up * 24f, nextPos + Vector3.Down * 48f )
			.WithoutTags( EnvSkip )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();
		if ( !floorProbe.Hit )
		{
			_stopped = true;
			SyncVelocity = Vector3.Zero;
			return;
		}

		nextPos = floorProbe.HitPosition;
		SyncVelocity = (nextPos - WorldPosition) / MathF.Max( dt, 1e-4f );
		WorldPosition = nextPos;
	}

	public void Pop()
	{
		if ( !Networking.IsHost || _popped ) return;
		_popped = true;
		BroadcastEffect( GameIdent, HoloData?.DestructionEffectTag, WorldPosition + Vector3.Up * 36f, WorldRotation );
		GameObject.Destroy();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastEffect( string game, string effectTag, Vector3 position, Rotation rotation )
	{
		if ( !string.IsNullOrEmpty( effectTag ) )
			HaloExplosiveBarrel.SpawnEffectPrefab( game, effectTag, position, rotation, looping: false, muteSounds: false, parent: null );
		HaloMountAssets.FlashLight( Game.ActiveScene, position, new Color( 0.4f, 0.85f, 1.0f ), 120f, 0.16f );
	}
}
