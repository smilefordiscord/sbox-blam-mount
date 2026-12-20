using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam;

using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// Halo 2 / Halo 3 model region damage states (TagLayouts.Options.ModelState).
public enum DestructibleRegionDamageState
{
	Default = 0,
	MinorDamage = 1,
	MediumDamage = 2,
	MajorDamage = 3,
	Destroyed = 4,
}

// A region's damaged state entry from hlmt variants: optional replacement permutation and optional looping effect.
public sealed record DestructibleVariantState(
	string Region,
	int State,
	string PermutationName,
	string LoopingEffect,
	string Marker );

// One entry in hlmt new_damage_info.damage_constraints: links a damage constraint / group name to a phmo constraint name.
public sealed record DestructibleDamageConstraint(
	string PhysicsConstraintName,
	string DamageConstraintName,
	string GroupName,
	float GroupProbabilityScale );

public enum DestructiblePhysicsJointKind
{
	Hinge,
	LimitedHinge,
	Ragdoll,
	BallAndSocket,
}

// One phmo constraint of a destructible prop, so runtime can loosen a rigid FixedJoint into its underlying Hinge/Ball joint
// (or anchor a world-jointed body) without re-reading the map file. World frames are in Halo world units (only used when BoneB is null).
public sealed record DestructiblePhysicsConstraint(
	string Name,
	DestructiblePhysicsJointKind Kind,
	int JointIndex,
	string BoneA,
	string BoneB,
	bool Rigid,
	float LimitMin,
	float LimitMax,
	float SwingLimit,
	float Friction,
	Vector3 WorldFramePosition = default,
	Quaternion WorldFrameRotation = default,
	Vector3 WorldAnchorPosition = default,
	Quaternion WorldAnchorRotation = default );

// Engine-free definition of a non-explosive destructible Halo 2 or Halo 3 crate/scenery object
// (barricades, glass panels, bridge latches, shutters, pallets, crates, shields), read from its hlmt, jpt!, effe and phmo tags.
// Explosive barrels (objects that both destroy themselves and detonate a damaging jpt!) are explicitly excluded.
// Reach keeps the body in a damage section: BodySection names it, its health is the body's, and RechargeFractions are the steps the body recharges up to.
public sealed record DestructiblePropDefinition(
	string GameIdent,
	string ModelPath,
	float MaximumVitality,
	int IndirectDamageSection,
	string GlobalIndirectMaterial,
	float MinimumStunDamage,
	float StunTime,
	float RechargeFraction,
	float HealthRechargeVelocity,
	bool CannotDieFromDamage,
	bool OnlyDamagedByExplosives,
	IReadOnlyList<BarrelMaterial> Materials,
	IReadOnlyList<BarrelDamageSection> DamageSections,
	IReadOnlyList<DestructibleVariantState> VariantStates,
	IReadOnlyDictionary<string, BarrelDamageEffect> DamageEffects,
	IReadOnlyDictionary<string, BarrelEffectMeta> Effects,
	IReadOnlyList<DestructibleDamageConstraint> DamageConstraints = null,
	IReadOnlyList<DestructiblePhysicsConstraint> PhysicsConstraints = null,
	IReadOnlyDictionary<string, IReadOnlyList<string>> RegionExclusiveBones = null,
	int BodySection = -1,
	IReadOnlyList<float> RechargeFractions = null,
	bool TakesDamageForChildren = false,
	bool ParentNeverTakesDamage = false,
	bool PassesAreaDamageToChildren = false,
	bool PassesAttachedDamageToRiders = false );

// Engine-free turret-to-parent and parent-to-child damage transfer rules shared by Halo 3, ODST and Reach.
public static class TurretDamageTransfer
{
	// Whether a hit on a child object passes full damage up to its parent via damage-info flags (children with no damage info always pass through).
	public static bool PassesFlagDamageToParent( DestructiblePropDefinition child, DestructiblePropDefinition parent )
	{
		if ( parent is null )
			return false;
		if ( child is null || !(child.MaximumVitality > 0f) )
			return true;
		return parent.TakesDamageForChildren && !child.ParentNeverTakesDamage;
	}

