using System;
using Blam;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Halo2;
using Sandbox.Mounting.Blam.Gen3;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// Makes Halo 2 and Halo 3 explosive barrels (fusion coils, plasma batteries, propane tanks, gas containers,
// power modules, power cores, explosive barrels) work both when placed in Halo 2 / Halo 3 maps and when
// spawned as Sandbox props on any map.
public sealed class HaloExplosiveBarrels : GameObjectSystem<HaloExplosiveBarrels> {
	const float ScanIntervalSeconds = 0.1f;
	const float IgnorePruneIntervalSeconds = 2.0f;

	readonly Dictionary<GameObject, HaloExplosiveBarrel> _barrels = new();
	readonly Dictionary<GameObject, Model> _ignored = new();
	readonly List<GameObject> _pruneBuffer = new();
	TimeUntil _nextScan;
	TimeUntil _nextIgnorePrune;

	public HaloExplosiveBarrels( Scene scene ) : base( scene ) {
		Listen( Stage.StartUpdate, 0, Update, "Halo.ExplosiveBarrels" );
	}

	void Update() {
		if ( !Game.IsPlaying || Scene.IsEditor ) return;
		if ( ExplosiveBarrelCatalog.Count == 0 ) return;
		if ( _nextScan > 0 ) return;
		_nextScan = ScanIntervalSeconds;

		Prune();
		Scan();
	}

	void Prune() {
		if ( _barrels.Count > 0 ) {
			_pruneBuffer.Clear();
			foreach ( var (go, barrel) in _barrels ) {
				if ( !go.IsValid() || !barrel.IsValid() ) _pruneBuffer.Add( go );
			}
			for ( var i = 0; i < _pruneBuffer.Count; i++ ) _barrels.Remove( _pruneBuffer[i] );
			_pruneBuffer.Clear();
		}

		if ( _ignored.Count > 0 && _nextIgnorePrune <= 0 ) {
			_nextIgnorePrune = IgnorePruneIntervalSeconds;
			_pruneBuffer.Clear();
			foreach ( var go in _ignored.Keys ) {
				if ( !go.IsValid() ) _pruneBuffer.Add( go );
			}
			for ( var i = 0; i < _pruneBuffer.Count; i++ ) _ignored.Remove( _pruneBuffer[i] );
			_pruneBuffer.Clear();
		}
	}

	void Scan() {
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() ) {
			if ( !renderer.IsValid() || !renderer.Active ) continue;
			TryAttach( renderer.GameObject, renderer.Model );
		}

		foreach ( var prop in Scene.GetAllComponents<Prop>() ) {
			if ( !prop.IsValid() || !prop.Active ) continue;
			TryAttach( prop.GameObject, prop.Model );
		}
	}

	HaloExplosiveBarrel TryAttach( GameObject go, Model model ) {
		if ( !go.IsValid() ) return null;
		if ( _barrels.TryGetValue( go, out var existing ) && existing.IsValid() ) return existing;
		if ( model is null ) return null;
		if ( _ignored.TryGetValue( go, out var ignoredModel ) && ReferenceEquals( ignoredModel, model ) ) return null;
		if ( go.Tags.Has( "debris", false ) || go.Tags.Has( "sky", false ) || go.Tags.Has( "halo3_sky_object", false ) || string.IsNullOrEmpty( model.Name ) ) {
			_ignored[go] = model;
			return null;
		}

		var def = ExplosiveBarrelCatalog.FindByModel( model.Name );
		if ( def is null ) {
			_ignored[go] = model;
			return null;
		}

		_ignored.Remove( go );
		var barrel = go.Components.Get<HaloExplosiveBarrel>() ?? go.AddComponent<HaloExplosiveBarrel>();
		barrel.Initialize( def );
		_barrels[go] = barrel;
		return barrel;
	}

	// Returns the barrel component on go or an ancestor, attaching it immediately if it hasn't been scanned yet.
	public static HaloExplosiveBarrel FindOrAttach( GameObject go ) {
		if ( !go.IsValid() || ExplosiveBarrelCatalog.Count == 0 ) return null;
		if ( go.GetComponentInParent<HaloExplosiveBarrel>() is { IsValid: true } existing ) return existing;

		var system = go.Scene?.GetSystem<HaloExplosiveBarrels>();
		if ( system is null ) return null;

		if ( go.GetComponentInParent<Prop>() is { IsValid: true } prop && system.TryAttach( prop.GameObject, prop.Model ) is { } fromProp )
			return fromProp;
		if ( go.GetComponentInParent<ModelRenderer>() is { IsValid: true } renderer && system.TryAttach( renderer.GameObject, renderer.Model ) is { } fromModel )
			return fromModel;

		return null;
	}

	// Finds a non-networked map-placed barrel matching its initial position and model across host and clients.
	internal HaloExplosiveBarrel FindSceneBarrel( Vector3 initialPosition, string gameIdent, string modelPath ) {
		Scan();
		HaloExplosiveBarrel best = null;
		var bestDistSq = 16f * 16f;
		foreach ( var barrel in _barrels.Values ) {
			if ( !barrel.IsValid() || barrel.Definition is not { } def ) continue;
			if ( !string.Equals( def.GameIdent, gameIdent, StringComparison.OrdinalIgnoreCase )
				|| !string.Equals( def.ModelPath, modelPath, StringComparison.OrdinalIgnoreCase ) )
				continue;

			var distSq = barrel.InitialPosition.DistanceSquared( initialPosition );
			if ( distSq < bestDistSq ) {
				bestDistSq = distSq;
				best = barrel;
			}
		}
		return best;
	}
}

