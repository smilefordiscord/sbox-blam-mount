using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam;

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

// Engine-free definition of a non-explosive destructible Halo 2 or Halo 3 crate/scenery object
// (barricades, glass panels, bridge latches, shutters, pallets, crates, shields), read from its hlmt, jpt! and effe tags.
// Explosive barrels (objects that both destroy themselves and detonate a damaging jpt!) are explicitly excluded.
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
	IReadOnlyDictionary<string, BarrelEffectMeta> Effects );

// What DestructiblePropState asks its host to perform on a tick or hit.
public enum DestructibleActionKind
{
	// One-shot shatter / break / transition effect(s), debris, and optional non-explosive damage effect (e.g. sound/shake).
	Transition,
	// Timed delay effect (plays while a delayed response counts down).
	DelayEffect,
	// Region damage state transition (updates body group / damaged permutation and plays optional looping effect).
	RegionState,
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
	string PermutationName );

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
	readonly Func<float> _nextRandom;
	float _body = 1f;
	int _bodyStunTicks;
	bool _destroying;

	public DestructiblePropDefinition Definition => _def;
	public bool Dead { get; private set; }
	public bool Destroyed { get; private set; }
	public float BodyHealth => _body;
	public IReadOnlyDictionary<string, int> RegionStates => _regionStates;

	public DestructiblePropState( DestructiblePropDefinition definition, Func<float> nextRandom = null )
	{
		_def = definition ?? throw new ArgumentNullException( nameof( definition ) );
		_nextRandom = nextRandom ?? (() => 0.5f);
		_sections = new SectionState[definition.DamageSections.Count];
		for ( var i = 0; i < _sections.Length; i++ )
			_sections[i] = new SectionState { Health = 1f, Pending = -1 };
	}

	public int GetRegionState( string region ) =>
		!string.IsNullOrEmpty( region ) && _regionStates.TryGetValue( region, out var state ) ? state : 0;

	public float GetSectionHealth( int sectionIndex ) =>
		sectionIndex >= 0 && sectionIndex < _sections.Length ? _sections[sectionIndex].Health : 0f;

	// Applies Halo damage points. Direct hits strike the matching material's damage section (or first material's section);
	// area damage strikes the indirect section.
	public void ApplyDamage( float damagePoints, bool areaOfEffect, bool specialDeath, List<DestructibleAction> actions, string globalMaterial = null )
	{
		if ( Destroyed || !(damagePoints > 0) || !(_def.MaximumVitality > 0) )
			return;
		if ( _def.OnlyDamagedByExplosives && !areaOfEffect && !specialDeath )
			return;

		var fraction = damagePoints / _def.MaximumVitality;
		var sectionIndex = ResolveSection( areaOfEffect, globalMaterial );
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
		}

		if ( Dead )
			return;

		var absorbs = sectionIndex >= 0 && sectionIndex < _def.DamageSections.Count
			&& _def.DamageSections[sectionIndex].Flags.HasFlag( BarrelDamageSectionFlags.AbsorbsBodyDamage );
		if ( !absorbs )
		{
			_body -= fraction;
			if ( _def.CannotDieFromDamage )
				_body = MathF.Max( _body, BodyEpsilon );
			if ( damagePoints > _def.MinimumStunDamage )
				_bodyStunTicks = Ticks( _def.StunTime );
		}

		if ( _body <= 0 )
			Kill( areaOfEffect, specialDeath, actions );
	}

	// Advances one 30 Hz Halo tick: body recharge and delayed response timers.
	public void Tick( List<DestructibleAction> actions )
	{
		if ( Destroyed )
			return;

		if ( !Dead && _def.RechargeFraction > _body && _def.HealthRechargeVelocity > 0 )
		{
			if ( _bodyStunTicks == 0 )
				_body = MathF.Min( _body + _def.HealthRechargeVelocity / TicksPerSecond, _def.RechargeFraction );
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

	int ResolveSection( bool areaOfEffect, string globalMaterial )
	{
		if ( areaOfEffect )
		{
			if ( _def.IndirectDamageSection >= 0 && _def.IndirectDamageSection < _sections.Length )
				return _def.IndirectDamageSection;
		}

		if ( !string.IsNullOrEmpty( globalMaterial ) )
		{
			for ( var i = 0; i < _def.Materials.Count; i++ )
			{
				if ( string.Equals( _def.Materials[i].GlobalMaterial, globalMaterial, StringComparison.OrdinalIgnoreCase )
					&& _def.Materials[i].DamageSection >= 0
					&& _def.Materials[i].DamageSection < _sections.Length )
					return _def.Materials[i].DamageSection;
			}

			for ( var i = 0; i < _def.Materials.Count; i++ )
			{
				if ( string.Equals( _def.Materials[i].Name, globalMaterial, StringComparison.OrdinalIgnoreCase )
					&& _def.Materials[i].DamageSection >= 0
					&& _def.Materials[i].DamageSection < _sections.Length )
					return _def.Materials[i].DamageSection;
			}

			for ( var i = 0; i < _def.DamageSections.Count; i++ )
			{
				if ( string.Equals( _def.DamageSections[i].Name, globalMaterial, StringComparison.OrdinalIgnoreCase ) )
					return i;
			}
		}

		for ( var i = 0; i < _def.Materials.Count; i++ )
		{
			if ( _def.Materials[i].DamageSection >= 0 && _def.Materials[i].DamageSection < _sections.Length )
				return _def.Materials[i].DamageSection;
		}

		return _def.IndirectDamageSection >= 0 && _def.IndirectDamageSection < _sections.Length
			? _def.IndirectDamageSection
			: (_def.DamageSections.Count > 0 ? 0 : -1);
	}

	void DamageSection( int index, float sectionFraction, bool areaOfEffect, bool specialDeath, List<DestructibleAction> actions )
	{
		var section = _def.DamageSections[index];
		ref var s = ref _sections[index];
		s.Health = MathF.Max( 0f, s.Health - sectionFraction );

		var responses = section.InstantResponses;
		for ( var r = 0; r < responses.Count; r++ )
		{
			if ( Fired( _sections[index], r ) || _sections[index].Pending == r )
				continue;

			var resp = responses[r];
			if ( s.Health > resp.DamageThreshold + 1e-5f )
				continue;
			if ( !MatchesContext( resp, areaOfEffect, specialDeath ) )
				continue;

			Trigger( index, r, specialDeath, actions );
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

		var hasEffect = !string.IsNullOrEmpty( response.TransitionEffect )
			|| !string.IsNullOrEmpty( response.SpecificTransitionEffect )
			|| !string.IsNullOrEmpty( response.TransitionDamageEffect );
		if ( hasEffect )
		{
			actions.Add( new DestructibleAction(
				DestructibleActionKind.Transition,
				response.TransitionEffect,
				response.SpecificTransitionEffect,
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

		if ( response.Flags.HasFlag( BarrelInstantResponseFlags.KillsObject ) )
			Kill( areaOfEffect: false, specialDeath, actions );

		if ( response.Flags.HasFlag( BarrelInstantResponseFlags.DestroysObject ) )
			RequestDestroy( specialDeath, actions );
	}

	void EmitRegionState( BarrelInstantResponse response, List<DestructibleAction> actions )
	{
		if ( string.IsNullOrEmpty( response.Region ) || response.NewState <= 0 )
			return;

		var current = GetRegionState( response.Region );
		if ( response.NewState <= current )
			return;

		_regionStates[response.Region] = response.NewState;

		var variantState = _def.VariantStates.FirstOrDefault( v =>
			string.Equals( v.Region, response.Region, StringComparison.OrdinalIgnoreCase )
			&& v.State == response.NewState );

		var loopingEffect = variantState?.LoopingEffect;
		if ( !string.IsNullOrEmpty( loopingEffect )
			&& string.Equals( loopingEffect, response.DelayEffect, StringComparison.OrdinalIgnoreCase ) )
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
			response.Region,
			response.NewState,
			variantState?.PermutationName ?? "" ) );
	}

	static bool Fired( in SectionState s, int r ) => r < 32 && (s.Fired & (1u << r)) != 0;

	static int Ticks( float seconds ) => (int)(seconds * TicksPerSecond + 0.5f);
}
