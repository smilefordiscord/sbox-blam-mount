using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam;

// Engine-free definition of an explosive Halo 2 or Halo 3 object (fusion coil, plasma battery, propane tank, gas container, power core, explosive barrel), read straight from its hlmt, jpt! and effe tags.
public sealed record ExplosiveBarrelDefinition(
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
	IReadOnlyList<BarrelMaterial> Materials,
	IReadOnlyList<BarrelDamageSection> DamageSections,
	IReadOnlyList<BarrelVariantState> VariantStates,
	IReadOnlyDictionary<string, BarrelDamageEffect> DamageEffects,
	IReadOnlyDictionary<string, BarrelEffectMeta> Effects );

public sealed record BarrelMaterial( string Name, string GlobalMaterial, int DamageSection );

[Flags]
public enum BarrelDamageSectionFlags : uint
{
	None = 0,
	AbsorbsBodyDamage = 1u << 0,
	TakesFullDamageWhenObjectDies = 1u << 1,
	TakesFullDamageWhenObjectDestroyed = 1u << 3,
	Headshotable = 1u << 7,
	IgnoresShields = 1u << 8,
}

public sealed record BarrelDamageSection(
	string Name,
	BarrelDamageSectionFlags Flags,
	float VitalityPercentage,
	IReadOnlyList<BarrelInstantResponse> InstantResponses,
	IReadOnlyList<BarrelDamageTransfer> Transfers = null );

// Reach: where a section or response damage transfer routes its damage.
public enum BarrelDamageTransferTarget
{
	Section = 0,
	Parent = 1,
	Children = 2,
}

// Reach: how a damage transfer computes the amount it sends (0 percent of hit, 1 fixed points, 2 health ceiling).
public enum BarrelDamageTransferFunction
{
	Percent = 0,
	Points = 1,
	Ceiling = 2,
}

// Reach: a share of the damage a section takes that another section, parent or child takes too (Amount 1 = all of it).
public sealed record BarrelDamageTransfer(
	int Section,
	float Amount,
	bool Direct,
	bool AreaOfEffect,
	BarrelDamageTransferTarget Target = BarrelDamageTransferTarget.Section,
	BarrelDamageTransferFunction Function = BarrelDamageTransferFunction.Percent );

// Reach: a section a response caps at a health fraction.
public sealed record BarrelSectionCeiling( int Section, float Health );

// A region a response moves to a damage state.
public sealed record BarrelRegionTransition( string Region, int NewState );

[Flags]
public enum BarrelInstantResponseFlags : uint
{
	None = 0,
	KillsObject = 1u << 0,
	DestroysObject = 1u << 7,
	CausesDetonation = 1u << 17,
	ForceUnattachedEffects = 1u << 20,
	OnlyOnSpecialDeath = 1u << 23,
	OnlyNotOnSpecialDeath = 1u << 24,
	SkipSoundsOnGenericEffect = 1u << 27,
}

// Halo 2 / Halo 3 hlmt instant response constraint damage type (TagLayouts.ModelInstantResponse).
public enum DestructibleConstraintDamageType
{
	None = 0,
	DestroyOneOfGroup = 1,
	DestroyEntireGroup = 2,
	LoosenOneOfGroup = 3,
	LoosenEntireGroup = 4,
}

// One instant response of a damage section: Halo 2 uses TransitionEffect; Halo 3 uses GenericTransitionEffect and SpecificTransitionEffect.
// Reach adds a looping effect, more region transitions, seat ejection, section ceilings and skipping effects when the previous response fired in the same hit.
public sealed record BarrelInstantResponse(
	int ResponseType,
	BarrelInstantResponseFlags Flags,
	float DamageThreshold,
	string TransitionEffect,
	string SpecificTransitionEffect,
	string TransitionDamageEffect,
	string Region,
	int NewState,
	string EffectMarker,
	string DamageEffectMarker,
	float ResponseDelay,
	string DelayEffect,
	string DelayEffectMarker,
	float SkipFraction,
	DestructibleConstraintDamageType ConstraintDamageType = DestructibleConstraintDamageType.None,
	string ConstraintName = null,
	string SecondaryRegion = null,
	int SecondaryNewState = 0,
	string LoopingEffect = null,
	IReadOnlyList<BarrelRegionTransition> MoreRegions = null,
	IReadOnlyList<string> EjectedSeats = null,
	IReadOnlyList<BarrelSectionCeiling> Ceilings = null,
	bool SkipsEffectsAfterPrevious = false,
	IReadOnlyList<BarrelDamageTransfer> ExternalTransfers = null );