// Runtime damage, fuse/delay effects, rocket venting, explosions, debris and chain reactions for a Halo 2 or Halo 3 explosive barrel.
public sealed class HaloExplosiveBarrel : Component, Component.IDamageable, Component.ICollisionListener {
	// Sandbox DamageInfo.Damage uses 100 health = 150 Halo damage points (SandboxUnit.HealthPerDamagePoint / Halo2Unit).
	const float HaloDamagePerSandboxPoint = 150f / 100f;
	const float SandboxDamagePerHaloPoint = 100f / 150f;

	// High sentinel health on a Sandbox Prop so Prop.OnDamage always invokes OnPropTakeDamage without running Source 2's generic break.
	const float PropSentinelHealth = 1_000_000f;

	// Minimum impact speed (in/s) before slamming a simulated barrel into a wall deals collision damage (~3.9 wu/s), and grace period after spawn.
	const float MinImpactSpeed = 400f;
	const float ImpactDamagePerSpeed = 0.08f;
	const float SpawnImpactGraceSeconds = 0.6f;

	// How long spawned debris fragments stay in the world before disappearing.
	const float DebrisLifetimeSeconds = 10f;

	// What blast LOS traces skip: units, triggers, shots, debris and ragdolls.
	static readonly string[] BlastSightSkip = ["playercontroller", "player", "npc", "trigger", "projectile", "debris", "ragdoll", "viewmodel"];

	// Effect prefabs by full mount path, null when not mounted.
	static readonly Dictionary<string, PrefabFile> EffectPrefabs = new( StringComparer.OrdinalIgnoreCase );

	sealed class ActiveAcceleration {
		public BarrelAcceleration Data;
		public float Elapsed;
		public bool Applied;
	}

	readonly List<BarrelAction> _actions = new();
	readonly List<GameObject> _attachedEffects = new();
	readonly List<ActiveAcceleration> _accelerations = new();

	ExplosiveBarrelState _state;
	Prop _prop;
	bool _propHooked;
	float _tickAccumulator;
	float _spawnTime;
	bool _exploded;

	public ExplosiveBarrelDefinition Definition { get; private set; }
	public Vector3 InitialPosition { get; private set; }
	public Guid LastAttackerId { get; private set; }
	public string LastWeaponName { get; private set; }
	internal bool IsDestroyed => _exploded;

	internal void Initialize( ExplosiveBarrelDefinition definition ) {
		if ( Definition is not null ) return;
		Definition = definition;
		InitialPosition = WorldPosition;
		_spawnTime = Time.Now;
		_state = new ExplosiveBarrelState( definition, () => Game.Random.Float() );
		HookProp();
	}

	void HookProp() {
		if ( _propHooked ) return;
		_prop = Components.Get<Prop>();
		if ( !_prop.IsValid() ) return;

		_propHooked = true;
		_prop.OnPropTakeDamage += OnPropTakeDamage;
		if ( !_prop.IsProxy ) _prop.Health = PropSentinelHealth;
	}

	protected override void OnDestroy() {
		if ( _propHooked && _prop.IsValid() ) {
			_prop.OnPropTakeDamage -= OnPropTakeDamage;
			_propHooked = false;
		}
		ClearAttachedEffects();
	}

	void OnPropTakeDamage( DamageInfo damage ) {
		if ( _prop.IsValid() && !_prop.IsProxy ) _prop.Health = PropSentinelHealth;
		ReceiveSandboxDamage( damage );
	}

	public void OnDamage( in DamageInfo damage ) {
		ReceiveSandboxDamage( damage );
	}

	// Impact damage when a simulated barrel is thrown or blasted hard into geometry.
	public void OnCollisionStart( Collision collision ) {
		if ( !Networking.IsHost || _exploded || Definition is null ) return;
		if ( Time.Now - _spawnTime < SpawnImpactGraceSeconds ) return;
		if ( collision.Other.GameObject is { IsValid: true } other && other.Tags.Has( "debris", false ) ) return;

		var speed = collision.Contact.Speed.Length;
		if ( speed < MinImpactSpeed ) return;

		var points = (speed - MinImpactSpeed) * ImpactDamagePerSpeed;
		if ( points <= 0 ) return;

		ApplyHaloDamage( points, areaOfEffect: false, specialDeath: false, LastAttackerId, "impact", collision.Contact.Point, -collision.Contact.Normal );
	}

