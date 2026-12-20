using Blam.Vehicles;
using Halo2.Combat;
using Halo2.Data;
using HaloShared;
using Point = System.Numerics.Vector3;

namespace HaloWeapons;

// The hull's contacts as Halo's impacts and collision damage (docs/halo3/vehicles/collision-damage.md): Halo's material effects replace the engine's collision sounds.
public sealed partial class HavokVehicle
{
	sealed class Contact
	{
		public VehicleImpactTracker Tracker;
		public GameObject Other;
		public PhysicsBody Body;
		public bool Dynamic, Ended;
		public float Impulse, Slip, Approach;
		public Vector3 Point, Normal;
		public string Material;
	}

	readonly Dictionary<GameObject, Contact> _contacts = new();

	// The velocity the hull carried into the engine step, before the solver resolved its contacts.
	Vector3 _stepVelocity;

	// The loudest held contact's rolling or scraping loop, as every machine plays it.
	[Sync( SyncFlags.FromHost )] int ImpactLoopKind { get; set; }
	[Sync( SyncFlags.FromHost )] string ImpactLoopMaterial { get; set; }
	[Sync( SyncFlags.FromHost | SyncFlags.Interpolate )] float ImpactLoopScale { get; set; }
	[Sync( SyncFlags.FromHost )] Vector3 ImpactLoopPoint { get; set; }

	LoopingSoundPlayer _impactLoop;
	(int Kind, string Material) _impactLoopKey;

	void Component.ICollisionListener.OnCollisionUpdate( Collision collision ) => RecordContact( collision );

	void Component.ICollisionListener.OnCollisionStop( CollisionStop collision )
	{
		// The engine drops and remakes a resting contact many times a second: the tracker lets its loop run out its hold instead.
		if ( collision.Other.GameObject is { } other && _contacts.TryGetValue( other, out var contact ) ) contact.Ended = true;
	}

	// Host: the strongest approach and slip each object makes against the hull this tick.
	void RecordContact( in Collision collision )
	{
		if ( !Networking.IsHost || _sim is null || Definition is not { } def ) return;
		var other = collision.Other.GameObject;
		if ( !other.IsValid() || collision.Other.IsTrigger || other == GameObject || other.IsDescendant( GameObject ) || GameObject.IsDescendant( other ) ) return;
		if ( IsRider( other ) || IsCoupledVehicle( other ) ) return;

		if ( !_contacts.TryGetValue( other, out var contact ) )
		{
			var body = collision.Other.Body;
			// Units are keyframed in Halo: they take the hull's whole approach and pair as fixed.
			var dynamic = body.IsValid() && body.BodyType == PhysicsBodyType.Dynamic && body.MotionEnabled && Halo2Unit.For( other ) is null;
			var kind = dynamic ? VehicleImpactKind.Dynamic : !IsGen3 ? VehicleImpactKind.Default : VehicleImpactKind.Vehicle;
			contact = new Contact { Tracker = new VehicleImpactTracker( VehicleImpactTracker.RangeOf( !IsGen3, kind ) ), Other = other, Body = body, Dynamic = dynamic };
			_contacts[other] = contact;
		}
		contact.Ended = false;

		var point = collision.Contact.Point;
		var normal = collision.Contact.Normal;
		var relative = _body.GetVelocityAtPoint( point ) - (contact.Body.IsValid() ? contact.Body.GetVelocityAtPoint( point ) : Vector3.Zero);
		var along = Vector3.Dot( relative, normal );
		var slip = WorldUnits.ToWorldUnits( (relative - normal * along).Length );
		// The hull's change of speed against the other object: all of the approach against the world, the other's share of the masses against a body.
		var impulse = WorldUnits.ToWorldUnits( MathF.Abs( collision.Contact.NormalSpeed ) );
		if ( contact.Dynamic && contact.Body.IsValid() ) impulse *= contact.Body.Mass / MathF.Max( contact.Body.Mass + _body.PhysicsBody.Mass, 0.001f );
		if ( impulse > contact.Impulse )
		{
			contact.Impulse = impulse;
			contact.Point = point;
			contact.Normal = normal;
		}
		contact.Slip = MathF.Max( contact.Slip, slip );
		// Havok's impact sees the speed before the hit: a contact made this step would otherwise only know the speed the solver left.
		var before = _stepVelocity - (contact.Dynamic && contact.Body.IsValid() ? contact.Body.Velocity : Vector3.Zero);
		contact.Approach = MathF.Max( contact.Approach, WorldUnits.ToWorldUnits( before.Length ) );
		contact.Material ??= HaloMaterial( collision.Other.Surface );
	}

