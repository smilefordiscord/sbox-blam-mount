using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// Halo 2's water as trigger volumes: a <see cref="BoxCollider"/> tagged <c>water</c> and <c>halo2_water</c>
/// with the <c>halo2_liquid_thin_water</c> physics surface for each BSP's open water plane (<see cref="WaterDefinition"/>)
/// and each water pool mesh, so s&amp;box swimming (<c>MoveModeSwim</c>), Sandbox buoyancy (<c>WaterVolume</c>) and
/// water splashes work automatically.
/// </summary>
static class WaterVolumes
{
	public const string Tag = "water";
	public const string Halo2Tag = "halo2_water";

	const float OpenWaterPadWu = 32f;
	const float OpenWaterDepthPadWu = 16f;
	const float DefaultOpenWaterDepthWu = 24f;
	const float PoolDepthWu = 3.5f;
	const float PoolMergeHeightToleranceWu = 0.35f;
	const float MaxFiniteCoord = 1_000_000f;

	public static void Build( Halo2Mount host, IReadOnlyList<StructureBspTag> bsps )
	{
		if ( bsps is null || bsps.Count == 0 )
			return;

		GameObject root = null;
		var surface = Halo2Surfaces.Get( "liquid_thin_water" )
			?? Halo2Surfaces.Get( "liquid" )
			?? Surface.FindByName( "water" );

		var bspIndex = 0;
		foreach ( var bsp in bsps )
		{
			if ( bsp is null )
				continue;

			var bspName = bsp.Tag?.Path is { Length: > 0 } p
				? System.IO.Path.GetFileName( p.Replace( '\\', '/' ) )
				: $"bsp{bspIndex}";
			bspIndex++;

			var hasClusterBounds = TryClusterBounds( bsp, out var bspMin, out var bspMax );
			var hasOpenWater = false;
			var openWaterHeight = 0f;

			// 1. Open water ocean plane from BSP WaterDefinitions (Zanzibar, Headlong, Relic/Dune, Uplift/Needle, Beaver Creek).
			var water = bsp.WaterDefinitions.FirstOrDefault();
			if ( water?.Shader is not null )
			{
				try
				{
					var shader = new ShaderTag( water.Shader );
					if ( WaterMaterial.IsOpenWater( shader ) )
					{
						hasOpenWater = true;
						openWaterHeight = water.Height;

						var minX = hasClusterBounds ? bspMin.X - OpenWaterPadWu : water.Center.X - 256f;
						var maxX = hasClusterBounds ? bspMax.X + OpenWaterPadWu : water.Center.X + 256f;
						var minY = hasClusterBounds ? bspMin.Y - OpenWaterPadWu : water.Center.Y - 256f;
						var maxY = hasClusterBounds ? bspMax.Y + OpenWaterPadWu : water.Center.Y + 256f;
						var minZ = hasClusterBounds
							? MathF.Min( bspMin.Z - OpenWaterDepthPadWu, water.Height - DefaultOpenWaterDepthWu )
							: water.Height - DefaultOpenWaterDepthWu;
						var maxZ = water.Height;

						if ( maxX > minX + 0.1f && maxY > minY + 0.1f && maxZ > minZ + 0.1f )
						{
							AddTrigger( ref root, $"{bspName} open water",
								new System.Numerics.Vector3( minX, minY, minZ ),
								new System.Numerics.Vector3( maxX, maxY, maxZ ),
								surface );
						}
					}
				}
				catch ( Exception e )
				{
					host?.Logger.Warning( e, $"{bspName}: couldn't inspect open water shader: {e.Message}" );
				}
			}

			// 2. Water pool meshes on BSP clusters and instances (Waterworks, Coagulation, Sanctuary/DeltaTap, Backwash, Warlock...).
			var pools = CollectPoolBoxes( bsp, hasOpenWater, openWaterHeight );
			for ( var i = 0; i < pools.Count; i++ )
			{
				var (pMin, pMax) = pools[i];
				AddTrigger( ref root, $"{bspName} water pool {i}", pMin, pMax, surface );
			}
		}
	}

	static void AddTrigger( ref GameObject root, string name, System.Numerics.Vector3 minWu, System.Numerics.Vector3 maxWu, Surface surface )
	{
		var min = (Vector3)minWu * Halo2Mount.WorldScale;
		var max = (Vector3)maxWu * Halo2Mount.WorldScale;
		var size = max - min;
		if ( size.x <= 0.1f || size.y <= 0.1f || size.z <= 0.1f )
			return;

		root ??= new GameObject( true, "water" );
		var go = new GameObject( root, true, name );
		go.Tags.Add( Tag );
		go.Tags.Add( Halo2Tag );
		go.WorldPosition = (min + max) * 0.5f;

		var box = go.AddComponent<BoxCollider>();
		box.Scale = size;
		box.IsTrigger = true;
		box.Static = true;
		box.Surface = surface;
	}

