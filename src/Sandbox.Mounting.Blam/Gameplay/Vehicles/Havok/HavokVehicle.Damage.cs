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
	bool _inDamageTransfer;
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

	// Host: an EMP (a damage effect with the "emp" side effect). Reach cuts the seat power of the vehicle and its child turrets for each tag's EMP disabled time; other games keep the stand-in stall.
	public void ApplyEmp()
	{
		if ( !Networking.IsHost || Definition is not { } def ) return;
		if ( !def.IsReach )
		{
			Halo3VehicleEmp.Apply( this, 3.5f );
			return;
		}
		if ( _sim is not null ) _sim.ApplyEmp();
		else if ( def.EmpDisabledTime > 0 )
		{
			_turretEmpTime = def.EmpDisabledTime;
			SeatPower = 0;
		}
		foreach ( var child in _childTurrets )
			if ( child.IsValid() ) child.ApplyEmp();
	}

	// Host: damage from a weapon or blast, in Halo damage points.
	void TakeDamage( in DamageInfo damage, string globalMaterial = null )
	{
		ApplyHaloDamage( damage.Damage, damage.Tags.Has( "explosion" ), damage.Attacker, globalMaterial );
	}

	// Host: damage on an attached turret or trailer; runs its own damage state and transfers to the parent per model flags and Reach section transfers.
	void TakeChildDamage( in DamageInfo damage, string globalMaterial )
	{
		var parent = ParentVehicle;
		var childInfo = Definition?.DamageInfo;
		var parentInfo = parent.Definition?.DamageInfo;
		if ( childInfo is null || !(childInfo.MaximumVitality > 0f) )
		{
			if ( TurretDamageTransfer.PassesFlagDamageToParent( childInfo, parentInfo ) )
				parent.OnDamage( damage, globalMaterial );
			return;
		}

		var blast = damage.Tags.Has( "explosion" );
		var parentDamagedByFlag = TurretDamageTransfer.PassesFlagDamageToParent( childInfo, parentInfo );
		if ( parentDamagedByFlag )
		{
			parent.Wake();
			parent.ApplyHaloDamage( damage.Damage, blast, damage.Attacker, transferOrigin: this );
		}

		var transferredToParent = ApplyHaloDamage( damage.Damage, blast, damage.Attacker, globalMaterial, skipParentTransfer: parentDamagedByFlag );
		DamageRiders( _seats, damage, blast );
		if ( blast && (parentDamagedByFlag || transferredToParent) )
			parent.PushBlast( damage );
	}

	// Host: Halo damage points against the damage info; responses play, regions change, transfers propagate and the vehicle may die.
	internal bool ApplyHaloDamage( float points, bool areaOfEffect, GameObject attacker, string globalMaterial = null, int? explicitSection = null, HavokVehicle transferOrigin = null, bool skipParentTransfer = false )
	{
		if ( !Networking.IsHost || _inDamageTransfer || !(points > 0) || DamageState is not { Destroyed: false } state ) return false;
		if ( attacker.IsValid() ) _lastAttacker = attacker.Id;
		_inDamageTransfer = true;
		try
		{
			state.ApplyDamage( points, areaOfEffect, specialDeath: false, _damageActions, globalMaterial, explicitSection: explicitSection );
			var transferredToParent = RunDamageActions( state, areaOfEffect, attacker, transferOrigin, skipParentTransfer );
			if ( areaOfEffect && !IsAttachedTurret && state.Definition.PassesAreaDamageToChildren )
			{
				foreach ( var child in _childTurrets )
					if ( child.IsValid() && child != transferOrigin )
						child.ApplyHaloDamage( points, areaOfEffect: true, attacker, transferOrigin: this );
			}
			return transferredToParent;
		}
		finally
		{
			_inDamageTransfer = false;
		}
	}

	// Host: applies a health ceiling (0..1) from a parent or child damage transfer.
	internal void ApplyHaloCeiling( float healthFraction, int sectionIndex, GameObject attacker, HavokVehicle transferOrigin = null )
	{
		if ( !Networking.IsHost || _inDamageTransfer || DamageState is not { Destroyed: false } state ) return;
		if ( attacker.IsValid() ) _lastAttacker = attacker.Id;
		_inDamageTransfer = true;
		try
		{
			state.ApplyCeiling( healthFraction, sectionIndex, specialDeath: false, _damageActions );
			RunDamageActions( state, areaOfEffect: false, attacker, transferOrigin, skipParentTransfer: false );
		}
		finally
		{
			_inDamageTransfer = false;
		}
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
		if ( _damageActions.Count > 0 && !_inDamageTransfer )
		{
			_inDamageTransfer = true;
			try
			{
				RunDamageActions( _damage, areaOfEffect: false, attacker: null, transferOrigin: null, skipParentTransfer: false );
			}
			finally
			{
				_inDamageTransfer = false;
			}
		}
		if ( Dead && _sinceDeath > WreckSeconds && !_damage.Destroyed ) GameObject.Destroy();
	}

	bool RunDamageActions( DestructiblePropState state, bool areaOfEffect, GameObject attacker, HavokVehicle transferOrigin, bool skipParentTransfer )
	{
		var transferredToParent = false;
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
				case DestructibleActionKind.ParentDamage:
					if ( !skipParentTransfer && ParentVehicle.IsValid() && ParentVehicle != transferOrigin
						&& TurretDamageTransfer.AllowsTransferToParent( Definition?.DamageInfo, ParentVehicle.Definition?.DamageInfo ) )
					{
						ParentVehicle.Wake();
						if ( action.TransferFunction == BarrelDamageTransferFunction.Ceiling )
						{
							ParentVehicle.ApplyHaloCeiling( action.Amount, action.NewState, attacker, transferOrigin: this );
							transferredToParent = true;
						}
						else if ( action.Amount > 0f )
						{
							ParentVehicle.ApplyHaloDamage( action.Amount, areaOfEffect, attacker, explicitSection: action.NewState >= 0 ? action.NewState : null, transferOrigin: this );
							transferredToParent = true;
						}
					}
					break;
				case DestructibleActionKind.ChildDamage:
					foreach ( var child in _childTurrets.ToArray() )
					{
						if ( !child.IsValid() || child == transferOrigin ) continue;
						if ( !TurretDamageTransfer.MatchesChildSection( action.NewState, child.AttachmentDamageSection ) ) continue;
						if ( action.TransferFunction == BarrelDamageTransferFunction.Ceiling )
							child.ApplyHaloCeiling( action.Amount, -1, attacker, transferOrigin: this );
						else if ( action.Amount > 0f )
							child.ApplyHaloDamage( action.Amount, areaOfEffect, attacker, transferOrigin: this );
					}
					break;
			}
		}
		_damageActions.Clear();
		if ( state.Dead && !Dead ) Die();
		if ( state.Destroyed ) GameObject.Destroy();
		return transferredToParent;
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
