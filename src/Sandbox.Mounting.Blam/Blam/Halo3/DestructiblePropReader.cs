using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo3.TagData;
using Blam.Halo3.Tags;

namespace Blam.Halo3;

using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// Reads Halo 3 non-explosive destructible crate/scenery definitions (Last Resort bridge latches & glass,
// High Ground/Standoff/Ghost Town barricades, shutters, pallets, crates, traffic barriers) from a cache file.
// Explicitly skips models that qualify as explosive barrels (handled by ExplosiveBarrelReader).
public static class DestructiblePropReader
{
	const float RadToDeg = 180f / MathF.PI;
	static readonly TagClass CrateClass = new( "bloc" );
	static readonly TagClass SceneryClass = new( "scen" );
	static readonly TagClass DamageEffectClass = new( "jpt!" );

	static readonly string[] ExcludedPrefixes =
	[
		"objects\\giants\\",
		"objects\\vehicles\\",
		"objects\\characters\\",
		"objects\\weapons\\",
	];

	public static List<DestructiblePropDefinition> Read( CacheFile cache )
	{
		var results = new List<DestructiblePropDefinition>();
		var seenModels = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

		foreach ( var tag in cache.Tags )
		{
			if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) )
				continue;
			if ( tag.Class != CrateClass && tag.Class != SceneryClass )
				continue;
			if ( ExcludedPrefixes.Any( p => tag.Path.StartsWith( p, StringComparison.OrdinalIgnoreCase ) ) )
				continue;

			var obj = new ObjectTag( tag );
			if ( obj.Model is not { Address: not 0 } hlmt || string.IsNullOrEmpty( hlmt.Path ) )
				continue;

			var modelPath = NormalizePath( hlmt.Path );
			if ( seenModels.Contains( modelPath ) )
				continue;