	bool IsRider( GameObject other ) => AllSeats().Any( s => s.GetOccupant() is { IsValid: true } rider && (rider.GameObject == other || other.IsDescendant( rider.GameObject )) );

	bool IsCoupledVehicle( GameObject other ) =>
		(ParentVehicle.IsValid() && (other == ParentVehicle.GameObject || other.IsDescendant( ParentVehicle.GameObject )))
		|| _childTrailers.Any( t => t.Vehicle.IsValid() && (other == t.Vehicle.GameObject || other.IsDescendant( t.Vehicle.GameObject )) );

	// Host, once per Halo tick: each contact's impact sound state, and the collision damage of the strongest impacts.
	void TickImpacts()
	{
		if ( Definition is not { } def ) return;
		var bodySpeed = SimVelocity / WorldUnits.WorldScale;
		var angular = _body.AngularVelocity.Length;
		Contact loudest = null;
		var loudestScale = 0f;
		Contact environment = null, dynamic = null;
		foreach ( var contact in _contacts.Values.ToArray() )
		{
			if ( !contact.Other.IsValid() )
			{
				_contacts.Remove( contact.Other );
				continue;
			}
			var otherVelocity = contact.Body.IsValid() && contact.Dynamic ? contact.Body.Velocity / WorldUnits.WorldScale : Vector3.Zero;
			var speed = MathF.Max( (bodySpeed - otherVelocity).Length, contact.Approach );
			var result = contact.Ended ? contact.Tracker.Tick( 0, 0, 0, 0 ) : contact.Tracker.Tick( contact.Impulse, speed, angular, contact.Slip );
			if ( contact.Ended && result.Loop == VehicleImpactLoop.None ) _contacts.Remove( contact.Other );
			if ( result.Scale > 0 ) PlayImpact( SweetenerKind( def ), contact.Material ?? "", contact.Point, contact.Normal, result.Scale );
			if ( result.Loop != VehicleImpactLoop.None && result.LoopScale >= loudestScale )
			{
				loudest = contact;
				loudestScale = result.LoopScale;
			}

			if ( contact.Impulse > 0 )
			{
				if ( Halo2Unit.For( contact.Other ) is { IsAlive: true } unit ) StrikeUnit( def, unit, contact );
				else if ( contact.Dynamic ) { if ( dynamic is null || contact.Impulse > dynamic.Impulse ) dynamic = contact; }
				else if ( environment is null || contact.Impulse > environment.Impulse ) environment = contact;
			}
			contact.Impulse = 0;
			contact.Slip = 0;
			contact.Approach = 0;
		}

		if ( def.ReachCollisionDamage is not null )
		{
			if ( dynamic is not null ) StruckByObjectReach( def, dynamic, environment, bodySpeed.Length );
			else if ( environment is not null ) StruckWorldReach( def, environment, bodySpeed.Length );
		}
		else if ( dynamic is not null ) StruckByObject( def, dynamic );
		else if ( environment is not null ) StruckWorld( def, environment, bodySpeed.Length );

		var kind = loudest?.Tracker.Loop ?? VehicleImpactLoop.None;
		ImpactLoopKind = (int)kind;
		ImpactLoopScale = loudestScale;
		if ( loudest is not null )
		{
			ImpactLoopMaterial = loudest.Material ?? "";
			ImpactLoopPoint = loudest.Point;
		}
	}

	// The impact kind is 10 plus the sweetener size, smaller of the two objects' in Halo; the world counts as large.
	static int SweetenerKind( HavokVehicleDefinition def ) => 10 + Math.Clamp( def.SweetenerSize, 0, 2 );