	// Whether an explicit section or response toParent transfer from a child may damage its parent.
	public static bool AllowsTransferToParent( DestructiblePropDefinition child, DestructiblePropDefinition parent ) =>
		parent is not null && (child is null || !child.ParentNeverTakesDamage);

	// Whether a child attachment's damage section index matches a parent's toChildren transfer section (-1 matches any child).
	public static bool MatchesChildSection( int transferSection, int attachmentDamageSection ) =>
		transferSection < 0 || attachmentDamageSection == transferSection;
}

// What DestructiblePropState asks its host to perform on a tick or hit.
public enum DestructibleActionKind
{
	// One-shot shatter / break / transition effect(s), debris, and optional non-explosive damage effect (e.g. sound/shake).
	Transition,
	// Timed delay effect (plays while a delayed response counts down).
	DelayEffect,
	// Region damage state transition (updates body group / damaged permutation and plays optional looping effect).
	RegionState,
	// Loosens a rigid Havok constraint into its underlying hinge / ball joint (e.g. Zanzibar bridge drop, awnings, hatches).
	LoosenConstraint,
	// Destroys/breaks a Havok constraint so the bodies detach freely.
	DestroyConstraint,
	// Reach: a section's looping effect, replacing the one before (NewState is the section, GenericEffect null stops it).
	LoopingEffect,
	// Reach: the rider of the seat labelled Region gets out.
	EjectSeat,
	// Reach: a child section or response transfers damage or a health ceiling to its parent (NewState is the parent section or -1).
	ParentDamage,
	// Reach: a parent section or response transfers damage or a health ceiling to attached children matching NewState (-1 for all).
	ChildDamage,
}

public readonly record struct DestructibleAction(
	DestructibleActionKind Kind,
	string GenericEffect,
	string SpecificEffect,
	bool SkipGenericSounds,
	string EffectMarker,
	string DamageEffect,
	string DamageMarker,
	string Region,
	int NewState,
	string PermutationName,
	string ConstraintName = null,
	float Amount = 0f,
	BarrelDamageTransferFunction TransferFunction = BarrelDamageTransferFunction.Percent );

// Pure Halo 2 / Halo 3 non-explosive destructible prop damage state machine (30 Hz ticks), shared by runtime and headless tests.
public sealed class DestructiblePropState
{
	public const float TicksPerSecond = 30f;
	const float BodyEpsilon = 0.0001f;

	struct SectionState
	{
		public float Health;
		public uint Fired;
		public int Pending;
		public int PendingTicks;
		public bool PendingSpecialDeath;
	}

	readonly DestructiblePropDefinition _def;
	readonly SectionState[] _sections;
	readonly Dictionary<string, int> _regionStates = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> _loosenedConstraints = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> _destroyedConstraints = new( StringComparer.OrdinalIgnoreCase );
	readonly Func<float> _nextRandom;
	readonly bool[] _looping;
	float _body = 1f;
	int _bodyStunTicks;
	bool _destroying;
	bool _skipEffects;

	public DestructiblePropDefinition Definition => _def;
	public bool Dead { get; private set; }
	public bool Destroyed { get; private set; }
	public float BodyHealth => _body;
	public IReadOnlyDictionary<string, int> RegionStates => _regionStates;
	public IReadOnlyCollection<string> LoosenedConstraints => _loosenedConstraints;
	public IReadOnlyCollection<string> DestroyedConstraints => _destroyedConstraints;

	public DestructiblePropState( DestructiblePropDefinition definition, Func<float> nextRandom = null )
	{
		_def = definition ?? throw new ArgumentNullException( nameof( definition ) );
		_nextRandom = nextRandom ?? (() => 0.5f);
		_sections = new SectionState[definition.DamageSections.Count];
		_looping = new bool[_sections.Length];
		for ( var i = 0; i < _sections.Length; i++ )
			_sections[i] = new SectionState { Health = 1f, Pending = -1 };
	}

	public int GetRegionState( string region ) =>
		!string.IsNullOrEmpty( region ) && _regionStates.TryGetValue( region, out var state ) ? state : 0;

	public float GetSectionHealth( int sectionIndex ) =>
		sectionIndex >= 0 && sectionIndex < _sections.Length ? _sections[sectionIndex].Health : 0f;