	void ReceiveSandboxDamage( in DamageInfo damage ) {
		if ( _exploded || Definition is null || !(damage.Damage > 0) ) return;

		var haloPoints = damage.Damage * HaloDamagePerSandboxPoint;
		var isExplosion = damage.Tags.Contains( "explosion" );
		var attackerId = damage.Attacker.IsValid() ? damage.Attacker.Id : Guid.Empty;
		var weaponName = damage.Weapon.IsValid() ? damage.Weapon.Name : null;
		var dir = damage.Position != damage.Origin ? (damage.Position - damage.Origin).Normal : Vector3.Up;

		if ( Networking.IsHost ) {
			ApplyHaloDamage( haloPoints, areaOfEffect: isExplosion, specialDeath: isExplosion, attackerId, weaponName, damage.Position, dir );
			return;
		}

		// Client-side weapon hit (e.g. client shooting their own spawned Prop or a map barrel): forward to host.
		if ( GameObject.Network.Active ) {
			HaloExplosiveBarrelsNet.ReportNetworkedDamage( GameObject, haloPoints, isExplosion, isExplosion, attackerId, weaponName, damage.Position, dir );
		}
		else {
			HaloExplosiveBarrelsNet.ReportSceneDamage( InitialPosition, Definition.GameIdent, Definition.ModelPath, haloPoints, isExplosion, isExplosion, attackerId, weaponName, damage.Position, dir );
		}
	}

	// Host only. Applies Halo damage points directly (used by Halo CE weapons, Halo 2 weapons, Sandbox damage and chain-reacting barrels).
	public void ApplyHaloDamage( float haloPoints, bool areaOfEffect, bool specialDeath, Guid attackerId, string weaponName, Vector3 position, Vector3 direction, string globalMaterial = null ) {
		if ( !Networking.IsHost || _exploded || _state is null || !(haloPoints > 0) ) return;

		if ( attackerId != Guid.Empty ) {
			LastAttackerId = attackerId;
			LastWeaponName = weaponName;
		}

		_actions.Clear();
		_state.ApplyDamage( haloPoints, areaOfEffect, specialDeath, _actions, globalMaterial );
		ProcessActions();
	}

	protected override void OnFixedUpdate() {
		if ( !Networking.IsHost || _exploded || _state is null ) return;

		UpdateAccelerations( Time.Delta );

		_tickAccumulator += Time.Delta;
		const float step = 1f / ExplosiveBarrelState.TicksPerSecond;
		while ( _tickAccumulator >= step && !_exploded ) {
			_tickAccumulator -= step;
			_actions.Clear();
			_state.Tick( _actions );
			ProcessActions();
		}
	}

	void ProcessActions() {
		for ( var i = 0; i < _actions.Count; i++ ) {
			var action = _actions[i];
			switch ( action.Kind ) {
				case BarrelActionKind.DelayEffect:
					StartAttachedEffect( action.GenericEffect, action.EffectMarker, looping: false );
					QueueEffectAccelerations( action.GenericEffect );
					break;

				case BarrelActionKind.StateEffect:
					StartAttachedEffect( action.GenericEffect, action.EffectMarker, looping: true );
					break;

				case BarrelActionKind.Transition:
					PlayTransition( action );
					break;
			}
		}

		if ( _state.Destroyed && !_exploded ) {
			DestroyBarrel();
		}
	}

	void StartAttachedEffect( string effectPath, string marker, bool looping ) {
		if ( string.IsNullOrEmpty( effectPath ) ) return;

		if ( GameObject.Network.Active ) {
			HaloExplosiveBarrelsNet.BroadcastNetworkedAttachedEffect( GameObject, Definition.GameIdent, Definition.ModelPath, effectPath, marker ?? "", looping );
		}
		else {
			HaloExplosiveBarrelsNet.BroadcastSceneAttachedEffect( InitialPosition, Definition.GameIdent, Definition.ModelPath, effectPath, marker ?? "", looping );
		}
	}

	void QueueEffectAccelerations( string effectPath ) {
		if ( string.IsNullOrEmpty( effectPath ) || !Definition.Effects.TryGetValue( effectPath, out var meta ) || meta.Accelerations.Count == 0 )
			return;

		foreach ( var ac in meta.Accelerations )
			_accelerations.Add( new ActiveAcceleration { Data = ac } );
	}

	// Applies Halo 3 effect accelerations (e.g. propane_tank venting_gas rocket thrusts at fx_vent).
	void UpdateAccelerations( float dt ) {
		if ( _accelerations.Count == 0 ) return;
		var body = Components.Get<Rigidbody>();
		if ( !body.IsValid() || !body.MotionEnabled ) {
			_accelerations.Clear();
			return;
		}

		for ( var i = _accelerations.Count - 1; i >= 0; i-- ) {
			var active = _accelerations[i];
			active.Elapsed += dt;
			if ( active.Elapsed < active.Data.Delay ) continue;

			if ( !active.Applied ) {
				active.Applied = true;
				var frame = MarkerTransform( active.Data.Location );
				var forward = frame.Rotation.Forward;
				var cone = MathF.Max( active.Data.OuterConeAngle, active.Data.InnerConeAngle );
				var dir = RandomInCone( forward, active.Data.InnerConeAngle, cone );
				// Negative acceleration thrusts opposite the nozzle (e.g. propane tank venting gas from fx_vent).
				var speed = MathF.Abs( active.Data.Acceleration );
				var pushDir = active.Data.Acceleration < 0 ? -dir : dir;
				// Scale up slightly to overcome friction and give a lively Halo 3 propane tank flight (~5-8 wu/s per thrust).
				var velocity = pushDir * WorldUnits.ToInches( speed * 24f );
				HaloPush.Host( GameObject, frame.Position, velocity, byMass: true );
			}

			if ( active.Elapsed >= active.Data.Delay + active.Data.Duration )
				_accelerations.RemoveAt( i );
		}
	}