	CollisionDamageDefinition HitterDamage( HavokVehicleDefinition def ) =>
		BoostFraction != 0 && def.BoostCollisionDamage is { } boost ? boost : def.CollisionDamage;

	ReachCollisionDamageDefinition ReachHitterDamage( HavokVehicleDefinition def ) =>
		BoostFraction != 0 && def.ReachBoostCollisionDamage is { } boost ? boost : def.ReachCollisionDamage;

	// A unit the hull runs into takes the impact Halo gives a keyframed body: the hull's whole approach, its own velocity counted as still.
	void StrikeUnit( HavokVehicleDefinition def, Halo2Unit unit, Contact contact )
	{
		// Halo 2 gates unit damage on its vehicle flag; Halo 3's flag of that name is set only on turrets, its hulls ram through their cddf.
		if ( (!IsGen3 && !def.CausesCollisionDamage) || Dead ) return;
		if ( ReachArmorAbilityController.HandleVehicleImpact( unit.GameObject, this, contact.Impulse ) )
			return;
		float amount;
		if ( def.ReachCollisionDamage is not null && def.ReachPlayerCollisionDamage is not null )
		{
			var impact = VehicleCollisionDamage.ReachImpact( contact.Impulse, 0f, WorldUnits.ToWorldUnits( SimVelocity.Length ), def.ReachPlayerCollisionDamage, ReachHitterDamage( def ), allies: false );
			amount = VehicleCollisionDamage.ReachImpactAmount( impact, def.ReachPlayerCollisionDamage );
		}
		else
		{
			var impact = VehicleCollisionDamage.Impact( contact.Impulse, Point.Zero, (Point)(SimVelocity / WorldUnits.WorldScale), HitterDamage( def ), allies: false );
			amount = VehicleCollisionDamage.ImpactAmount( impact, def.PlayerCollisionDamage );
		}
		DamageUnit( unit, amount, contact.Point, Driver?.GameObject ?? GameObject );
	}

	// Reach: a dynamic hitter deals curve-evaluated impact damage to the vehicle and riders, plus absolute damage from max(dynamic * hitter absolute scale, environment).
	void StruckByObjectReach( HavokVehicleDefinition def, Contact dynamic, Contact environment, float speed )
	{
		var otherVehicle = dynamic.Other.GetComponentInParent<HavokVehicle>();
		var hitter = otherVehicle?.Definition is { ReachCollisionDamage: not null } otherDef ? otherVehicle.ReachHitterDamage( otherDef ) : def.ReachDefaultCollisionDamage;
		var ownSpeed = WorldUnits.ToWorldUnits( SimVelocity.Length );
		var hitterSpeed = dynamic.Body.IsValid() ? WorldUnits.ToWorldUnits( dynamic.Body.Velocity.Length ) : 0f;
		var attacker = otherVehicle?.Driver?.GameObject ?? dynamic.Other;
		var ownCddf = ReachHitterDamage( def );
		var impact = VehicleCollisionDamage.ReachImpact( dynamic.Impulse, ownSpeed, hitterSpeed, ownCddf, hitter, allies: false );
		var amount = VehicleCollisionDamage.ReachImpactAmount( impact, ownCddf );
		if ( amount > 0 && DamageState is { } state )
			ApplyHaloDamage( VehicleCollisionDamage.ImpactPoints( amount, state.BodyHealth * state.Definition.MaximumVitality, def.CollisionDamageUpperBound ), false, attacker );

		if ( def.ReachPlayerCollisionDamage is { } playerCddf )
		{
			var riderImpact = VehicleCollisionDamage.ReachImpact( dynamic.Impulse, ownSpeed, hitterSpeed, playerCddf, hitter, allies: false );
			var riderAmount = VehicleCollisionDamage.ReachImpactAmount( riderImpact, playerCddf );
			foreach ( var seat in AllSeats() )
				if ( seat.GetOccupant() is { IsValid: true } rider && !seat.Tag.IsBoarding && Halo2Unit.For( rider.GameObject ) is { IsAlive: true } unit )
					DamageUnit( unit, riderAmount, dynamic.Point, attacker );
		}

		if ( DamageState is { Dead: false } absState )
		{
			var absAmount = VehicleCollisionDamage.ReachAbsoluteAmount( speed, environment?.Impulse ?? 0f, dynamic.Impulse, ownCddf, hitter, allies: false );
			var maximum = absState.Definition.MaximumVitality;
			var points = VehicleCollisionDamage.ReachAbsolutePoints( absAmount, absState.BodyHealth * maximum, maximum, def.CollisionDamageUpperBound );
			if ( points > 0 ) ApplyHaloDamage( points, false, attacker );
		}
	}