	// Applies Halo damage points. Direct hits strike the matching material's damage section (or explicitSection when given); area damage strikes the indirect section.
	public void ApplyDamage( float damagePoints, bool areaOfEffect, bool specialDeath, List<DestructibleAction> actions, string globalMaterial = null, bool strictMaterial = false, int? explicitSection = null )
	{
		if ( Destroyed || !(damagePoints > 0) || !(_def.MaximumVitality > 0) )
			return;
		if ( _def.OnlyDamagedByExplosives && !areaOfEffect && !specialDeath )
			return;

		var fraction = damagePoints / _def.MaximumVitality;
		var bodyFraction = 0f;
		var sectionIndex = explicitSection is { } chosen && IsValidSection( chosen )
			? chosen
			: ResolveSection( areaOfEffect, globalMaterial, strictMaterial );
		if ( sectionIndex >= 0 && sectionIndex < _sections.Length )
		{
			var section = _def.DamageSections[sectionIndex];
			if ( section.VitalityPercentage > 0 )
			{
				ref var s = ref _sections[sectionIndex];
				if ( s.Pending >= 0 && (areaOfEffect || specialDeath || fraction >= section.VitalityPercentage) )
				{
					var pending = s.Pending;
					var pendingSpecial = s.PendingSpecialDeath || specialDeath;
					s.Pending = -1;
					s.PendingTicks = 0;
					Execute( sectionIndex, pending, pendingSpecial, actions );
					if ( Destroyed )
						return;
				}

				DamageSection( sectionIndex, fraction / section.VitalityPercentage, areaOfEffect, specialDeath, actions );
				if ( Destroyed )
					return;
			}

			if ( section.Transfers is { Count: > 0 } )
			{
				var visited = new HashSet<int> { sectionIndex };
				bodyFraction = Transfer( sectionIndex, damagePoints, areaOfEffect, specialDeath, actions, visited );
				if ( Destroyed )
					return;
			}
		}

		if ( Dead )
			return;

		var absorbs = sectionIndex >= 0 && sectionIndex < _def.DamageSections.Count
			&& _def.DamageSections[sectionIndex].Flags.HasFlag( BarrelDamageSectionFlags.AbsorbsBodyDamage );
		if ( !absorbs )
			bodyFraction += fraction;
		if ( bodyFraction > 0 )
		{
			_body -= bodyFraction;
			if ( _def.CannotDieFromDamage )
				_body = MathF.Max( _body, BodyEpsilon );
			if ( damagePoints > _def.MinimumStunDamage )
				_bodyStunTicks = Ticks( _def.StunTime );
		}

		if ( _body <= 0 )
			Kill( areaOfEffect, specialDeath, actions );
	}

	// Applies a health fraction ceiling (0..1) from a parent or child transfer to a section, or to the body when sectionIndex < 0.
	public void ApplyCeiling( float healthFraction, int sectionIndex, bool specialDeath, List<DestructibleAction> actions )
	{
		if ( Destroyed )
			return;

		var ceiling = Math.Clamp( healthFraction, 0f, 1f );
		if ( sectionIndex >= 0 && IsValidSection( sectionIndex ) )
		{
			Ceil( sectionIndex, ceiling, specialDeath, actions );
			return;
		}

		if ( IsValidSection( _def.BodySection ) )
		{
			Ceil( _def.BodySection, ceiling, specialDeath, actions );
			return;
		}

		if ( Dead || _body <= ceiling )
			return;

		_body = ceiling;
		if ( _def.CannotDieFromDamage )
			_body = MathF.Max( _body, BodyEpsilon );
		if ( _body <= 0f )
			Kill( areaOfEffect: false, specialDeath, actions );
	}