// A region's damaged state looping effect from hlmt variants (e.g. Halo 2 fusion_coil_major, battery_damage_perm).
public sealed record BarrelVariantState( string Region, int State, string LoopingEffect, string Marker );

// Damage effect (jpt!) parameters used when an explosive barrel detonates.
public sealed record BarrelDamageEffect(
	string Path,
	float FalloffRadius,
	float CutoffRadius,
	bool DontScaleByDistance,
	float DamageLowerBound,
	float DamageUpperBoundMin,
	float DamageUpperBoundMax,
	float InstantaneousAcceleration,
	float ShakeRadius,
	float CameraShakingDuration,
	string CameraShakingFalloffFunction,
	float CameraShakingRandomTranslation,
	float CameraShakingRandomRotation,
	string CameraShakingWobbleFunction,
	float CameraShakingWobblePeriod,
	float CameraShakingWobbleWeight,
	float TemporaryCameraImpulseDuration,
	string TemporaryCameraImpulseFadeFunction,
	float TemporaryCameraImpulseRotation,
	float TemporaryCameraImpulsePushback,
	float TemporaryCameraImpulseJitterMin,
	float TemporaryCameraImpulseJitterMax,
	string Sound );

// Extra metadata from an effe tag referenced by a barrel: flying debris blocks, rocket-venting accelerations, and looping sound.
public sealed record BarrelEffectMeta(
	string Path,
	string LoopingSound,
	IReadOnlyList<BarrelDebrisPart> Debris,
	IReadOnlyList<BarrelAcceleration> Accelerations );

public sealed record BarrelDebrisPart(
	string ModelPath,
	string Location,
	float VelocityMin,
	float VelocityMax,
	float ConeAngle,
	float AngularVelocityMin,
	float AngularVelocityMax );

// An effect event's acceleration (e.g. Halo 3 propane_tank venting_gas rocket thrusts at fx_vent).
public sealed record BarrelAcceleration(
	string Location,
	float Delay,
	float Duration,
	float Acceleration,
	float InnerConeAngle,
	float OuterConeAngle );

// What ExplosiveBarrelState asks its host to play on a tick or hit.
public enum BarrelActionKind
{
	// One-shot explosion/transition effect(s) and optional area damage.
	Transition,
	// Timed delay effect (plays while a delayed response counts down).
	DelayEffect,
	// Region damage state looping effect (plays until the barrel is destroyed or changes state).
	StateEffect,
}

public readonly record struct BarrelAction(
	BarrelActionKind Kind,
	string GenericEffect,
	string SpecificEffect,
	bool SkipGenericSounds,
	string EffectMarker,
	string DamageEffect,
	string DamageMarker,
	string Region,
	int NewState );