	void PlayTransition( in BarrelAction action ) {
		var effectFrame = MarkerTransform( action.EffectMarker, useCenterFallback: true );
		var damageFrame = string.Equals( action.DamageMarker, action.EffectMarker, StringComparison.OrdinalIgnoreCase )
			? effectFrame
			: MarkerTransform( action.DamageMarker, useCenterFallback: true );

		var velocity = Components.Get<Rigidbody>() is { IsValid: true } rb ? rb.Velocity : Vector3.Zero;

		// Visuals, sounds, lights, screen effects and flying debris on every machine.
		if ( !string.IsNullOrEmpty( action.GenericEffect ) || !string.IsNullOrEmpty( action.SpecificEffect ) ) {
			var sound = !string.IsNullOrEmpty( action.DamageEffect ) && Definition.DamageEffects.TryGetValue( action.DamageEffect, out var jpt )
				? jpt.Sound
				: null;
			HaloExplosiveBarrelsNet.BroadcastExplosion(
				Definition.GameIdent,
				Definition.ModelPath,
				action.GenericEffect ?? "",
				action.SpecificEffect ?? "",
				action.SkipGenericSounds,
				sound ?? "",
				effectFrame.Position,
				effectFrame.Rotation,
				velocity );
		}

		// Area damage, push and camera shake on host.
		if ( !string.IsNullOrEmpty( action.DamageEffect ) && Definition.DamageEffects.TryGetValue( action.DamageEffect, out var damage ) ) {
			ApplyAreaDamage( damage, damageFrame.Position );
			if ( damage.CameraShakingDuration > 0 || damage.TemporaryCameraImpulseDuration > 0 ) {
				HaloExplosiveBarrelsNet.BroadcastShake( Definition.GameIdent, Definition.ModelPath, action.DamageEffect, damageFrame.Position );
			}
		}
	}

	void DestroyBarrel() {
		_exploded = true;
		_accelerations.Clear();

		// Disable colliders right away so chain blasts on the same tick don't block LOS or re-hit it.
		foreach ( var collider in Components.GetAll<Collider>( FindMode.EverythingInSelfAndDescendants ) )
			collider.Enabled = false;

		if ( GameObject.Network.Active ) {
			HaloExplosiveBarrelsNet.BroadcastDestroyNetworked( GameObject );
		}
		else {
			HaloExplosiveBarrelsNet.BroadcastDestroyScene( InitialPosition, Definition.GameIdent, Definition.ModelPath );
		}
	}

	void ApplyAreaDamage( BarrelDamageEffect damage, Vector3 epicenter ) => ApplyAreaDamage( GameObject, damage, epicenter, LastAttackerId, LastWeaponName );

