using Blam;
using Blam.Vehicles;
using HaloShared;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// The vehicle's health and death from its model's damage info: sections, instant responses, region states and the wreck (docs/halo3/vehicles/collision-damage.md section 3).
public sealed partial class HavokVehicle
{
	// Halo lets a dead unit with no player be collected this long after it dies.
	const float WreckSeconds = 10f;

	[Sync( SyncFlags.FromHost )] public bool Dead { get; private set; }

	DestructiblePropState _damage;
	bool _damageRead;
	readonly List<DestructibleAction> _damageActions = new();
	float _damageTime;
	TimeSince _sinceDeath;
	Guid _lastAttacker;
	readonly Dictionary<string, GameObject> _regionLoops = new( StringComparer.OrdinalIgnoreCase );

	// Host: the damage state, made on first use from the model's damage info.
	DestructiblePropState DamageState
	{
		get
		{
			if ( _damageRead ) return _damage;
			_damageRead = true;
			if ( Definition?.DamageInfo is { MaximumVitality: > 0 } info ) _damage = new DestructiblePropState( info, () => Game.Random.Float( 0, 1 ) );
			return _damage;
		}
	}

	// Body vitality left, 0..1.
	public float Vitality => _damage?.BodyHealth ?? 1;

	// Host: damage from a weapon or blast, in Halo damage points.
	void TakeDamage( in DamageInfo damage )
	{
		ApplyHaloDamage( damage.Damage, damage.Tags.Has( "explosion" ), damage.Attacker );
	}

	// Host: Halo damage points against the damage info; responses play, regions change and the vehicle may die.
	internal void ApplyHaloDamage( float points, bool areaOfEffect, GameObject attacker )
	{
		if ( !Networking.IsHost || !(points > 0) || DamageState is not { Destroyed: false } state ) return;
		if ( attacker.IsValid() ) _lastAttacker = attacker.Id;
		state.ApplyDamage( points, areaOfEffect, specialDeath: false, _damageActions );
		RunDamageActions( state );
	}

	// Host, each frame: delayed responses count down in Halo ticks; the wreck goes once Halo would collect it.
	void TickDamage()
	{
		if ( !Networking.IsHost || _damage is null ) return;
		_damageTime += Time.Delta;
		var tick = 1f / WorldUnits.TicksPerSecond;
		while ( _damageTime >= tick && !_damage.Destroyed )
		{
			_damageTime -= tick;
			_damage.Tick( _damageActions );
		}
		RunDamageActions( _damage );
		if ( Dead && _sinceDeath > WreckSeconds && !_damage.Destroyed ) GameObject.Destroy();
	}

	void RunDamageActions( DestructiblePropState state )
	{
		foreach ( var action in _damageActions )
		{
			switch ( action.Kind )
			{
				case DestructibleActionKind.Transition:
				{
					var frame = DamageMarker( action.EffectMarker );
					PlayDamageEffects( action.GenericEffect ?? "", action.SpecificEffect ?? "", action.SkipGenericSounds, frame.Position, frame.Rotation );
					if ( !string.IsNullOrEmpty( action.DamageEffect ) && state.Definition.DamageEffects.TryGetValue( action.DamageEffect, out var jpt ) && jpt.CutoffRadius > 0 )
						HaloExplosiveBarrel.ApplyAreaDamage( GameObject, jpt, DamageMarker( action.DamageMarker ).Position, _lastAttacker, GameObject.Name );
					break;
				}
				case DestructibleActionKind.DelayEffect:
				{
					var frame = DamageMarker( action.EffectMarker );
					PlayDamageEffects( action.GenericEffect ?? "", "", false, frame.Position, frame.Rotation );
					break;
				}
				case DestructibleActionKind.RegionState:
					for ( var i = 0; i < Definition.RegionNames.Count; i++ )
						if ( string.Equals( Definition.RegionNames[i], action.Region, StringComparison.OrdinalIgnoreCase ) ) _sim?.SetRegionDamageState( i, action.NewState );
					SetRegionState( action.Region ?? "", action.NewState, action.PermutationName ?? "", action.GenericEffect ?? "", action.EffectMarker ?? "" );
					break;
				case DestructibleActionKind.LoopingEffect:
					SetSectionLoop( action.NewState, action.GenericEffect ?? "", action.EffectMarker ?? "" );
					break;
				case DestructibleActionKind.EjectSeat:
					foreach ( var seat in AllSeats().ToArray() )
					{
						if ( !string.Equals( seat.Tag?.Label, action.Region, StringComparison.OrdinalIgnoreCase ) || seat.GetOccupant() is not { IsValid: true } rider ) continue;
						seat.PlaceExits( rider );
						seat.Eject( rider );
					}
					break;
			}
		}
		_damageActions.Clear();
		if ( state.Dead && !Dead ) Die();
		if ( state.Destroyed ) GameObject.Destroy();
	}