// Pure Halo 2 / Halo 3 explosive barrel damage state machine (30 Hz ticks), shared by runtime and headless tests.
public sealed class ExplosiveBarrelState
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

	readonly ExplosiveBarrelDefinition _def;
	readonly SectionState[] _sections;
	readonly Func<float> _nextRandom;
	float _body = 1f;
	int _bodyStunTicks;
	bool _destroying;

	public ExplosiveBarrelDefinition Definition => _def;
	public bool Dead { get; private set; }
	public bool Destroyed { get; private set; }
	public float BodyHealth => _body;

	public ExplosiveBarrelState( ExplosiveBarrelDefinition definition, Func<float> nextRandom = null )
	{
		_def = definition ?? throw new ArgumentNullException( nameof( definition ) );
		_nextRandom = nextRandom ?? (() => 0.5f);
		_sections = new SectionState[definition.DamageSections.Count];
		for ( var i = 0; i < _sections.Length; i++ )
			_sections[i] = new SectionState { Health = 1f, Pending = -1 };
	}

	// Applies Halo damage points. Direct hits strike the first material's section (or matching global material); area damage strikes the indirect section.
	// specialDeath is true for explosive / high-energy kills (triggers Halo 3's "only on special death" responses like propane_tank instant detonation).
	public void ApplyDamage( float damagePoints, bool areaOfEffect, bool specialDeath, List<BarrelAction> actions, string globalMaterial = null )
	{
		if ( Destroyed || !(damagePoints > 0) || !(_def.MaximumVitality > 0) )
			return;

		var fraction = damagePoints / _def.MaximumVitality;
		var sectionIndex = ResolveSection( areaOfEffect, globalMaterial );
		if ( sectionIndex >= 0 && sectionIndex < _sections.Length )
		{
			var section = _def.DamageSections[sectionIndex];
			if ( section.VitalityPercentage > 0 )
			{
				// If this section already has a pending delayed response and takes another full threshold of damage (or an explosion), prematurely fire it (Halo 3 propane_tank / battery).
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
	public void Tick( List<BarrelAction> actions )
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
			return _def.IndirectDamageSection;

		if ( !string.IsNullOrEmpty( globalMaterial ) )
		{
			for ( var i = 0; i < _def.Materials.Count; i++ )
			{
				if ( string.Equals( _def.Materials[i].GlobalMaterial, globalMaterial, StringComparison.OrdinalIgnoreCase )
					&& _def.Materials[i].DamageSection >= 0 )
					return _def.Materials[i].DamageSection;
			}
		}

		for ( var i = 0; i < _def.Materials.Count; i++ )
		{
			if ( _def.Materials[i].DamageSection >= 0 )
				return _def.Materials[i].DamageSection;
		}

		return _def.IndirectDamageSection >= 0 ? _def.IndirectDamageSection : (_def.DamageSections.Count > 0 ? 0 : -1);
	}

	void DamageSection( int index, float sectionFraction, bool areaOfEffect, bool specialDeath, List<BarrelAction> actions )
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

	void Kill( bool areaOfEffect, bool specialDeath, List<BarrelAction> actions )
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

	void RequestDestroy( bool specialDeath, List<BarrelAction> actions )
	{
		if ( Destroyed || _destroying )
		{
			Destroyed = true;
			return;
		}

		_destroying = true;

		// Halo 3 battery's 5s fuse sets "destroys object" on sec[0] without its own explosion; sec[1] has "takes full damage when object destroyed" and supplies the explosion.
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

		// If a "takes full damage when object destroyed" section just scheduled its own short detonation (e.g. H3 battery 0.1s), let that detonation finish and destroy the object.
		if ( scheduledDelayed && !Destroyed )
		{
			_destroying = false;
			return;
		}

		Destroyed = true;
	}

	void FireZeroResponses( int index, bool areaOfEffect, bool specialDeath, bool immediate, List<BarrelAction> actions )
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

	void Trigger( int index, int r, bool specialDeath, List<BarrelAction> actions )
	{
		var response = _def.DamageSections[index].InstantResponses[r];
		ref var s = ref _sections[index];
		if ( response.SkipFraction > 0 && response.SkipFraction > _nextRandom() )
		{
			s.Fired |= 1u << r;
			return;
		}

		if ( response.ResponseDelay <= 0 )
		{
			Execute( index, r, specialDeath, actions );
			return;
		}

		// Preempt an earlier waiting response on the same section; never reset the timer for the same response.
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
			actions.Add( new BarrelAction(
				BarrelActionKind.DelayEffect,
				response.DelayEffect,
				null,
				SkipGenericSounds: false,
				response.DelayEffectMarker,
				null,
				null,
				response.Region,
				response.NewState ) );
		}

		// Apply any damaged region state immediately when the delayed response starts (e.g. Halo 2 battery entering major damage while its 5s fuse burns).
		EmitRegionState( response, actions );
	}

	void Execute( int index, int r, bool specialDeath, List<BarrelAction> actions )
	{
		var response = _def.DamageSections[index].InstantResponses[r];
		_sections[index].Fired |= 1u << r;

		var hasEffect = !string.IsNullOrEmpty( response.TransitionEffect )
			|| !string.IsNullOrEmpty( response.SpecificTransitionEffect )
			|| !string.IsNullOrEmpty( response.TransitionDamageEffect );
		if ( hasEffect )
		{
			actions.Add( new BarrelAction(
				BarrelActionKind.Transition,
				response.TransitionEffect,
				response.SpecificTransitionEffect,
				response.Flags.HasFlag( BarrelInstantResponseFlags.SkipSoundsOnGenericEffect ),
				response.EffectMarker,
				response.TransitionDamageEffect,
				response.DamageEffectMarker,
				response.Region,
				response.NewState ) );
		}

		if ( response.ResponseDelay <= 0 )
			EmitRegionState( response, actions );

		if ( response.Flags.HasFlag( BarrelInstantResponseFlags.KillsObject ) )
			Kill( areaOfEffect: false, specialDeath, actions );

		if ( response.Flags.HasFlag( BarrelInstantResponseFlags.DestroysObject ) )
			RequestDestroy( specialDeath, actions );
	}

	void EmitRegionState( BarrelInstantResponse response, List<BarrelAction> actions )
	{
		if ( string.IsNullOrEmpty( response.Region ) || response.NewState <= 0 )
			return;

		var state = _def.VariantStates.FirstOrDefault( v =>
			string.Equals( v.Region, response.Region, StringComparison.OrdinalIgnoreCase )
			&& v.State == response.NewState
			&& !string.IsNullOrEmpty( v.LoopingEffect ) );
		if ( state is null )
			return;

		// Avoid duplicating the same effect if the delayed response already played it as its DelayEffect.
		if ( string.Equals( state.LoopingEffect, response.DelayEffect, StringComparison.OrdinalIgnoreCase ) )
			return;

		actions.Add( new BarrelAction(
			BarrelActionKind.StateEffect,
			state.LoopingEffect,
			null,
			SkipGenericSounds: false,
			state.Marker,
			null,
			null,
			response.Region,
			response.NewState ) );
	}

	static bool Fired( in SectionState s, int r ) => r < 32 && (s.Fired & (1u << r)) != 0;

	static int Ticks( float seconds ) => (int)(seconds * TicksPerSecond + 0.5f);
}