	// Reach absolute damage against the world: uses the vehicle's own cddf absolute curve, minimum velocity, 5% non-lethal floor and lethal 0.2 bonus.
	void StruckWorldReach( HavokVehicleDefinition def, Contact contact, float speed )
	{
		if ( DamageState is not { Dead: false } state ) return;
		var ownCddf = ReachHitterDamage( def );
		var amount = VehicleCollisionDamage.ReachAbsoluteAmount( speed, contact.Impulse, 0f, ownCddf );
		var maximum = state.Definition.MaximumVitality;
		var points = VehicleCollisionDamage.ReachAbsolutePoints( amount, state.BodyHealth * maximum, maximum, def.CollisionDamageUpperBound );
		if ( points > 0 ) ApplyHaloDamage( points, false, null );
	}

	// A dynamic body striking the hull deals Halo's impact to the vehicle and each rider, by the other object's definition.
	void StruckByObject( HavokVehicleDefinition def, Contact contact )
	{
		var otherVehicle = contact.Other.GetComponentInParent<HavokVehicle>();
		var hitter = otherVehicle?.Definition is { } otherDef ? otherVehicle.HitterDamage( otherDef ) : def.DefaultCollisionDamage;
		var own = (Point)(SimVelocity / WorldUnits.WorldScale);
		var theirs = (Point)(contact.Body.IsValid() ? contact.Body.Velocity / WorldUnits.WorldScale : Vector3.Zero);
		var impact = VehicleCollisionDamage.Impact( contact.Impulse, own, theirs, hitter, allies: false );
		var attacker = otherVehicle?.Driver?.GameObject ?? contact.Other;
		var amount = VehicleCollisionDamage.ImpactAmount( impact, def.CollisionDamage );
		if ( amount > 0 && DamageState is { } state )
			ApplyHaloDamage( VehicleCollisionDamage.ImpactPoints( amount, state.BodyHealth * state.Definition.MaximumVitality, def.CollisionDamageUpperBound ), false, attacker );
		var riderAmount = VehicleCollisionDamage.ImpactAmount( impact, def.PlayerCollisionDamage );
		foreach ( var seat in AllSeats() )
			if ( seat.GetOccupant() is { IsValid: true } rider && !seat.Tag.IsBoarding && Halo2Unit.For( rider.GameObject ) is { IsAlive: true } unit )
				DamageUnit( unit, riderAmount, contact.Point, attacker );
	}

	// Halo 3's absolute damage: a fast vehicle's own change of speed against the world; its riders, bipeds in multiplayer, take none. Halo 2's isn't traced.
	void StruckWorld( HavokVehicleDefinition def, Contact contact, float speed )
	{
		if ( !IsGen3 || DamageState is not { } state || state.Dead ) return;
		var amount = VehicleCollisionDamage.AbsoluteAmount( speed, contact.Impulse, HitterDamage( def ) );
		var maximum = state.Definition.MaximumVitality;
		var points = VehicleCollisionDamage.AbsolutePoints( amount, state.BodyHealth * maximum, maximum );
		if ( points > 0 ) ApplyHaloDamage( points, false, null );
	}

	// The amount as a fraction of the unit's health now, a fifth of its maximum more when lethal; the collision damage effect's upper bound is taken as a Spartan's full health.
	void DamageUnit( Halo2Unit unit, float amount, Vector3 point, GameObject attacker )
	{
		if ( !(amount > 0) ) return;
		var points = VehicleCollisionDamage.ImpactPoints( amount, unit.Health, unit.MaximumHealth );
		if ( !(points > 0) ) return;
		var info = new DamageInfo( points, attacker, GameObject ) { Position = point, Origin = Center };
		info.Tags.Add( "collision" );
		unit.GameObject.GetComponentInParent<Component.IDamageable>()?.OnDamage( info );
	}

