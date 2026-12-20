using System;
using System.Collections.Generic;

namespace Blam.Gen3.Tags;

using Vector3 = System.Numerics.Vector3;

// One resolved Reach analytic light: unit direction toward the light and linear HDR RGB intensity.
public readonly record struct AnalyticLight( Vector3 Direction, Vector3 Intensity );

// Resolves Reach's non-sky scenario analytic light ids (Lbsp instances & probes, lighting-vmf.md §1) via each BSP's stli tag (scnr.StructureBsps[bsp] +0x20).
public sealed class ReachAnalyticLights
{
	sealed record LightDef( int Type, Vector3 LinearIntensity );
	sealed record LightPlacement( int DefIndex, Vector3 Position, Vector3 Direction );
	sealed record BspLights( LightDef[] Definitions, LightPlacement[] Placements );

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CacheFile, ReachAnalyticLights> Cache = new();

	readonly Dictionary<int, BspLights> _byBsp = new();

	public static ReachAnalyticLights For( CacheFile cache )
	{
		if ( cache is null || cache.Scenario is null || cache.Game.Offsets.Scenario.StructureBspLightingInfo < 0 )
			return null;
		var lights = Cache.GetValue( cache, c => new ReachAnalyticLights( c ) );
		return lights._byBsp.Count > 0 ? lights : null;
	}

	ReachAnalyticLights( CacheFile cache )
	{
		var at = cache.Game.Offsets.Scenario;
		var bsps = cache.Scenario.Data.Block( at.StructureBsps, at.StructureBspSize );
		for ( var i = 0; i < bsps.Count; i++ )
		{
			var stli = bsps[i].Reference( at.StructureBspLightingInfo );
			if ( stli is not { Address: not 0 } || stli.Class != new TagClass( "stli" ) )
				continue;
			var data = stli.Data;
			var defsBlock = data.Block( 0x04, 0x50 );
			var defs = new LightDef[defsBlock.Count];
			for ( var d = 0; d < defsBlock.Count; d++ )
			{
				var e = defsBlock[d];
				var intensity = e.F32( 0x14 );
				var rgb = new Vector3(
					MathF.Pow( Math.Clamp( e.F32( 0x08 ), 0f, 1f ), 2.2f ) * intensity,
					MathF.Pow( Math.Clamp( e.F32( 0x0C ), 0f, 1f ), 2.2f ) * intensity,
					MathF.Pow( Math.Clamp( e.F32( 0x10 ), 0f, 1f ), 2.2f ) * intensity );
				defs[d] = new LightDef( e.I16( 0x00 ), rgb );
			}
			var placeBlock = data.Block( 0x10, 0x84 );
			var placements = new LightPlacement[placeBlock.Count];
			for ( var p = 0; p < placeBlock.Count; p++ )
			{
				var e = placeBlock[p];
				placements[p] = new LightPlacement( e.I32( 0x00 ), e.Vec3( 0x08 ), e.Vec3( 0x20 ) );
			}
			if ( defs.Length > 0 && placements.Length > 0 )
				_byBsp[i] = new BspLights( defs, placements );
		}
	}

	// Resolves a non-sky Reach analytic light id (high byte ~bspIndex, low 24 bits placement index) at world position atPosition.
	public AnalyticLight? Resolve( uint id, Vector3 atPosition )
	{
		if ( id == 0 || ReachVmf.IsSkySun( id ) )
			return null;
		var bspIndex = (int)(~(id >> 24) & 0xFF);
		var lightIndex = (int)(id & 0x00FFFFFF);
		if ( !_byBsp.TryGetValue( bspIndex, out var bsp ) || lightIndex < 0 || lightIndex >= bsp.Placements.Length )
			return null;
		var placement = bsp.Placements[lightIndex];
		if ( placement.DefIndex < 0 || placement.DefIndex >= bsp.Definitions.Length )
			return null;
		var def = bsp.Definitions[placement.DefIndex];
		if ( def.LinearIntensity.LengthSquared() <= 1e-8f )
			return null;
		var rawDir = def.Type == 2 ? placement.Direction : placement.Position - atPosition;
		var dir = rawDir.LengthSquared() > 1e-8f ? Vector3.Normalize( rawDir ) : Vector3.UnitZ;
		return new AnalyticLight( dir, def.LinearIntensity );
	}
}