			if ( TryReadModel( hlmt, modelPath ) is { } def )
			{
				seenModels.Add( modelPath );
				results.Add( def );
			}
		}

		return results;
	}

	// hlmt layout at Halo 3's offsets, which ModelOffsets moves per game (verified against Halo3MCC/hlmt.xml, ODST model_damage_info.h and MCC maps):
	// Variants +0x64 (0x30) -> Regions +0x14 (0x14) -> Permutations +0x8 (0x18) -> States +0xC (0x20: permutation 0x0, state 0x6, looping effect 0x8, marker 0x18)
	// Materials +0x7C (0x14: name 0x0, damage section 0x6, global material name 0xC)
	// New Damage Info +0x88 (0xA4: flags 0x0, indirect material 0x4, indirect section 0x8, max vitality 0xC, min stun 0x10, stun time 0x14, recharge fraction 0x1C, damage sections 0x68 (0x2C), health recharge velocity 0x88, damage constraints 0x98 (0x14))
	// Damage Section (0x2C: name 0x0, flags 0x4, vitality percentage 0x8, instant responses 0xC (0x88))
	// Instant Response (0x88: type 0x0, constraint damage type 0x2, constraint name 0x4, flags 0x8, threshold 0xC, generic effect 0x10, specific effect 0x20, damage effect 0x30, region 0x40, new state 0x44, region2 0x48, new state2 0x4C, effect marker 0x58, damage marker 0x5C, delay 0x60, delay effect 0x64, delay marker 0x74, skip fraction 0x7C)
	// Damage Constraint (0x14: physics constraint name 0x0, damage constraint name 0x4, group name 0x8, group probability scale 0xC)
	// Any object's damage info, such as a vehicle's, without the destructible prop filters.
	public static DestructiblePropDefinition ReadDamageInfo( TagEntry hlmt ) =>
		hlmt is { Address: not 0 } && !string.IsNullOrEmpty( hlmt.Path ) ? TryReadModel( hlmt, NormalizePath( hlmt.Path ), filter: false ) : null;

	static DestructiblePropDefinition TryReadModel( TagEntry hlmt, string modelPath, bool filter = true )
	{
		var hd = hlmt.Data;
		var at = hlmt.Cache.Game.Offsets.Model;
		if ( at.DamageInfo < 0 )
			return null;
		var dmgInfos = hd.Block( at.DamageInfo, 0xA4 );
		if ( dmgInfos.Count == 0 )
			return null;

		var di = dmgInfos[0];
		var maxVitality = di.F32( 0xC );
		if ( !(maxVitality > 0) )
			return null;

		var dmgFlags = di.U32( 0x0 );
		var indirectMaterial = di.StringId( 0x4 ) ?? "";
		var indirectSection = (int)di.I16( 0x8 );
		var minStunDamage = di.F32( 0x10 );
		var stunTime = di.F32( 0x14 );
		var rechargeFraction = di.F32( 0x1C );
		var healthRechargeVelocity = di.F32( 0x88 );
		var onlyDamagedByExplosives = (dmgFlags & (1u << 5)) != 0;
		var cannotDie = (dmgFlags & (1u << 7)) != 0;

		var damageEffects = new Dictionary<string, BarrelDamageEffect>( StringComparer.OrdinalIgnoreCase );
		var effects = new Dictionary<string, BarrelEffectMeta>( StringComparer.OrdinalIgnoreCase );

		var sections = new List<BarrelDamageSection>();
		var hasDestroyingResponse = false;
		var hasDamagingExplosion = false;
		var hasRegionStateTransition = false;
		var hasBreakEffect = false;
		var hasConstraintDamage = false;

		foreach ( var se in di.Block( 0x68, 0x2C ) )
		{
			var sName = se.StringId( 0x0 ) ?? "";
			var sFlags = (BarrelDamageSectionFlags)se.U32( 0x4 );
			var sVit = se.F32( 0x8 );

			var responses = new List<BarrelInstantResponse>();
			foreach ( var re in se.Block( 0xC, 0x88 ) )
			{
				var rType = re.I16( 0x0 );
				var rConstraintType = (DestructibleConstraintDamageType)re.U16( 0x2 );
				var rConstraintName = re.StringId( 0x4 ) ?? "";
				var rFlags = (BarrelInstantResponseFlags)re.U32( 0x8 );
				var rThresh = re.F32( 0xC );
				var rGenEff = re.Reference( 0x10 );
				var rSpecEff = re.Reference( 0x20 );
				var rDmg = re.Reference( 0x30 );
				var rRegion = re.StringId( 0x40 ) ?? "";
				var rState = re.I16( 0x44 );
				var rRegion2 = re.StringId( 0x48 ) ?? "";
				var rState2 = re.I16( 0x4C );
				var rEffMarker = re.StringId( 0x58 ) ?? "";
				var rDmgMarker = re.StringId( 0x5C ) ?? "";
				var rDelay = re.F32( 0x60 );
				var rDelayEff = re.Reference( 0x64 );
				var rDelayMarker = re.StringId( 0x74 ) ?? "";
				var rSkip = re.F32( 0x7C );

				if ( rFlags.HasFlag( BarrelInstantResponseFlags.DestroysObject ) )
					hasDestroyingResponse = true;
				if ( (!string.IsNullOrEmpty( rRegion ) && rState > 0) || (!string.IsNullOrEmpty( rRegion2 ) && rState2 > 0) )
					hasRegionStateTransition = true;
				if ( rConstraintType != DestructibleConstraintDamageType.None && !string.IsNullOrEmpty( rConstraintName ) )
					hasConstraintDamage = true;

				string genEffPath = null;
				if ( EffectTag.IsEffect( rGenEff ) && !string.IsNullOrEmpty( rGenEff.Path ) )
				{
					genEffPath = NormalizePath( rGenEff.Path );
					hasBreakEffect = true;
					if ( !effects.ContainsKey( genEffPath ) )
						effects[genEffPath] = ReadEffectMeta( rGenEff, genEffPath );
				}

				string specEffPath = null;
				if ( EffectTag.IsEffect( rSpecEff ) && !string.IsNullOrEmpty( rSpecEff.Path ) )
				{
					specEffPath = NormalizePath( rSpecEff.Path );
					hasBreakEffect = true;
					if ( !effects.ContainsKey( specEffPath ) )
						effects[specEffPath] = ReadEffectMeta( rSpecEff, specEffPath );
				}

				string delayEffPath = null;
				if ( EffectTag.IsEffect( rDelayEff ) && !string.IsNullOrEmpty( rDelayEff.Path ) )
				{
					delayEffPath = NormalizePath( rDelayEff.Path );
					hasBreakEffect = true;
					if ( !effects.ContainsKey( delayEffPath ) )
						effects[delayEffPath] = ReadEffectMeta( rDelayEff, delayEffPath );
				}

				string dmgPath = null;
				if ( rDmg is { Address: not 0 } && rDmg.Class == DamageEffectClass && !string.IsNullOrEmpty( rDmg.Path ) )
				{
					dmgPath = NormalizePath( rDmg.Path );
					if ( !damageEffects.TryGetValue( dmgPath, out var jpt ) )
						damageEffects[dmgPath] = jpt = ReadDamageEffect( rDmg, dmgPath );
					if ( jpt.DamageUpperBoundMax > 0 && jpt.CutoffRadius > 0 )
						hasDamagingExplosion = true;
				}

				responses.Add( new BarrelInstantResponse(
					rType, rFlags, rThresh, genEffPath, specEffPath, dmgPath, rRegion, rState,
					rEffMarker, rDmgMarker, rDelay, delayEffPath, rDelayMarker, rSkip,
					rConstraintType, rConstraintName, rRegion2, rState2 ) );
			}

			sections.Add( new BarrelDamageSection( sName, sFlags, sVit, responses ) );
		}

		// Exclude explosive barrels (already handled by ExplosiveBarrelReader / ExplosiveBarrelCatalog).
		if ( filter && hasDestroyingResponse && hasDamagingExplosion )
			return null;

		// Require at least one observable destructible behavior (destroys object, transitions a region state, damages a constraint, or plays a break/shatter effect).
		if ( filter && !hasDestroyingResponse && !hasRegionStateTransition && !hasBreakEffect && !hasConstraintDamage )
			return null;

		var materials = new List<BarrelMaterial>();
		foreach ( var m in hd.Block( at.Materials, 0x14 ) )
			materials.Add( new BarrelMaterial( m.StringId( 0x0 ) ?? "", m.StringId( 0xC ) ?? "", m.I16( 0x6 ) ) );

		var damageConstraints = new List<DestructibleDamageConstraint>();
		foreach ( var dc in di.Block( 0x98, 0x14 ) )
		{
			var phmoName = dc.StringId( 0x0 ) ?? "";
			var dmgName = dc.StringId( 0x4 ) ?? "";
			var grpName = dc.StringId( 0x8 ) ?? "";
			var weight = dc.F32( 0xC );
			if ( !string.IsNullOrEmpty( phmoName ) )
				damageConstraints.Add( new DestructibleDamageConstraint( phmoName, dmgName, grpName, weight ) );
		}

		List<DestructiblePhysicsConstraint> physicsConstraints = null;
		Dictionary<string, IReadOnlyList<string>> regionExclusiveBones = null;
		if ( hasConstraintDamage || damageConstraints.Count > 0 || hasRegionStateTransition )
			ReadPhysicsConstraintsAndRegions( hlmt, out physicsConstraints, out regionExclusiveBones );

		var variantStates = ReadVariantStates( hd, at, effects );

		return new DestructiblePropDefinition(
			hlmt.Cache.Game.Ident,
			modelPath,
			maxVitality,
			indirectSection,
			indirectMaterial,
			minStunDamage,
			stunTime,
			rechargeFraction,
			healthRechargeVelocity,
			cannotDie,
			onlyDamagedByExplosives,
			materials,
			sections,
			variantStates,
			damageEffects,
			effects,
			damageConstraints.Count > 0 ? damageConstraints : null,
			physicsConstraints,
			regionExclusiveBones );
	}

	static void ReadPhysicsConstraintsAndRegions(
		TagEntry hlmtTag,
		out List<DestructiblePhysicsConstraint> physicsConstraints,
		out Dictionary<string, IReadOnlyList<string>> regionExclusiveBones )
	{
		physicsConstraints = null;
		regionExclusiveBones = null;

		var modelTag = new ModelTag( hlmtTag );
		if ( modelTag.PhysicsModel is not { Address: not 0 } phmoTag || PhysicsModelTag.For( phmoTag ) is not { } phmo )
			return;

		var render = modelTag.RenderModel is { Address: not 0 } rmTag ? new RenderModelTag( rmTag ) : null;
		var plan = PhysicsModelPlan.For( phmo, render );
		if ( plan is null || plan.Bodies.Count == 0 )
			return;

		if ( plan.Joints.Count > 0 )
		{
			var list = new List<DestructiblePhysicsConstraint>( plan.Joints.Count );
			var bodyJointIdx = 0;
			foreach ( var joint in plan.Joints )
			{
				var supported = joint.Kind switch
				{
					PhysicsModelConstraintKind.Hinge => (DestructiblePhysicsJointKind?)DestructiblePhysicsJointKind.Hinge,
					PhysicsModelConstraintKind.LimitedHinge => DestructiblePhysicsJointKind.LimitedHinge,
					PhysicsModelConstraintKind.Ragdoll => DestructiblePhysicsJointKind.Ragdoll,
					PhysicsModelConstraintKind.BallAndSocket => DestructiblePhysicsJointKind.BallAndSocket,
					_ => null,
				};
				if ( supported is not { } kind )
					continue;

				var boneA = joint.BodyA >= 0 && joint.BodyA < plan.Bodies.Count ? plan.Bodies[joint.BodyA].Node : null;
				var isWorld = joint.BodyB < 0;
				var boneB = !isWorld && joint.BodyB < plan.Bodies.Count ? plan.Bodies[joint.BodyB].Node : null;
				var idx = isWorld ? -1 : bodyJointIdx++;
				var swing = kind == DestructiblePhysicsJointKind.Ragdoll
					? MathF.Max( MathF.Abs( joint.Cone.X ), MathF.Abs( joint.Cone.Y ) )
					: 0f;

				Vector3 worldFramePos = default;
				Quaternion worldFrameRot = Quaternion.Identity;
				Vector3 worldAnchorPos = default;
				Quaternion worldAnchorRot = Quaternion.Identity;
				if ( isWorld && joint.BodyA >= 0 && joint.BodyA < plan.Bodies.Count )
				{
					var body = plan.Bodies[joint.BodyA];
					worldFramePos = body.BindPosition + Vector3.Transform( joint.PositionA, body.BindRotation );
					worldFrameRot = Quaternion.Normalize( Quaternion.Concatenate( joint.RotationA, body.BindRotation ) );
					worldAnchorPos = joint.PositionB;
					worldAnchorRot = joint.RotationB;
				}

				list.Add( new DestructiblePhysicsConstraint(
					joint.Name ?? "",
					kind,
					idx,
					boneA ?? "",
					boneB,
					joint.Rigid,
					joint.Limit.X,
					joint.Limit.Y,
					swing,
					joint.Friction,
					worldFramePos,
					worldFrameRot,
					worldAnchorPos,
					worldAnchorRot ) );
			}

			if ( list.Count > 0 )
				physicsConstraints = list;
		}

		// Map each phmo rigid body index to the phmo region names whose first permutation owns it.
		var reader = PhysicsTagReader.FromTag( phmoTag.Data );
		var phmoRegions = reader.Block( reader.Offsets.Move( PhysicsModelPlan.RegionsBlockOffset ), PhysicsModelPlan.RegionSize );
		if ( phmoRegions.Count > 0 )
		{
			var regionsOfRb = new Dictionary<int, HashSet<string>>();
			foreach ( var reg in phmoRegions )
			{
				var rName = reg.StringId( 0x0 ) ?? "";
				if ( string.IsNullOrEmpty( rName ) )
					continue;

				var perms = reg.Block( 0x04, PhysicsModelPlan.PermutationSize );
				if ( perms.Count == 0 )
					continue;

				foreach ( var entry in perms[0].Block( 0x04, 0x02 ) )
				{
					int rbIdx = entry.I16( 0 );
					if ( !regionsOfRb.TryGetValue( rbIdx, out var set ) )
						regionsOfRb[rbIdx] = set = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
					set.Add( rName );
				}
			}

			var byRegion = new Dictionary<string, List<string>>( StringComparer.OrdinalIgnoreCase );
			foreach ( var body in plan.Bodies )
			{
				if ( string.IsNullOrEmpty( body.Node ) || body.RigidBodies.Count == 0 )
					continue;

				HashSet<string> bodyRegions = null;
				foreach ( var rbIdx in body.RigidBodies )
				{
					if ( !regionsOfRb.TryGetValue( rbIdx, out var set ) )
						continue;
					bodyRegions ??= new HashSet<string>( StringComparer.OrdinalIgnoreCase );
					bodyRegions.UnionWith( set );
				}

				if ( bodyRegions is { Count: 1 } )
				{
					var soleRegion = bodyRegions.First();
					if ( !byRegion.TryGetValue( soleRegion, out var list ) )
						byRegion[soleRegion] = list = new List<string>();
					if ( !list.Contains( body.Node, StringComparer.OrdinalIgnoreCase ) )
						list.Add( body.Node );
				}
			}

			if ( byRegion.Count > 0 )
				regionExclusiveBones = byRegion.ToDictionary( kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value, StringComparer.OrdinalIgnoreCase );
		}
	}

	static List<DestructibleVariantState> ReadVariantStates( TagView hd, ModelOffsets at, Dictionary<string, BarrelEffectMeta> effects )
	{
		var byKey = new Dictionary<(string Region, int State), DestructibleVariantState>();
		var order = new List<(string Region, int State)>();

		foreach ( var v in hd.Block( at.Variants, at.VariantSize ) )
		{
			foreach ( var r in v.Block( at.VariantRegions, at.RegionSize ) )
			{
				var rName = r.StringId( 0x0 ) ?? "";
				if ( string.IsNullOrEmpty( rName ) )
					continue;

				foreach ( var p in r.Block( 0x8, at.PermutationSize ) )
				{
					foreach ( var s in p.Block( 0xC, at.PermutationStateSize ) )
					{
						var state = s.I16( 0x6 );
						if ( state <= 0 )
							continue;

						var permName = s.StringId( 0x0 ) ?? "";
						var loopEff = s.Reference( 0x8 );
						string loopPath = null;
						if ( EffectTag.IsEffect( loopEff ) && !string.IsNullOrEmpty( loopEff.Path ) )
						{
							loopPath = NormalizePath( loopEff.Path );
							if ( !effects.ContainsKey( loopPath ) )
								effects[loopPath] = ReadEffectMeta( loopEff, loopPath );
						}

						if ( string.IsNullOrEmpty( permName ) && string.IsNullOrEmpty( loopPath ) )
							continue;

						var marker = s.StringId( 0x18 ) ?? "";
						var key = (rName.ToLowerInvariant(), (int)state);

						if ( !byKey.TryGetValue( key, out var existing ) )
						{
							byKey[key] = new DestructibleVariantState( rName, state, permName, loopPath, marker );
							order.Add( key );
						}
						else
						{
							var mergedPerm = !string.IsNullOrEmpty( existing.PermutationName ) ? existing.PermutationName : permName;
							var mergedLoop = !string.IsNullOrEmpty( existing.LoopingEffect ) ? existing.LoopingEffect : loopPath;
							var mergedMarker = !string.IsNullOrEmpty( existing.Marker ) ? existing.Marker : marker;
							byKey[key] = existing with { PermutationName = mergedPerm, LoopingEffect = mergedLoop, Marker = mergedMarker };
						}
					}
				}
			}
		}

		var list = new List<DestructibleVariantState>( order.Count );
		foreach ( var key in order )
			list.Add( byKey[key] );
		return list;
	}

	static BarrelDamageEffect ReadDamageEffect( TagEntry tag, string path )
	{
		var d = tag.Data;
		var l = tag.Cache.Layouts.DamageEffect;

		var radius = d.Vec2( l.Offset( "radius" ) );
		var flags = d.U32( l.Offset( "effect flags" ) );
		var lower = d.F32( l.Offset( "damage lower bound" ) );
		var upper = d.Vec2( l.Offset( "damage upper bound" ) );
		var accel = d.F32( l.Offset( "instantaneous acceleration" ) );
		var shakeRadius = d.F32( l.Offset( "shake radius" ) );

		var impulseDur = d.F32( l.Offset( "temporary camera impulse duration" ) );
		var impulseFade = EnumName( TagLayouts.Options.TransitionFunction, d.I16( l.Offset( "temporary camera impulse fade function" ) ) );
		var impulseRot = d.F32( l.Offset( "temporary camera impulse rotation" ) ) * RadToDeg;
		var impulsePush = d.F32( l.Offset( "temporary camera impulse pushback" ) );
		var impulseJitter = d.Vec2( l.Offset( "temporary camera impulse jitter" ) );

		var shakeDur = d.F32( l.Offset( "camera shaking duration" ) );
		var shakeFalloff = EnumName( TagLayouts.Options.TransitionFunction, d.I16( l.Offset( "camera shaking falloff function" ) ) );
		var shakeTrans = d.F32( l.Offset( "camera shaking random translation" ) );
		var shakeRot = d.F32( l.Offset( "camera shaking random rotation" ) ) * RadToDeg;
		var shakeWobble = EnumName( TagLayouts.Options.WaveFunction, d.I16( l.Offset( "camera shaking wobble function" ) ) );
		var shakePeriod = d.F32( l.Offset( "camera shaking wobble function period" ) );
		var shakeWeight = d.F32( l.Offset( "camera shaking wobble weight" ) );

		var sound = d.Reference( l.Offset( "sound" ) );
		var soundPath = sound is { Address: not 0 } && !string.IsNullOrEmpty( sound.Path ) ? NormalizePath( sound.Path ) : null;

		return new BarrelDamageEffect(
			path,
			radius.X,
			radius.Y > 0 ? radius.Y : radius.X,
			(flags & 1u) != 0,
			lower,
			upper.X,
			MathF.Max( upper.X, upper.Y ),
			accel,
			shakeRadius,
			shakeDur,
			shakeFalloff,
			shakeTrans,
			shakeRot,
			shakeWobble,
			shakePeriod,
			shakeWeight,
			impulseDur,
			impulseFade,
			impulseRot,
			impulsePush,
			impulseJitter.X,
			impulseJitter.Y,
			soundPath );
	}

	static BarrelEffectMeta ReadEffectMeta( TagEntry tag, string path )
	{
		var eff = new EffectTag( tag );
		var loopingSound = eff.LoopingSound is { Address: not 0 } && !string.IsNullOrEmpty( eff.LoopingSound.Path )
			? NormalizePath( eff.LoopingSound.Path )
			: null;

		var debris = new List<BarrelDebrisPart>();
		var accelerations = new List<BarrelAcceleration>();
		var parallel = (eff.Flags & 0x2) != 0;
		var cursor = 0f;

		foreach ( var ev in eff.Events )
		{
			if ( ev.Disabled )
				continue;

			var delay = parallel ? ev.Delay.X : cursor + ev.Delay.X;
			var duration = MathF.Max( ev.Duration.X, 1f / 30f );
			if ( !parallel )
				cursor = delay + duration;

			foreach ( var part in ev.Parts )
			{
				if ( part.Type is null || !ObjectTag.IsObject( part.Type ) )
					continue;

				var obj = new ObjectTag( part.Type );
				if ( obj.Model is not { Address: not 0 } fragHlmt || string.IsNullOrEmpty( fragHlmt.Path ) )
					continue;

				var loc = part.Location >= 0 && part.Location < eff.Locations.Count ? eff.Locations[part.Location] : "";
				debris.Add( new BarrelDebrisPart(
					NormalizePath( fragHlmt.Path ),
					loc,
					part.VelocityBounds.X,
					part.VelocityBounds.Y,
					part.VelocityConeAngle,
					part.AngularVelocityBounds.X,
					part.AngularVelocityBounds.Y ) );
			}

			foreach ( var ac in ev.Accelerations )
			{
				if ( MathF.Abs( ac.Acceleration ) < 1e-5f )
					continue;

				var loc = ac.Location >= 0 && ac.Location < eff.Locations.Count ? eff.Locations[ac.Location] : "";
				accelerations.Add( new BarrelAcceleration( loc, delay, duration, ac.Acceleration, ac.InnerConeAngle, ac.OuterConeAngle ) );
			}
		}

		return new BarrelEffectMeta( path, loopingSound, debris, accelerations );
	}

	static string EnumName( string[] options, int value ) =>
		value >= 0 && value < options.Length ? options[value] : options[0];

	static string NormalizePath( string path ) => path.Replace( '\\', '/' );
}