	// INFERRED: Halo seats nobody in a dead vehicle, so its riders get out.
	void Die()
	{
		Dead = true;
		_sinceDeath = 0;
		foreach ( var seat in AllSeats().ToArray() )
		{
			if ( seat.GetOccupant() is not { IsValid: true } rider ) continue;
			seat.PlaceExits( rider );
			seat.Eject( rider );
		}
	}

	Transform DamageMarker( string marker ) =>
		!string.IsNullOrEmpty( marker ) && Definition?.FindMarker( marker ) is not null ? MarkerWorld( marker ) : new Transform( Center, WorldRotation );

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void PlayDamageEffects( string generic, string specific, bool skipGenericSounds, Vector3 position, Rotation rotation )
	{
		if ( Application.IsHeadless ) return;
		if ( !string.IsNullOrEmpty( generic ) ) HaloExplosiveBarrel.SpawnEffectPrefab( GameIdent, generic, position, rotation, looping: false, muteSounds: skipGenericSounds, parent: null );
		if ( !string.IsNullOrEmpty( specific ) ) HaloExplosiveBarrel.SpawnEffectPrefab( GameIdent, specific, position, rotation, looping: false, muteSounds: false, parent: null );
	}

	// A region's damaged permutation and its looping effect on every machine.
	[Rpc.Broadcast( NetFlags.HostOnly )]
	void SetRegionState( string region, int state, string permutation, string loopingEffect, string marker )
	{
		if ( !_renderer.IsValid() || string.IsNullOrEmpty( region ) ) return;
		if ( _renderer.Model is { } model ) HaloDestructibleProp.ApplyRegionBodyGroup( _renderer, model, region, state, permutation );
		if ( string.IsNullOrEmpty( loopingEffect ) || Application.IsHeadless ) return;
		if ( _regionLoops.Remove( region, out var previous ) && previous.IsValid() ) previous.Destroy();
		var frame = DamageMarker( marker );
		var effect = HaloExplosiveBarrel.SpawnEffectPrefab( GameIdent, loopingEffect, frame.Position, frame.Rotation, looping: true, muteSounds: false, parent: _renderer.GameObject );
		if ( effect.IsValid() ) _regionLoops[region] = effect;
	}

	// Reach: a damage section's looping effect on every machine, replacing the one before; an empty effect stops it.
	[Rpc.Broadcast( NetFlags.HostOnly )]
	void SetSectionLoop( int section, string loopingEffect, string marker )
	{
		var key = $"#section{section}";
		if ( _regionLoops.Remove( key, out var previous ) && previous.IsValid() ) previous.Destroy();
		if ( string.IsNullOrEmpty( loopingEffect ) || Application.IsHeadless || !_renderer.IsValid() ) return;
		var frame = DamageMarker( marker );
		var effect = HaloExplosiveBarrel.SpawnEffectPrefab( GameIdent, loopingEffect, frame.Position, frame.Rotation, looping: true, muteSounds: false, parent: _renderer.GameObject );
		if ( effect.IsValid() ) _regionLoops[key] = effect;
	}

	void CleanupDamage()
	{
		foreach ( var effect in _regionLoops.Values ) if ( effect.IsValid() ) effect.Destroy();
		_regionLoops.Clear();
	}
}