	// Reach: the hit section passes shares of the hit on to other sections, parent or children; returns the share that reaches the body.
	float Transfer( int from, float damagePoints, bool areaOfEffect, bool specialDeath, List<DestructibleAction> actions, HashSet<int> visited )
	{
		var body = 0f;
		var transfers = _def.DamageSections[from].Transfers;
		if ( transfers is not { Count: > 0 } )
			return 0f;

		foreach ( var transfer in transfers )
		{
			if ( !(areaOfEffect ? transfer.AreaOfEffect : transfer.Direct) )
				continue;

			var points = transfer.Function switch
			{
				BarrelDamageTransferFunction.Percent => damagePoints * transfer.Amount,
				BarrelDamageTransferFunction.Points => transfer.Amount,
				_ => transfer.Amount,
			};

			if ( transfer.Target == BarrelDamageTransferTarget.Parent )
			{
				if ( transfer.Function == BarrelDamageTransferFunction.Ceiling || points > 0f )
					actions.Add( new DestructibleAction( DestructibleActionKind.ParentDamage, null, null, false, null, null, null, null, transfer.Section, null, Amount: points, TransferFunction: transfer.Function ) );
				continue;
			}

			if ( transfer.Target == BarrelDamageTransferTarget.Children )
			{
				if ( transfer.Function == BarrelDamageTransferFunction.Ceiling || points > 0f )
					actions.Add( new DestructibleAction( DestructibleActionKind.ChildDamage, null, null, false, null, null, null, null, transfer.Section, null, Amount: points, TransferFunction: transfer.Function ) );
				continue;
			}

			if ( transfer.Section == from || !IsValidSection( transfer.Section ) || !visited.Add( transfer.Section ) )
				continue;

			if ( transfer.Function == BarrelDamageTransferFunction.Ceiling )
			{
				Ceil( transfer.Section, Math.Clamp( transfer.Amount, 0f, 1f ), specialDeath, actions );
				if ( Destroyed )
					return 0f;
				continue;
			}

			if ( !(points > 0f) )
				continue;

			var share = points / _def.MaximumVitality;
			var target = _def.DamageSections[transfer.Section];
			if ( target.VitalityPercentage > 0 )
			{
				DamageSection( transfer.Section, share / target.VitalityPercentage, areaOfEffect, specialDeath, actions );
				if ( Destroyed )
					return 0f;
			}
			if ( !target.Flags.HasFlag( BarrelDamageSectionFlags.AbsorbsBodyDamage ) )
				body += share;

			if ( target.Transfers is { Count: > 0 } )
			{
				body += Transfer( transfer.Section, points, areaOfEffect, specialDeath, actions, visited );
				if ( Destroyed )
					return 0f;
			}
		}
		return body;
	}

	// Reach: a response caps a section's health; the body follows when that section is the body.
	void Ceil( int index, float health, bool specialDeath, List<DestructibleAction> actions )
	{
		if ( !IsValidSection( index ) || _sections[index].Health <= health )
			return;

		var delta = _sections[index].Health - health;
		var target = _def.DamageSections[index];
		DamageSection( index, delta, areaOfEffect: false, specialDeath, actions );
		if ( Destroyed || Dead || target.Flags.HasFlag( BarrelDamageSectionFlags.AbsorbsBodyDamage ) )
			return;

		_body -= delta * target.VitalityPercentage;
		if ( _def.CannotDieFromDamage )
			_body = MathF.Max( _body, BodyEpsilon );
		if ( _body <= 0 )
			Kill( areaOfEffect: false, specialDeath, actions );
	}

	// Halo 3 recharges the body up to one fraction; Reach up to the next of its steps.
	float RechargeLimit()
	{
		if ( _def.RechargeFractions is not { Count: > 0 } steps )
			return _def.RechargeFraction;
		var limit = 0f;
		foreach ( var step in steps )
		{
			if ( step >= _body - 1e-5f && (limit <= 0 || step < limit) )
				limit = step;
		}
		return limit;
	}

	// Advances one 30 Hz Halo tick: body recharge and delayed response timers.
	public void Tick( List<DestructibleAction> actions )
	{
		if ( Destroyed )
			return;

		var limit = RechargeLimit();
		if ( !Dead && limit > _body && _def.HealthRechargeVelocity > 0 )
		{
			if ( _bodyStunTicks == 0 )
			{
				_body = MathF.Min( _body + _def.HealthRechargeVelocity / TicksPerSecond, limit );
				if ( IsValidSection( _def.BodySection ) )
					_sections[_def.BodySection].Health = MathF.Max( _sections[_def.BodySection].Health, _body );
			}
			else
				_bodyStunTicks--;
		}

		for ( var i = 0; i < _sections.Length; i++ )
		{
			ref var s = ref _sections[i];
			if ( s.Pending < 0 )
				continue;
			if ( --s.PendingTicks > 0 )
				continue;

			var pending = s.Pending;
			var special = s.PendingSpecialDeath;
			s.Pending = -1;
			Execute( i, pending, special, actions );
			if ( Destroyed )
				return;
		}
	}