	static bool TryClusterBounds( StructureBspTag bsp, out System.Numerics.Vector3 min, out System.Numerics.Vector3 max )
	{
		min = new System.Numerics.Vector3( float.PositiveInfinity );
		max = new System.Numerics.Vector3( float.NegativeInfinity );
		var any = false;
		foreach ( var (cMin, cMax) in bsp.ClusterBoxes )
		{
			if ( !IsFiniteBox( cMin, cMax ) )
				continue;

			min = System.Numerics.Vector3.Min( min, cMin );
			max = System.Numerics.Vector3.Max( max, cMax );
			any = true;
		}
		return any;
	}

	static bool IsFiniteBox( System.Numerics.Vector3 min, System.Numerics.Vector3 max ) =>
		float.IsFinite( min.X ) && float.IsFinite( min.Y ) && float.IsFinite( min.Z )
		&& float.IsFinite( max.X ) && float.IsFinite( max.Y ) && float.IsFinite( max.Z )
		&& MathF.Abs( min.X ) < MaxFiniteCoord && MathF.Abs( min.Y ) < MaxFiniteCoord && MathF.Abs( min.Z ) < MaxFiniteCoord
		&& MathF.Abs( max.X ) < MaxFiniteCoord && MathF.Abs( max.Y ) < MaxFiniteCoord && MathF.Abs( max.Z ) < MaxFiniteCoord
		&& min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z;

	static List<(System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)> CollectPoolBoxes( StructureBspTag bsp, bool hasOpenWater, float openWaterHeight )
	{
		var raw = new List<(System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)>();
		var waterMaterials = new Dictionary<int, bool>();

		bool IsPoolWater( int materialIndex )
		{
			if ( materialIndex < 0 || materialIndex >= bsp.Materials.Count || bsp.Materials[materialIndex] is null )
				return false;
			if ( waterMaterials.TryGetValue( materialIndex, out var cached ) )
				return cached;

			try
			{
				var shader = new ShaderTag( bsp.Materials[materialIndex] );
				cached = Halo2Materials.KindOf( shader ) == Halo2MaterialKind.Water && !WaterMaterial.IsOpenWater( shader );
			}
			catch
			{
				cached = false;
			}
			waterMaterials[materialIndex] = cached;
			return cached;
		}

		void ScanSection( GeometrySection section, InstancedGeometryInstance instance )
		{
			if ( section.IsEmpty || section.Positions is null )
				return;

			var min = new System.Numerics.Vector3( float.PositiveInfinity );
			var max = new System.Numerics.Vector3( float.NegativeInfinity );
			var any = false;

			foreach ( var part in section.Parts )
			{
				if ( !part.IsDrawn || !IsPoolWater( part.Material ) )
					continue;

				foreach ( var (a, b, c) in section.Triangles( part ) )
				{
					foreach ( var idx in new[] { a, b, c } )
					{
						if ( idx < 0 || idx >= section.Positions.Length )
							continue;
						var p = instance is null ? section.Positions[idx] : instance.Transform( section.Positions[idx] );
						min = System.Numerics.Vector3.Min( min, p );
						max = System.Numerics.Vector3.Max( max, p );
						any = true;
					}
				}
			}

			if ( !any )
				return;

			// Skip pool surfaces already submerged inside the BSP's open water volume.
			if ( hasOpenWater && max.Z <= openWaterHeight + 0.25f )
				return;

			var bottomZ = MathF.Min( min.Z, max.Z ) - PoolDepthWu;
			raw.Add( (new System.Numerics.Vector3( min.X, min.Y, bottomZ ), max) );
		}

		foreach ( var cluster in bsp.Clusters )
			ScanSection( cluster, null );

		foreach ( var instance in bsp.Instances )
		{
			if ( instance.Definition >= 0 && instance.Definition < bsp.Definitions.Count )
				ScanSection( bsp.Definitions[instance.Definition], instance );
		}

		if ( raw.Count <= 1 )
			return raw;

		// Merge overlapping or adjacent pools at the same water elevation into cleaner volumes.
		var merged = new List<(System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)>( raw );
		var changed = true;
		while ( changed )
		{
			changed = false;
			for ( var i = 0; i < merged.Count; i++ )
			{
				for ( var j = i + 1; j < merged.Count; j++ )
				{
					var (aMin, aMax) = merged[i];
					var (bMin, bMax) = merged[j];
					if ( MathF.Abs( aMax.Z - bMax.Z ) > PoolMergeHeightToleranceWu )
						continue;
					if ( aMax.X + 0.5f < bMin.X || bMax.X + 0.5f < aMin.X )
						continue;
					if ( aMax.Y + 0.5f < bMin.Y || bMax.Y + 0.5f < aMin.Y )
						continue;

					merged[i] = (System.Numerics.Vector3.Min( aMin, bMin ), System.Numerics.Vector3.Max( aMax, bMax ));
					merged.RemoveAt( j );
					changed = true;
					break;
				}
				if ( changed )
					break;
			}
		}

		return merged;
	}
}