	// A damage effect's area damage around an epicenter, from source (a barrel, or a vehicle's destruction).
	internal static void ApplyAreaDamage( GameObject source, BarrelDamageEffect damage, Vector3 epicenter, Guid attackerId, string weaponName ) {
		var cutoffWu = damage.CutoffRadius;
		if ( !(cutoffWu > 0) ) return;
		var cutoffInches = WorldUnits.ToInches( cutoffWu );
		var attacker = attackerId != Guid.Empty ? source.Scene.Directory.FindByGuid( attackerId ) : null;

		var damaged = new HashSet<GameObject>();

		// 1. Living players and NPCs.
		foreach ( var player in source.Scene.GetAllComponents<PlayerController>().ToArray() ) {
			if ( !player.IsValid() || !player.Active || player.Health <= 0 ) continue;
			var go = player.GameObject;
			if ( !damaged.Add( go ) ) continue;

			var head = player.EyeTransform.Position;
			var center = player.Controller?.Renderer is { IsValid: true } r ? r.Bounds.Center : go.WorldPosition + Vector3.Up * 36f;
			var closest = ClosestOnSegment( go.WorldPosition + Vector3.Up * 8f, head, epicenter );
			var distWu = WorldUnits.ToWorldUnits( closest.Distance( epicenter ) );
			if ( distWu > cutoffWu ) continue;
			if ( !InSight( source, epicenter, center, go ) && !InSight( source, epicenter, head, go ) ) continue;

			var points = RollDamage( damage, distWu );
			if ( points <= 0 ) continue;
			var dir = (center - epicenter).LengthSquared > 1e-4f ? (center - epicenter).Normal : Vector3.Up;
			var info = MakeDamageInfo( source, points * SandboxDamagePerHaloPoint, attacker, closest, dir );
			go.GetComponentInParent<Component.IDamageable>()?.OnDamage( info );
		}

		foreach ( var npc in source.Scene.GetAllComponents<Sandbox.Npcs.BaseNpc>().ToArray() ) {
			if ( !npc.IsValid() || !npc.Active || npc.Health <= 0 ) continue;
			var go = npc.GameObject;
			if ( !damaged.Add( go ) ) continue;

			var head = go.WorldPosition + Vector3.Up * 64f;
			var center = go.GetComponentInChildren<SkinnedModelRenderer>() is { IsValid: true } r ? r.Bounds.Center : go.WorldPosition + Vector3.Up * 36f;
			var closest = ClosestOnSegment( go.WorldPosition + Vector3.Up * 8f, head, epicenter );
			var distWu = WorldUnits.ToWorldUnits( closest.Distance( epicenter ) );
			if ( distWu > cutoffWu ) continue;
			if ( !InSight( source, epicenter, center, go ) && !InSight( source, epicenter, head, go ) ) continue;

			var points = RollDamage( damage, distWu );
			if ( points <= 0 ) continue;
			var dir = (center - epicenter).LengthSquared > 1e-4f ? (center - epicenter).Normal : Vector3.Up;
			var info = MakeDamageInfo( source, points * SandboxDamagePerHaloPoint, attacker, closest, dir );
			go.GetComponentInParent<Component.IDamageable>()?.OnDamage( info );
		}

		// 2. Other explosive barrels, vehicles, props, ragdolls and loose bodies.
		foreach ( var found in source.Scene.FindInPhysics( new Sphere( epicenter, cutoffInches ) ) ) {
			if ( !found.IsValid() || found == source || source.IsDescendant( found ) ) continue;
			if ( found.Tags.Has( "debris", false ) || found.Tags.Has( "trigger", false ) || found.Tags.Has( "projectile", false ) ) continue;

			var targetBarrel = found.GetComponentInParent<HaloExplosiveBarrel>();
			var target = targetBarrel.IsValid() ? targetBarrel.GameObject
				: HaloPush.Pushable( found ) ?? (found.GetComponentInParent<Component.IDamageable>() as Component)?.GameObject;
			if ( !target.IsValid() || target == source || source.IsDescendant( target ) ) continue;
			if ( !damaged.Add( target ) ) continue;
			if ( target.GetComponentInParent<PlayerController>( true ) is not null || target.GetComponentInParent<Sandbox.Npcs.BaseNpc>( true ) is not null ) continue;

			var body = found.GetComponentInParent<Rigidbody>()?.PhysicsBody;
			var closest = body?.FindClosestPoint( epicenter )
				?? (target.GetComponent<ModelRenderer>() is { IsValid: true } mr ? mr.Bounds.ClosestPoint( epicenter ) : target.WorldPosition);
			var distWu = WorldUnits.ToWorldUnits( closest.Distance( epicenter ) );
			if ( distWu > cutoffWu ) continue;
			if ( !InSight( source, epicenter, closest, target ) ) continue;

			var massVec = (body?.MassCenter ?? target.WorldPosition) - epicenter;
			var nearVec = closest - epicenter;
			var through = distWu < 0.05f || nearVec.LengthSquared < 0.01f ? massVec : massVec.Normal + nearVec.Normal;
			var dir = through.LengthSquared > 0.0001f ? through.Normal : Vector3.Up;
			var points = RollDamage( damage, distWu );

			if ( targetBarrel.IsValid() && targetBarrel.GameObject != source ) {
				if ( points > 0 )
					targetBarrel.ApplyHaloDamage( points, areaOfEffect: true, specialDeath: true, attackerId, weaponName ?? source.Name, closest, dir );
			}
			else if ( points > 0 ) {
				var info = MakeDamageInfo( source, points * SandboxDamagePerHaloPoint, attacker, closest, dir );
				target.GetComponentInParent<Component.IDamageable>()?.OnDamage( info );
			}

			// Halo 2/3 blast push on crates, barrels, vehicles, props, items and ragdolls.
			var push = MathF.Max( damage.InstantaneousAcceleration * HaloPush.AccelerationScale( target ), HaloPush.Nudge( points ) );
			if ( push > 0 ) {
				var byMass = !HaloPush.IsItem( target );
				var pushDir = target.Tags.Has( "ragdoll" ) || !byMass
					? HaloPush.Tip( HaloPush.Tip( dir, 0.15f ), 0.30f )
					: HaloPush.Tip( dir, 0.15f );
				HaloPush.Host( target, closest, HaloPush.Velocity( pushDir, push ), byMass );
			}
		}
	}

	static DamageInfo MakeDamageInfo( GameObject source, float healthDamage, GameObject attacker, Vector3 position, Vector3 direction ) {
		var info = new DamageInfo( healthDamage, attacker, source ) {
			Position = position,
			Origin = position - direction * 32f,
		};
		info.Tags.Add( "explosion" );
		return info;
	}

	static float RollDamage( BarrelDamageEffect tag, float distanceWu ) {
		if ( distanceWu > tag.CutoffRadius ) return 0;
		var scale = tag.DontScaleByDistance || tag.CutoffRadius <= tag.FalloffRadius
			? 1f
			: Math.Clamp( 1f - (distanceWu - tag.FalloffRadius) / (tag.CutoffRadius - tag.FalloffRadius), 0f, 1f );
		var upper = tag.DamageUpperBoundMax > tag.DamageUpperBoundMin
			? Game.Random.Float( tag.DamageUpperBoundMin, tag.DamageUpperBoundMax )
			: tag.DamageUpperBoundMin;
		return (1f - scale) * tag.DamageLowerBound + scale * upper;
	}

	static bool InSight( GameObject source, Vector3 from, Vector3 to, GameObject target ) {
		var trace = source.Scene.Trace.Ray( from, to )
			.WithoutTags( BlastSightSkip )
			.IgnoreGameObjectHierarchy( source )
			.IgnoreGameObjectHierarchy( target );
		var tr = trace.Run();
		return !tr.Hit || tr.StartedSolid || tr.Fraction > 0.98f;
	}

