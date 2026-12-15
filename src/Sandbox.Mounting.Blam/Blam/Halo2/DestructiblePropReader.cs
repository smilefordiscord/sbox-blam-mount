using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo2.TagData;
using Blam.Halo2.Tags;

namespace Blam.Halo2;

using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// Reads Halo 2 non-explosive destructible crate/scenery definitions (Zanzibar bridge latches & glass panels,
// Turf/Burial Mounds barricades, shutters, crates, wooden pallets, glass shields) from a cache file.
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
			if ( obj.Model is not { Address: not 0 } hlmt || hlmt.Class != ModelTag.Class || string.IsNullOrEmpty( hlmt.Path ) )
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

	// Any object's damage info, such as a vehicle's, without the destructible prop filters.
	public static DestructiblePropDefinition ReadDamageInfo( TagEntry hlmt ) =>
		hlmt is { Address: not 0 } && !string.IsNullOrEmpty( hlmt.Path ) ? TryReadModel( hlmt, NormalizePath( hlmt.Path ), filter: false ) : null;

	static DestructiblePropDefinition TryReadModel( TagEntry hlmt, string modelPath, bool filter = true )
	{
		var cache = hlmt.Cache;
		var data = cache.TagData;
		var a = hlmt.Address;
		var ml = TagLayouts.Model;

		var dmgBlock = ml.Field( "new damage info" );
		var dmgElem = data.Elements( a + (uint)dmgBlock.Offset, dmgBlock.Struct.Size ).FirstOrDefault();
		if ( dmgElem == 0 )
			return null;

		var dl = dmgBlock.Struct;
		var maxVitality = data.F32( dmgElem + (uint)dl.Offset( "maximum vitality" ) );
		if ( !(maxVitality > 0) )
			return null;

		var dmgFlags = data.U32( dmgElem + (uint)dl.Offset( "flags" ) );
		var indirectMaterial = cache.GetString( data.U32( dmgElem + (uint)dl.Offset( "global indirect material name" ) ) ) ?? "";
		var indirectSection = (int)data.I16( dmgElem + (uint)dl.Offset( "indirect damage section" ) );
		var minStunDamage = data.F32( dmgElem + (uint)dl.Offset( "minimum stun damage" ) );
		var stunTime = data.F32( dmgElem + (uint)dl.Offset( "stun time" ) );
		var rechargeFraction = data.F32( dmgElem + (uint)dl.Offset( "recharge fraction" ) );
		var healthRechargeVelocity = data.F32( dmgElem + (uint)dl.Offset( "health recharge velocity" ) );
		var onlyDamagedByExplosives = (dmgFlags & (1u << 5)) != 0;
		var cannotDie = (dmgFlags & (1u << 7)) != 0;

		var damageEffects = new Dictionary<string, BarrelDamageEffect>( StringComparer.OrdinalIgnoreCase );
		var effects = new Dictionary<string, BarrelEffectMeta>( StringComparer.OrdinalIgnoreCase );

		var secBlock = dl.Field( "damage sections" );
		var sl = secBlock.Struct;
		var respBlock = sl.Field( "instant responses" );
		var rl = respBlock.Struct;

		var sections = new List<BarrelDamageSection>();
		var hasDestroyingResponse = false;
		var hasDamagingExplosion = false;
		var hasRegionStateTransition = false;
		var hasBreakEffect = false;
		var hasConstraintDamage = false;

		foreach ( var se in data.Elements( dmgElem + (uint)secBlock.Offset, sl.Size ) )
		{
			var sName = cache.GetString( data.U32( se + (uint)sl.Offset( "name" ) ) ) ?? "";
			var sFlags = (BarrelDamageSectionFlags)data.U32( se + (uint)sl.Offset( "flags" ) );
			var sVit = data.F32( se + (uint)sl.Offset( "vitality percentage" ) );

			var responses = new List<BarrelInstantResponse>();
			foreach ( var re in data.Elements( se + (uint)respBlock.Offset, rl.Size ) )
			{
				var rType = data.I16( re + (uint)rl.Offset( "response type" ) );
				var rConstraintType = (DestructibleConstraintDamageType)data.I16( re + (uint)rl.Offset( "constraint damage type" ) );
				var rConstraintName = cache.GetString( data.U32( re + (uint)rl.Offset( "constraint/group name" ) ) ) ?? "";
				var rFlags = (BarrelInstantResponseFlags)data.U32( re + (uint)rl.Offset( "flags" ) );
				var rThresh = data.F32( re + (uint)rl.Offset( "damage threshold" ) );
				var rEff = cache.GetTagReference( re + (uint)rl.Offset( "transition effect" ) );
				var rDmg = cache.GetTagReference( re + (uint)rl.Offset( "transition damage effect" ) );
				var rRegion = cache.GetString( data.U32( re + (uint)rl.Offset( "region" ) ) ) ?? "";
				var rState = data.I16( re + (uint)rl.Offset( "new state" ) );
				var rEffMarker = cache.GetString( data.U32( re + (uint)rl.Offset( "effect marker name" ) ) ) ?? "";
				var rDmgMarker = cache.GetString( data.U32( re + (uint)rl.Offset( "damage effect marker name" ) ) ) ?? "";
				var rDelay = data.F32( re + (uint)rl.Offset( "response delay" ) );
				var rDelayEff = cache.GetTagReference( re + (uint)rl.Offset( "delay effect" ) );
				var rDelayMarker = cache.GetString( data.U32( re + (uint)rl.Offset( "delay effect marker name" ) ) ) ?? "";
				var rSkip = data.F32( re + (uint)rl.Offset( "skip fraction" ) );

				if ( rFlags.HasFlag( BarrelInstantResponseFlags.DestroysObject ) )
					hasDestroyingResponse = true;
				if ( !string.IsNullOrEmpty( rRegion ) && rState > 0 )
					hasRegionStateTransition = true;
				if ( rConstraintType != DestructibleConstraintDamageType.None && !string.IsNullOrEmpty( rConstraintName ) )
					hasConstraintDamage = true;

				string effPath = null;
				if ( EffectTag.IsEffect( rEff ) && !string.IsNullOrEmpty( rEff.Path ) )
				{
					effPath = NormalizePath( rEff.Path );
					hasBreakEffect = true;
					if ( !effects.ContainsKey( effPath ) )
						effects[effPath] = ReadEffectMeta( rEff, effPath );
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
					rType, rFlags, rThresh, effPath, null, dmgPath, rRegion, rState,
					rEffMarker, rDmgMarker, rDelay, delayEffPath, rDelayMarker, rSkip,
					rConstraintType, rConstraintName ) );
			}

			sections.Add( new BarrelDamageSection( sName, sFlags, sVit, responses ) );
		}

		// Exclude explosive barrels (already handled by ExplosiveBarrelReader / ExplosiveBarrelCatalog).
		if ( filter && hasDestroyingResponse && hasDamagingExplosion )
			return null;

		// Require at least one observable destructible behavior (destroys object, transitions a region state, damages a constraint, or plays a break/shatter effect).
		if ( filter && !hasDestroyingResponse && !hasRegionStateTransition && !hasBreakEffect && !hasConstraintDamage )
			return null;

		var matBlock = ml.Field( "materials" );
		var matL = matBlock.Struct;
		var materials = new List<BarrelMaterial>();
		foreach ( var m in data.Elements( a + (uint)matBlock.Offset, matL.Size ) )
		{
			var name = cache.GetString( data.U32( m + (uint)matL.Offset( "material name" ) ) ) ?? "";
			var gmat = cache.GetString( data.U32( m + (uint)matL.Offset( "global material name" ) ) ) ?? "";
			var sec = data.I16( m + (uint)matL.Offset( "damage section" ) );
			materials.Add( new BarrelMaterial( name, gmat, sec ) );
		}

		var dcBlock = dl.Field( "damage constraints" );
		var dcl = dcBlock.Struct;
		var damageConstraints = new List<DestructibleDamageConstraint>();
		foreach ( var dc in data.Elements( dmgElem + (uint)dcBlock.Offset, dcl.Size ) )
		{
			var phmoName = cache.GetString( data.U32( dc + (uint)dcl.Offset( "physics model constraint name" ) ) ) ?? "";
			var dmgName = cache.GetString( data.U32( dc + (uint)dcl.Offset( "damage constraint name" ) ) ) ?? "";
			var grpName = cache.GetString( data.U32( dc + (uint)dcl.Offset( "damage constraint group name" ) ) ) ?? "";
			var weight = data.F32( dc + (uint)dcl.Offset( "group probability scale" ) );
			if ( !string.IsNullOrEmpty( phmoName ) )
				damageConstraints.Add( new DestructibleDamageConstraint( phmoName, dmgName, grpName, weight ) );
		}

		List<DestructiblePhysicsConstraint> physicsConstraints = null;
		Dictionary<string, IReadOnlyList<string>> regionExclusiveBones = null;
		if ( hasConstraintDamage || damageConstraints.Count > 0 || hasRegionStateTransition )
			ReadPhysicsConstraintsAndRegions( hlmt, out physicsConstraints, out regionExclusiveBones );

		var variantStates = ReadVariantStates( hlmt, effects );

		return new DestructiblePropDefinition(
			"halo2",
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
		if ( !PhysicsModelTag.IsPhysicsModel( modelTag.PhysicsModel ) )
			return;

		var plan = PhysicsModelPlan.For( modelTag );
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
		var cache = hlmtTag.Cache;
		var data = cache.TagData;
		var phmoAddr = modelTag.PhysicsModel.Address;
		var pl = TagLayouts.PhysicsModel;
		var regBlock = pl.Field( "regions" );
		var rgl = regBlock.Struct;
		var permBlock = rgl.Field( "permutations" );
		var prl = permBlock.Struct;
		var rbBlock = prl.Field( "rigid bodies" );
		var rbl = rbBlock.Struct;

		var regionsOfRb = new Dictionary<int, HashSet<string>>();
		foreach ( var r in data.Elements( phmoAddr + (uint)regBlock.Offset, rgl.Size ) )
		{
			var rName = cache.GetString( data.U32( r + (uint)rgl.Offset( "name" ) ) ) ?? "";
			if ( string.IsNullOrEmpty( rName ) )
				continue;

			var firstPerm = data.Elements( r + (uint)permBlock.Offset, prl.Size ).FirstOrDefault();
			if ( firstPerm == 0 )
				continue;

			foreach ( var entry in data.Elements( firstPerm + (uint)rbBlock.Offset, rbl.Size ) )
			{
				int rbIdx = data.I16( entry );
				if ( !regionsOfRb.TryGetValue( rbIdx, out var set ) )
					regionsOfRb[rbIdx] = set = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
				set.Add( rName );
			}
		}

		if ( regionsOfRb.Count > 0 )
		{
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

	static List<DestructibleVariantState> ReadVariantStates( TagEntry hlmt, Dictionary<string, BarrelEffectMeta> effects )
	{
		var cache = hlmt.Cache;
		var data = cache.TagData;
		var ml = TagLayouts.Model;
		var varBlock = ml.Field( "variants" );
		var vl = varBlock.Struct;
		var regBlock = vl.Field( "regions" );
		var rgl = regBlock.Struct;
		var permBlock = rgl.Field( "permutations" );
		var pl = permBlock.Struct;
		var stBlock = pl.Field( "states" );
		var stl = stBlock.Struct;

		var byKey = new Dictionary<(string Region, int State), DestructibleVariantState>();
		var order = new List<(string Region, int State)>();

		foreach ( var v in data.Elements( hlmt.Address + (uint)varBlock.Offset, vl.Size ) )
		{
			foreach ( var r in data.Elements( v + (uint)regBlock.Offset, rgl.Size ) )
			{
				var rName = cache.GetString( data.U32( r + (uint)rgl.Offset( "region name" ) ) ) ?? "";
				if ( string.IsNullOrEmpty( rName ) )
					continue;

				foreach ( var p in data.Elements( r + (uint)permBlock.Offset, pl.Size ) )
				{
					foreach ( var s in data.Elements( p + (uint)stBlock.Offset, stl.Size ) )
					{
						var state = data.I16( s + (uint)stl.Offset( "state" ) );
						if ( state <= 0 )
							continue;

						var permName = cache.GetString( data.U32( s + (uint)stl.Offset( "permutation name" ) ) ) ?? "";
						var loopEff = cache.GetTagReference( s + (uint)stl.Offset( "looping effect" ) );
						string loopPath = null;
						if ( EffectTag.IsEffect( loopEff ) && !string.IsNullOrEmpty( loopEff.Path ) )
						{
							loopPath = NormalizePath( loopEff.Path );
							if ( !effects.ContainsKey( loopPath ) )
								effects[loopPath] = ReadEffectMeta( loopEff, loopPath );
						}

						if ( string.IsNullOrEmpty( permName ) && string.IsNullOrEmpty( loopPath ) )
							continue;

						var marker = cache.GetString( data.U32( s + (uint)stl.Offset( "looping effect marker name" ) ) ) ?? "";
						var key = (rName.ToLowerInvariant(), (int)state);

						if ( !byKey.TryGetValue( key, out var existing ) )
						{
							byKey[key] = new DestructibleVariantState( rName, state, permName, loopPath, marker );
							order.Add( key );
						}
						else
						{
							// Merge missing permutation name or looping effect if a later variant state provides it.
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
		var cache = tag.Cache;
		var data = cache.TagData;
		var a = tag.Address;
		var l = TagLayouts.DamageEffect;

		var radius = data.Vec2( a + (uint)l.Offset( "radius" ) );
		var flags = data.U32( a + (uint)l.Offset( "flags" ) );
		var lower = data.F32( a + (uint)l.Offset( "damage lower bound" ) );
		var upper = data.Vec2( a + (uint)l.Offset( "damage upper bound" ) );
		var accel = data.F32( a + (uint)l.Offset( "instantaneous acceleration" ) );
		var shakeRadius = data.F32( a + (uint)l.Offset( "shake radius" ) );

		var impulseDur = data.F32( a + (uint)l.Offset( "temporary camera impulse duration" ) );
		var impulseFade = EnumName( TagLayouts.Options.TransitionFunction, data.I16( a + (uint)l.Offset( "temporary camera impulse fade function" ) ) );
		var impulseRot = data.F32( a + (uint)l.Offset( "temporary camera impulse rotation" ) ) * RadToDeg;
		var impulsePush = data.F32( a + (uint)l.Offset( "temporary camera impulse pushback" ) );
		var impulseJitter = data.Vec2( a + (uint)l.Offset( "temporary camera impulse jitter" ) );

		var shakeDur = data.F32( a + (uint)l.Offset( "camera shaking duration" ) );
		var shakeFalloff = EnumName( TagLayouts.Options.TransitionFunction, data.I16( a + (uint)l.Offset( "camera shaking falloff function" ) ) );
		var shakeTrans = data.F32( a + (uint)l.Offset( "camera shaking random translation" ) );
		var shakeRot = data.F32( a + (uint)l.Offset( "camera shaking random rotation" ) ) * RadToDeg;
		var shakeWobble = EnumName( TagLayouts.Options.WaveFunction, data.I16( a + (uint)l.Offset( "camera shaking wobble function" ) ) );
		var shakePeriod = data.F32( a + (uint)l.Offset( "camera shaking wobble function period" ) );
		var shakeWeight = data.F32( a + (uint)l.Offset( "camera shaking wobble weight" ) );

		var sound = cache.GetTagReference( a + (uint)l.Offset( "sound" ) );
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
		foreach ( var ev in eff.Events )
		{
			foreach ( var part in ev.Parts )
			{
				if ( part.Type is null || !ObjectTag.IsObject( part.Type ) )
					continue;

				var obj = new ObjectTag( part.Type );
				if ( obj.Model is not { Address: not 0 } fragHlmt || string.IsNullOrEmpty( fragHlmt.Path ) )
					continue;

				debris.Add( new BarrelDebrisPart(
					NormalizePath( fragHlmt.Path ),
					eff.LocationName( part.Location ),
					part.Velocity.X,
					part.Velocity.Y,
					part.VelocityCone,
					part.AngularVelocity.X,
					part.AngularVelocity.Y ) );
			}
		}

		return new BarrelEffectMeta( path, loopingSound, debris, [] );
	}

	static string EnumName( string[] options, int value ) =>
		value >= 0 && value < options.Length ? options[value] : options[0];

	static string NormalizePath( string path ) => path.Replace( '\\', '/' );
}