	int ResolveSection( bool areaOfEffect, string globalMaterial, bool strictMaterial )
	{
		if ( areaOfEffect )
		{
			if ( IsValidActiveSection( _def.IndirectDamageSection ) )
				return _def.IndirectDamageSection;
		}

		if ( !string.IsNullOrEmpty( globalMaterial ) )
		{
			var matchedInvulnerable = false;
			for ( var i = 0; i < _def.Materials.Count; i++ )
			{
				if ( string.Equals( _def.Materials[i].GlobalMaterial, globalMaterial, StringComparison.OrdinalIgnoreCase ) )
				{
					if ( IsValidSection( _def.Materials[i].DamageSection ) )
						return _def.Materials[i].DamageSection;
					matchedInvulnerable = true;
				}
			}

			for ( var i = 0; i < _def.Materials.Count; i++ )
			{
				if ( string.Equals( _def.Materials[i].Name, globalMaterial, StringComparison.OrdinalIgnoreCase ) )
				{
					if ( IsValidSection( _def.Materials[i].DamageSection ) )
						return _def.Materials[i].DamageSection;
					matchedInvulnerable = true;
				}
			}

			for ( var i = 0; i < _def.DamageSections.Count; i++ )
			{
				if ( string.Equals( _def.DamageSections[i].Name, globalMaterial, StringComparison.OrdinalIgnoreCase ) )
					return i;
			}

			// When strictMaterial is set (a multi-body prop whose weak spot has its own physics body, like Zanzibar
			// main_crane's pin vs ramp), hitting an explicitly invulnerable material does not redirect to the weak spot.
			if ( strictMaterial && matchedInvulnerable && HasAnyVulnerableMaterial() )
				return -1;
		}

		// Prefer a material-linked section that actually has vitality and responses (skips Halo 2 dummy 'null' sections).
		for ( var i = 0; i < _def.Materials.Count; i++ )
		{
			if ( IsValidActiveSection( _def.Materials[i].DamageSection ) )
				return _def.Materials[i].DamageSection;
		}

		for ( var i = 0; i < _def.Materials.Count; i++ )
		{
			if ( IsValidSection( _def.Materials[i].DamageSection ) )
				return _def.Materials[i].DamageSection;
		}

		if ( IsValidActiveSection( _def.IndirectDamageSection ) )
			return _def.IndirectDamageSection;

		for ( var i = 0; i < _def.DamageSections.Count; i++ )
		{
			if ( IsValidActiveSection( i ) )
				return i;
		}

		return IsValidSection( _def.IndirectDamageSection )
			? _def.IndirectDamageSection
			: (_def.DamageSections.Count > 0 ? 0 : -1);
	}

	bool IsValidSection( int index ) => index >= 0 && index < _sections.Length;

	bool IsValidActiveSection( int index ) =>
		index >= 0 && index < _sections.Length
		&& _def.DamageSections[index].VitalityPercentage > 0
		&& _def.DamageSections[index].InstantResponses.Count > 0;

	bool HasAnyVulnerableMaterial()
	{
		for ( var i = 0; i < _def.Materials.Count; i++ )
		{
			if ( IsValidSection( _def.Materials[i].DamageSection ) )
				return true;
		}
		return false;
	}

	void DamageSection( int index, float sectionFraction, bool areaOfEffect, bool specialDeath, List<DestructibleAction> actions )
	{
		var section = _def.DamageSections[index];
		ref var s = ref _sections[index];
		s.Health = MathF.Max( 0f, s.Health - sectionFraction );

		var responses = section.InstantResponses;
		var previousFired = false;
		for ( var r = 0; r < responses.Count; r++ )
		{
			var fired = previousFired;
			previousFired = false;
			if ( Fired( _sections[index], r ) || _sections[index].Pending == r )
				continue;

			var resp = responses[r];
			if ( s.Health > resp.DamageThreshold + 1e-5f )
				continue;
			if ( !MatchesContext( resp, areaOfEffect, specialDeath ) )
				continue;

			_skipEffects = fired && resp.SkipsEffectsAfterPrevious;
			Trigger( index, r, specialDeath, actions );
			_skipEffects = false;
			previousFired = true;
			if ( Destroyed )
				return;
		}
	}