	static Vector3 ClosestOnSegment( Vector3 a, Vector3 b, Vector3 p ) {
		var ab = b - a;
		var len = ab.LengthSquared;
		if ( len < 1e-6f ) return a;
		return a + ab * Math.Clamp( Vector3.Dot( p - a, ab ) / len, 0f, 1f );
	}

	internal Transform MarkerTransform( string marker, bool useCenterFallback = false ) {
		var renderer = Components.Get<ModelRenderer>();
		if ( renderer.IsValid() && !string.IsNullOrEmpty( marker ) ) {
			Transform? found = renderer is SkinnedModelRenderer skinned
				? skinned.GetAttachment( marker ) ?? skinned.GetAttachment( marker + "_marker" )
				: (renderer.Model?.Attachments?.GetTransform( marker ) ?? renderer.Model?.Attachments?.GetTransform( marker + "_marker" )) is { } local
					? renderer.WorldTransform.ToWorld( local )
					: null;
			if ( found is { } f ) return f;
		}

		if ( useCenterFallback && renderer.IsValid() )
			return new Transform( renderer.Bounds.Center, Rotation.LookAt( Vector3.Up, Vector3.Forward ) );

		return new Transform( WorldPosition, WorldRotation );
	}

	internal void PlayLocalAttachedEffect( string gameIdent, string modelPath, string effectPath, string marker, bool looping ) {
		if ( !GameObject.IsValid() || string.IsNullOrEmpty( effectPath ) ) return;

		var frame = MarkerTransform( marker );
		var spawned = SpawnEffectPrefab( gameIdent, effectPath, frame.Position, frame.Rotation, looping, muteSounds: false, parent: GameObject );
		if ( spawned is null ) return;

		// Attach any effect-level looping sound (e.g. Halo 3 propane_tank venting_gas hiss, Halo 2 battery damage crackle).
		var def = Definition ?? ExplosiveBarrelCatalog.Find( gameIdent, modelPath );
		if ( def?.Effects.TryGetValue( effectPath, out var meta ) == true && !string.IsNullOrEmpty( meta.LoopingSound ) ) {
			var resources = HaloGames.IsGen3( gameIdent )
				? Gen3Mount.Find( gameIdent )?.Sounds.GetLoopingSound( meta.LoopingSound )
				: gameIdent == "halo2"
					? MccMount.Find<Halo2Mount>( "halo2" )?.Sounds?.GetLoopingSound( meta.LoopingSound )
					: null;
			if ( resources is not null )
				LevelSoundPoints.AddLoopingSound( spawned, resources, null, Random.Shared );
		}

		_attachedEffects.Add( spawned );
	}

	internal void DestroyLocal() {
		_exploded = true;
		ClearAttachedEffects();

		if ( GameObject.Network.Active ) {
			if ( !GameObject.IsProxy ) GameObject.Destroy();
		}
		else {
			GameObject.Destroy();
		}
	}

	void ClearAttachedEffects() {
		for ( var i = 0; i < _attachedEffects.Count; i++ ) {
			if ( _attachedEffects[i].IsValid() ) _attachedEffects[i].Destroy();
		}
		_attachedEffects.Clear();
	}

	internal static GameObject SpawnEffectPrefab( string gameIdent, string effectPath, Vector3 position, Rotation rotation, bool looping, bool muteSounds, GameObject parent, PlayerController owner = null ) {
		if ( string.IsNullOrEmpty( effectPath ) ) return null;

		if ( gameIdent == "halo2" && !looping ) {
			var forward = rotation.Forward.LengthSquared > 0.001f ? rotation.Forward : Vector3.Up;
			if ( Halo2.Combat.HaloEffects.SpawnEffect( effectPath, position, forward, parent: parent ) is { IsValid: true } h2 )
				return h2;
		}

		var full = $"mount://{gameIdent}/{(looping ? $"{effectPath}__loop" : effectPath)}.prefab";
		if ( !EffectPrefabs.TryGetValue( full, out var prefab ) || (prefab is not null && !prefab.IsValid) ) {
			var mount = Sandbox.Mounting.Directory.Get( gameIdent );
			prefab = mount?.GetByPath( full ) is not null ? PrefabFile.Load( full ) : null;
			EffectPrefabs[full] = prefab;
		}
		if ( prefab is null ) return null;

		var go = GameObject.Clone( prefab, new Transform( position, rotation ), null, false );
		if ( !go.IsValid() ) return null;

		go.NetworkMode = NetworkMode.Never;
		go.Tags.Add( LocalObjects.Tag );
		if ( muteSounds && HaloGames.IsGen3( gameIdent ) )
			go.Tags.Add( Gen3ParticleEffects.MuteSoundsTag );
		if ( owner is not null && HaloGames.IsGen3( gameIdent ) )
			Gen3ParticleEffects.SetOwner( go, owner );

		go.Enabled = true;
		if ( parent.IsValid() ) {
			go.SetParent( parent, true );
			go.Transform.ClearInterpolation();
		}
		return go;
	}