// Normalizes a mounted or scene-built model name back to (gameIdent, hlmtTagPath) with forward slashes and no suffixes.
public static class ExplosiveBarrelPaths
{
	public static bool TryParseModelName( string modelName, out string gameIdent, out string hlmtPath )
	{
		gameIdent = null;
		hlmtPath = null;
		if ( string.IsNullOrEmpty( modelName ) )
			return false;

		var s = modelName.Replace( '\\', '/' );
		if ( s.StartsWith( "mount://", StringComparison.OrdinalIgnoreCase ) )
			s = s["mount://".Length..];

		var slash = s.IndexOf( '/' );
		if ( slash <= 0 || slash >= s.Length - 1 )
			return false;

		var ident = s[..slash].ToLowerInvariant();
		if ( ident != "halo2" && !Blam.Gen3.Gen3Game.IsGen3( ident ) )
			return false;

		var path = s[(slash + 1)..];
		if ( path.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) )
			path = path[..^".vmdl".Length];

		// Strip per-object suffixes created by Halo2/ScenarioObjectsBuilder.ObjectModels: _rc<8 hex> or _baked_<16 hex>.
		path = StripHexSuffix( path, "_rc", 8 );
		path = StripHexSuffix( path, "_baked_", 16 );

		// Strip Halo 2's crate/biped physics model suffix.
		if ( ident == "halo2" && path.EndsWith( "_physics", StringComparison.OrdinalIgnoreCase ) )
			path = path[..^"_physics".Length];

		if ( path.Length == 0 )
			return false;

		gameIdent = ident;
		hlmtPath = path;
		return true;
	}

	static string StripHexSuffix( string path, string marker, int hexDigits )
	{
		var length = marker.Length + hexDigits;
		if ( path.Length <= length )
			return path;

		var start = path.Length - length;
		if ( !path.AsSpan( start, marker.Length ).Equals( marker, StringComparison.OrdinalIgnoreCase ) )
			return path;

		for ( var i = start + marker.Length; i < path.Length; i++ )
		{
			var c = path[i];
			if ( !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')) )
				return path;
		}

		return path[..start];
	}
}