	void Kill( bool areaOfEffect, bool specialDeath, List<DestructibleAction> actions )
	{
		if ( Dead )
			return;

		Dead = true;
		_body = 0;

		for ( var i = 0; i < _sections.Length; i++ )
		{
			var section = _def.DamageSections[i];
			if ( !section.Flags.HasFlag( BarrelDamageSectionFlags.TakesFullDamageWhenObjectDies ) )
				continue;

			_sections[i].Health = 0;
			FireZeroResponses( i, areaOfEffect, specialDeath, immediate: false, actions );
			if ( Destroyed )
				return;
		}
	}

	void RequestDestroy( bool specialDeath, List<DestructibleAction> actions )
	{
		if ( Destroyed || _destroying )
		{
			Destroyed = true;
			return;
		}

		_destroying = true;

		var scheduledDelayed = false;
		for ( var i = 0; i < _sections.Length; i++ )
		{
			var section = _def.DamageSections[i];
			if ( !section.Flags.HasFlag( BarrelDamageSectionFlags.TakesFullDamageWhenObjectDestroyed ) )
				continue;

			_sections[i].Health = 0;
			var beforePending = _sections[i].Pending;
			FireZeroResponses( i, areaOfEffect: false, specialDeath, immediate: false, actions );
			if ( _sections[i].Pending >= 0 && _sections[i].Pending != beforePending )
				scheduledDelayed = true;
		}

		if ( scheduledDelayed && !Destroyed )
		{
			_destroying = false;
			return;
		}

		Destroyed = true;
	}

	void FireZeroResponses( int index, bool areaOfEffect, bool specialDeath, bool immediate, List<DestructibleAction> actions )
	{
		var responses = _def.DamageSections[index].InstantResponses;
		for ( var r = 0; r < responses.Count; r++ )
		{
			if ( Fired( _sections[index], r ) || _sections[index].Pending == r )
				continue;

			var resp = responses[r];
			if ( resp.DamageThreshold != 0 )
				continue;
			if ( !MatchesContext( resp, areaOfEffect, specialDeath ) )
				continue;

			if ( immediate )
				Execute( index, r, specialDeath, actions );
			else
				Trigger( index, r, specialDeath, actions );

			if ( Destroyed )
				return;
		}
	}

	static bool MatchesContext( BarrelInstantResponse resp, bool areaOfEffect, bool specialDeath )
	{
		// 0 = all, 1 = area effect only, 2 = local/direct only.
		if ( resp.ResponseType == 1 && !areaOfEffect )
			return false;
		if ( resp.ResponseType == 2 && areaOfEffect )
			return false;
		if ( resp.Flags.HasFlag( BarrelInstantResponseFlags.OnlyOnSpecialDeath ) && !specialDeath )
			return false;
		if ( resp.Flags.HasFlag( BarrelInstantResponseFlags.OnlyNotOnSpecialDeath ) && specialDeath )
			return false;
		return true;
	}

	void Trigger( int index, int r, bool specialDeath, List<DestructibleAction> actions )
	{
		var response = _def.DamageSections[index].InstantResponses[r];
		ref var s = ref _sections[index];
		if ( response.SkipFraction > 0 && response.SkipFraction > _nextRandom() )
		{
			if ( r < 32 )
				s.Fired |= 1u << r;
			return;
		}

		if ( response.ResponseDelay <= 0 )
		{
			Execute( index, r, specialDeath, actions );
			return;
		}

		if ( s.Pending == r )
			return;
		if ( s.Pending >= 0 )
		{
			var earlier = s.Pending;
			var earlierSpecial = s.PendingSpecialDeath;
			s.Pending = -1;
			Execute( index, earlier, earlierSpecial, actions );
			if ( Destroyed )
				return;
		}

		s = ref _sections[index];
		s.Pending = r;
		s.PendingTicks = Math.Max( 1, Ticks( response.ResponseDelay ) );
		s.PendingSpecialDeath = specialDeath;

		if ( !string.IsNullOrEmpty( response.DelayEffect ) )
		{
			actions.Add( new DestructibleAction(
				DestructibleActionKind.DelayEffect,
				response.DelayEffect,
				null,
				SkipGenericSounds: false,
				response.DelayEffectMarker,
				null,
				null,
				response.Region,
				response.NewState,
				null ) );
		}

		EmitRegionState( response, actions );
	}