	internal static void SpawnLocalDebris( string gameIdent, BarrelEffectMeta meta, Vector3 origin, Rotation orientation, Vector3 inheritedVelocity ) {
		if ( meta?.Debris is not { Count: > 0 } ) return;

		foreach ( var part in meta.Debris ) {
			var model = LoadDebrisModel( gameIdent, part.ModelPath );
			if ( model is null || model.IsError ) continue;

			var go = new GameObject( true, $"debris_{System.IO.Path.GetFileName( part.ModelPath )}" );
			go.NetworkMode = NetworkMode.Never;
			go.Tags.Add( LocalObjects.Tag );
			go.Tags.Add( "debris" );

			var jitter = Vector3.Random * 6f;
			go.WorldPosition = origin + jitter;
			go.WorldRotation = Rotation.Random;

			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = model;

			if ( model.Physics is { Parts.Count: > 0 } ) {
				var collider = go.AddComponent<ModelCollider>();
				collider.Model = model;
				collider.Static = false;
			}
			else {
				var collider = go.AddComponent<BoxCollider>();
				collider.Scale = model.Bounds.Size.ComponentMax( new Vector3( 4, 4, 4 ) );
				collider.Center = model.Bounds.Center;
			}

			var rb = go.AddComponent<Rigidbody>();
			rb.MassOverride = model.Physics is { Parts.Count: > 0 } ? MathF.Max( model.Physics.Parts.Sum( p => p.Mass ), 1f ) : 5f;

			var axis = string.Equals( part.Location, "up", StringComparison.OrdinalIgnoreCase ) ? Vector3.Up : orientation.Up;
			var speedWu = RandomRange( MathF.Abs( part.VelocityMin ), MathF.Abs( part.VelocityMax ) );
			if ( speedWu < 1.5f ) speedWu = Game.Random.Float( 2f, 5f );
			var cone = part.ConeAngle > 0.01f ? part.ConeAngle : MathF.PI * 0.5f;
			var dir = RandomInCone( axis, 0, MathF.Min( cone, MathF.PI * 0.45f ) );
			rb.Velocity = inheritedVelocity * 0.5f + dir * WorldUnits.ToInches( speedWu );

			var angSpeed = RandomRange( MathF.Abs( part.AngularVelocityMin ), MathF.Abs( part.AngularVelocityMax ) );
			if ( angSpeed < 1f ) angSpeed = Game.Random.Float( 4f, 10f );
			rb.AngularVelocity = Vector3.Random.Normal * angSpeed;

			var temp = go.AddComponent<TemporaryEffect>();
			temp.DestroyAfterSeconds = DebrisLifetimeSeconds;
			temp.WaitForChildEffects = false;
		}
	}

	static Model LoadDebrisModel( string gameIdent, string hlmtPath ) {
		if ( gameIdent == "halo2" ) {
			var physicsPath = $"mount://halo2/{hlmtPath}_physics.vmdl";
			if ( Sandbox.Mounting.Directory.Get( "halo2" )?.GetByPath( physicsPath ) is not null ) {
				var m = Model.Load( physicsPath );
				if ( m is not null && !m.IsError ) return m;
			}
		}
		var path = $"mount://{gameIdent}/{hlmtPath}.vmdl";
		return Sandbox.Mounting.Directory.Get( gameIdent )?.GetByPath( path ) is not null ? Model.Load( path ) : null;
	}

	static float RandomRange( float a, float b ) {
		var lo = MathF.Min( a, b );
		var hi = MathF.Max( a, b );
		return hi > lo ? Game.Random.Float( lo, hi ) : lo;
	}

	static Vector3 RandomInCone( Vector3 axis, float minAngleRad, float maxAngleRad ) {
		axis = axis.LengthSquared > 1e-6f ? axis.Normal : Vector3.Up;
		var angle = RandomRange( minAngleRad, maxAngleRad );
		if ( angle <= 1e-4f ) return axis;

		var perp = MathF.Abs( axis.z ) < 0.9f ? Vector3.Cross( axis, Vector3.Up ).Normal : Vector3.Cross( axis, Vector3.Forward ).Normal;
		var around = Game.Random.Float( 0f, 360f );
		var side = Rotation.FromAxis( axis, around ) * perp;
		return Rotation.FromAxis( side, angle.RadianToDegree() ) * axis;
	}

	// Wraps a BarrelDamageEffect as an ICameraShakeTag for Halo's camera shakers.
	internal sealed class ShakeAdapter( BarrelDamageEffect tag ) : ICameraShakeTag {
		public float CameraShakingDuration => tag.CameraShakingDuration;
		public float CameraShakingWobblePeriod => tag.CameraShakingWobblePeriod;
		public string CameraShakingFalloffFunction => tag.CameraShakingFalloffFunction;
		public string CameraShakingWobbleFunction => tag.CameraShakingWobbleFunction;
		public float CameraShakingWobbleWeight => tag.CameraShakingWobbleWeight;
		public float CameraShakingRandomTranslation => tag.CameraShakingRandomTranslation;
		public float CameraShakingRandomRotation => tag.CameraShakingRandomRotation;
		public float TemporaryCameraImpulseDuration => tag.TemporaryCameraImpulseDuration;
		public string TemporaryCameraImpulseFadeFunction => tag.TemporaryCameraImpulseFadeFunction;
		public float TemporaryCameraImpulseRotation => tag.TemporaryCameraImpulseRotation;
		public float TemporaryCameraImpulsePushback => tag.TemporaryCameraImpulsePushback;
		public float[] TemporaryCameraImpulseJitter => [tag.TemporaryCameraImpulseJitterMin, tag.TemporaryCameraImpulseJitterMax];
	}
}