	// A Halo surface's global material name, from the mount's surface resource (halo2_ or halo3_ and the name).
	string HaloMaterial( Surface surface )
	{
		var name = surface?.ResourceName;
		var prefix = $"{GameIdent}_";
		if ( string.IsNullOrEmpty( name ) || !name.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ) return null;
		name = name[prefix.Length..];
		return name.EndsWith( "_climbable" ) ? name[..^"_climbable".Length] : name;
	}

	[Rpc.Broadcast( NetFlags.Unreliable | NetFlags.HostOnly )]
	void PlayImpact( int kind, string material, Vector3 point, Vector3 normal, float scale )
	{
		if ( Application.IsHeadless || Definition is not { } def || string.IsNullOrEmpty( def.MaterialEffectsPath ) ) return;
		var (sound, effect) = MaterialEffect( def.MaterialEffectsPath, kind, material );
		var velocity = SimVelocity;
		foreach ( var tag in (string[])[effect?.Tag, effect?.SecondaryTag] )
			if ( !string.IsNullOrEmpty( tag ) ) PlayVehicleEffect( tag, point, normal, velocity );
		PlayVehicleSound( sound?.Tag, point, scale );
		PlayVehicleSound( sound?.SecondaryTag, point, scale );
	}

	// Sound and effect for a kind and material, each from the nearest material up the hierarchy that has one.
	(MaterialEffectPart Sound, MaterialEffectPart Effect) MaterialEffect( string foot, int kind, string material )
	{
		if ( !IsGen3 )
		{
			var game = Halo2.Data.HaloDataStore.Game;
			var index = Math.Max( 0, Halo2.Combat.HaloSurfaces.MaterialIndex( material ) );
			var (effect, sound) = game?.MaterialEffect( foot, kind, index ) ?? default;
			return (sound, effect);
		}
		return Sandbox.Mounting.Blam.Gen3.Gen3Mount.Find( GameIdent )?.Combat?.Impact( foot, string.IsNullOrEmpty( material ) ? null : material, kind ) ?? default;
	}

	void PlayVehicleEffect( string tag, Vector3 point, Vector3 normal, Vector3 velocity )
	{
		if ( !IsGen3 ) Halo2.Combat.HaloEffects.Play( tag, point, normal, velocity );
		else Gen3Weapon.Play( GameIdent, tag, point, normal, velocity );
	}

	// Every machine, each frame: the scrape (grinding) or roll loop: its sound from kind 14, as Halo resolves grinding's sounds as rolling's.
	void UpdateImpactLoop()
	{
		if ( Application.IsHeadless || Definition is not { } def ) return;
		var kind = (VehicleImpactLoop)ImpactLoopKind;
		var key = (ImpactLoopKind, ImpactLoopMaterial ?? "");
		if ( kind == VehicleImpactLoop.None || key != _impactLoopKey )
		{
			_impactLoop?.Release( fade: true, playEnd: true );
			_impactLoop = null;
			_impactLoopKey = key;
			if ( kind != VehicleImpactLoop.None && MaterialEffect( def.MaterialEffectsPath, 14, ImpactLoopMaterial ).Sound?.Tag is { } tag && tag.EndsWith( ".lsnd", StringComparison.OrdinalIgnoreCase ) )
				_impactLoop = !IsGen3 ? Halo2.Combat.HaloSounds.CreateLoop( tag, this ) : Gen3SoundPlayer.CreateLoop( GameIdent, tag, this );
		}
		if ( _impactLoop is null ) return;
		_impactLoop.Active = true;
		_impactLoop.Scale = ImpactLoopScale;
		_impactLoop.Position = ImpactLoopPoint;
		_impactLoop.Velocity = SimVelocity;
	}

	void CleanupImpacts()
	{
		_impactLoop?.Release( fade: false, playEnd: false );
		_impactLoop = null;
		_impactLoopKey = default;
		_contacts.Clear();
	}
}