	void Execute( int index, int r, bool specialDeath, List<DestructibleAction> actions )
	{
		var response = _def.DamageSections[index].InstantResponses[r];
		if ( r < 32 )
			_sections[index].Fired |= 1u << r;

		var generic = _skipEffects ? null : response.TransitionEffect;
		var specific = _skipEffects ? null : response.SpecificTransitionEffect;
		var hasEffect = !string.IsNullOrEmpty( generic )
			|| !string.IsNullOrEmpty( specific )
			|| !string.IsNullOrEmpty( response.TransitionDamageEffect );
		if ( hasEffect )
		{
			actions.Add( new DestructibleAction(
				DestructibleActionKind.Transition,
				generic,
				specific,
				response.Flags.HasFlag( BarrelInstantResponseFlags.SkipSoundsOnGenericEffect ),
				response.EffectMarker,
				response.TransitionDamageEffect,
				response.DamageEffectMarker,
				response.Region,
				response.NewState,
				null ) );
		}

		if ( response.ResponseDelay <= 0 )
			EmitRegionState( response, actions );

		EmitConstraintDamage( response, actions );

		if ( !string.IsNullOrEmpty( response.LoopingEffect ) || _looping[index] )
		{
			_looping[index] = !string.IsNullOrEmpty( response.LoopingEffect );
			actions.Add( new DestructibleAction( DestructibleActionKind.LoopingEffect, response.LoopingEffect, null, false, response.EffectMarker, null, null, null, index, null ) );
		}

		if ( response.EjectedSeats is { } seats )
		{
			foreach ( var seat in seats )
				actions.Add( new DestructibleAction( DestructibleActionKind.EjectSeat, null, null, false, null, null, null, seat, 0, null ) );
		}

		if ( response.Ceilings is { } ceilings )
		{
			foreach ( var ceiling in ceilings )
			{
				Ceil( ceiling.Section, ceiling.Health, specialDeath, actions );
				if ( Destroyed )
					return;
			}
		}

		if ( response.ExternalTransfers is { } external )
		{
			foreach ( var transfer in external )
			{
				var kind = transfer.Target == BarrelDamageTransferTarget.Parent
					? DestructibleActionKind.ParentDamage
					: DestructibleActionKind.ChildDamage;
				actions.Add( new DestructibleAction( kind, null, null, false, null, null, null, null, transfer.Section, null, Amount: transfer.Amount, TransferFunction: transfer.Function ) );
			}
		}

		if ( response.Flags.HasFlag( BarrelInstantResponseFlags.KillsObject ) )
			Kill( areaOfEffect: false, specialDeath, actions );

		if ( response.Flags.HasFlag( BarrelInstantResponseFlags.DestroysObject ) )
			RequestDestroy( specialDeath, actions );
	}

	void EmitRegionState( BarrelInstantResponse response, List<DestructibleAction> actions )
	{
		EmitRegionState( response.Region, response.NewState, response.DelayEffect, actions );
		EmitRegionState( response.SecondaryRegion, response.SecondaryNewState, response.DelayEffect, actions );
		if ( response.MoreRegions is { } more )
		{
			foreach ( var transition in more )
				EmitRegionState( transition.Region, transition.NewState, response.DelayEffect, actions );
		}
	}