// Network RPCs for Halo 2 & Halo 3 explosive barrels (works for both networked Sandbox Props and non-networked map placements).
public static class HaloExplosiveBarrelsNet {
	[Rpc.Host]
	public static void ReportNetworkedDamage( GameObject target, float haloPoints, bool areaOfEffect, bool specialDeath, Guid attackerId, string weaponName, Vector3 position, Vector3 direction ) {
		if ( !target.IsValid() ) return;
		var barrel = target.GetComponentInParent<HaloExplosiveBarrel>();
		barrel?.ApplyHaloDamage( haloPoints, areaOfEffect, specialDeath, attackerId, weaponName, position, direction );
	}

	[Rpc.Host]
	public static void ReportSceneDamage( Vector3 initialPosition, string gameIdent, string modelPath, float haloPoints, bool areaOfEffect, bool specialDeath, Guid attackerId, string weaponName, Vector3 position, Vector3 direction ) {
		var barrel = Game.ActiveScene?.GetSystem<HaloExplosiveBarrels>()?.FindSceneBarrel( initialPosition, gameIdent, modelPath );
		barrel?.ApplyHaloDamage( haloPoints, areaOfEffect, specialDeath, attackerId, weaponName, position, direction );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastNetworkedAttachedEffect( GameObject target, string gameIdent, string modelPath, string effectPath, string marker, bool looping ) {
		if ( !target.IsValid() ) return;
		target.GetComponentInParent<HaloExplosiveBarrel>()?.PlayLocalAttachedEffect( gameIdent, modelPath, effectPath, marker, looping );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastSceneAttachedEffect( Vector3 initialPosition, string gameIdent, string modelPath, string effectPath, string marker, bool looping ) {
		var barrel = Game.ActiveScene?.GetSystem<HaloExplosiveBarrels>()?.FindSceneBarrel( initialPosition, gameIdent, modelPath );
		barrel?.PlayLocalAttachedEffect( gameIdent, modelPath, effectPath, marker, looping );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	public static void BroadcastExplosion( string gameIdent, string modelPath, string genericEffect, string specificEffect, bool skipGenericSounds, string damageSound, Vector3 position, Rotation rotation, Vector3 velocity ) {
		var def = ExplosiveBarrelCatalog.Find( gameIdent, modelPath );

		if ( !string.IsNullOrEmpty( genericEffect ) ) {
			HaloExplosiveBarrel.SpawnEffectPrefab( gameIdent, genericEffect, position, rotation, looping: false, muteSounds: skipGenericSounds, parent: null );
			if ( def?.Effects.TryGetValue( genericEffect, out var meta ) == true )
				HaloExplosiveBarrel.SpawnLocalDebris( gameIdent, meta, position, rotation, velocity );
		}

		if ( !string.IsNullOrEmpty( specificEffect ) ) {
			HaloExplosiveBarrel.SpawnEffectPrefab( gameIdent, specificEffect, position, rotation, looping: false, muteSounds: false, parent: null );
			if ( def?.Effects.TryGetValue( specificEffect, out var meta ) == true )
				HaloExplosiveBarrel.SpawnLocalDebris( gameIdent, meta, position, rotation, velocity );
		}

		if ( !string.IsNullOrEmpty( damageSound ) ) {
			var soundPath = $"mount://{gameIdent}/{damageSound}.sound";
			if ( Sandbox.Mounting.Directory.Get( gameIdent )?.GetByPath( soundPath ) is not null && GameResource.Load<SoundEvent>( soundPath ) is { } ev )
				Sandbox.Sound.Play( ev, position );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	public static void BroadcastShake( string gameIdent, string modelPath, string damageEffectPath, Vector3 epicenter ) {
		var player = PlayerController.FindLocalPlayer();
		if ( !player.IsValid() ) return;
		var def = ExplosiveBarrelCatalog.Find( gameIdent, modelPath );
		if ( def is null || !def.DamageEffects.TryGetValue( damageEffectPath, out var dmg ) ) return;

		var radiusWu = dmg.ShakeRadius > 0 ? dmg.ShakeRadius : dmg.CutoffRadius * 2f;
		if ( !(radiusWu > 0) ) return;
		var distWu = WorldUnits.ToWorldUnits( player.EyeTransform.Position.Distance( epicenter ) );
		if ( distWu >= radiusWu ) return;

		var scale = Math.Clamp( 1f - distWu / radiusWu, 0f, 1f );
		var adapter = new HaloExplosiveBarrel.ShakeAdapter( dmg );
		var dir = (player.EyeTransform.Position - epicenter).Normal;
		var yaw = player.EyeAngles.yaw;

		Halo2.Combat.CameraShake.Apply( adapter, scale );
		Halo2.Combat.CameraShake.Impulse( adapter, dir, yaw, scale );
		Halo.Combat.CameraShake.Apply( adapter, scale );
		Halo.Combat.CameraShake.Impulse( adapter, dir, yaw, scale );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastDestroyNetworked( GameObject target ) {
		if ( target.IsValid() )
			target.GetComponentInParent<HaloExplosiveBarrel>()?.DestroyLocal();
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastDestroyScene( Vector3 initialPosition, string gameIdent, string modelPath ) {
		var barrel = Game.ActiveScene?.GetSystem<HaloExplosiveBarrels>()?.FindSceneBarrel( initialPosition, gameIdent, modelPath );
		barrel?.DestroyLocal();
	}
}