	void EmitRegionState( string region, int newState, string delayEffect, List<DestructibleAction> actions )
	{
		if ( string.IsNullOrEmpty( region ) || newState <= 0 )
			return;

		var current = GetRegionState( region );
		if ( newState <= current )
			return;

		_regionStates[region] = newState;

		var variantState = _def.VariantStates.FirstOrDefault( v =>
			string.Equals( v.Region, region, StringComparison.OrdinalIgnoreCase )
			&& v.State == newState );

		var loopingEffect = variantState?.LoopingEffect;
		if ( !string.IsNullOrEmpty( loopingEffect )
			&& string.Equals( loopingEffect, delayEffect, StringComparison.OrdinalIgnoreCase ) )
		{
			loopingEffect = null;
		}

		actions.Add( new DestructibleAction(
			DestructibleActionKind.RegionState,
			loopingEffect,
			null,
			SkipGenericSounds: false,
			variantState?.Marker ?? "",
			null,
			null,
			region,
			newState,
			variantState?.PermutationName ?? "" ) );
	}

	void EmitConstraintDamage( BarrelInstantResponse response, List<DestructibleAction> actions )
	{
		var kind = response.ConstraintDamageType;
		var targetName = response.ConstraintName;
		if ( kind == DestructibleConstraintDamageType.None || string.IsNullOrEmpty( targetName ) )
			return;

		var destroy = kind is DestructibleConstraintDamageType.DestroyOneOfGroup or DestructibleConstraintDamageType.DestroyEntireGroup;
		var oneOnly = kind is DestructibleConstraintDamageType.DestroyOneOfGroup or DestructibleConstraintDamageType.LoosenOneOfGroup;
		var tracked = destroy ? _destroyedConstraints : _loosenedConstraints;
		var actionKind = destroy ? DestructibleActionKind.DestroyConstraint : DestructibleActionKind.LoosenConstraint;

		void Emit( string phmoName )
		{
			if ( string.IsNullOrEmpty( phmoName ) || !tracked.Add( phmoName ) )
				return;
			actions.Add( new DestructibleAction(
				actionKind,
				null,
				null,
				SkipGenericSounds: false,
				null,
				null,
				null,
				null,
				0,
				null,
				phmoName ) );
		}

		var constraints = _def.DamageConstraints;
		if ( constraints is { Count: > 0 } )
		{
			// 1. Direct match by damage constraint name (Halo 3 damage_handle_section_response checks this first).
			for ( var i = 0; i < constraints.Count; i++ )
			{
				if ( string.Equals( constraints[i].DamageConstraintName, targetName, StringComparison.OrdinalIgnoreCase ) )
				{
					Emit( constraints[i].PhysicsConstraintName );
					return;
				}
			}

			// 2. Match by constraint group name: either every undamaged member of the group or one weighted random member.
			List<DestructibleDamageConstraint> candidates = null;
			var totalWeight = 0f;
			for ( var i = 0; i < constraints.Count; i++ )
			{
				var c = constraints[i];
				if ( !string.Equals( c.GroupName, targetName, StringComparison.OrdinalIgnoreCase ) )
					continue;
				if ( string.IsNullOrEmpty( c.PhysicsConstraintName ) || tracked.Contains( c.PhysicsConstraintName ) )
					continue;

				if ( !oneOnly )
				{
					Emit( c.PhysicsConstraintName );
				}
				else
				{
					(candidates ??= new()).Add( c );
					totalWeight += MathF.Max( c.GroupProbabilityScale, 0f );
				}
			}

			if ( oneOnly && candidates is { Count: > 0 } )
			{
				var pick = candidates[0];
				if ( totalWeight > 0f )
				{
					var threshold = _nextRandom() * totalWeight;
					var sum = 0f;
					for ( var i = 0; i < candidates.Count; i++ )
					{
						sum += MathF.Max( candidates[i].GroupProbabilityScale, 0f );
						if ( sum >= threshold )
						{
							pick = candidates[i];
							break;
						}
					}
				}
				Emit( pick.PhysicsConstraintName );
				return;
			}
		}

		// Fallback: direct physics constraint name if no damage_constraints block entry matched.
		if ( _def.PhysicsConstraints is { Count: > 0 } phys )
		{
			for ( var i = 0; i < phys.Count; i++ )
			{
				if ( string.Equals( phys[i].Name, targetName, StringComparison.OrdinalIgnoreCase ) )
				{
					Emit( phys[i].Name );
					return;
				}
			}
		}
	}

	static bool Fired( in SectionState s, int r ) => r < 32 && (s.Fired & (1u << r)) != 0;

	static int Ticks( float seconds ) => (int)(seconds * TicksPerSecond + 0.5f);
}
