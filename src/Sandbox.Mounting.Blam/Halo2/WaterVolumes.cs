using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// Halo 2's water as trigger volumes: a <see cref="BoxCollider"/> tagged <c>water</c> and <c>halo2_water</c>
/// with the <c>halo2_liquid_thin_water</c> physics surface where Halo has water (clusters under a water fog plane,
/// the open water's included) and over each water pool mesh, so s&amp;box swimming (<c>MoveModeSwim</c>), Sandbox buoyancy (<c>WaterVolume</c>) and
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
	const float LevelPlaneNormalZ = 0.99f;
	// How far the open water's fog plane may sit from its surface (Dune's is 0.06 below it).
	const float OpenWaterPlaneToleranceWu = 0.25f;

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

			// Open water: the water definition's plane (oceans).
			var water = bsp.WaterDefinitions.FirstOrDefault();
			float? openWater = null;
			if ( water?.Shader is not null )
			{
				try
				{
					if ( WaterMaterial.IsOpenWater( new ShaderTag( water.Shader ) ) )
						openWater = water.Height;
				}
				catch ( Exception e )
				{
					host?.Logger.Warning( e, $"{bspName}: couldn't inspect open water shader: {e.Message}" );
				}
			}

			// 1. Where Halo has water: clusters under a water fog plane or filled by a water fog zone.
			var boxes = FogWater( bsp, openWater, out var foundOpenWater );

			// An open water without a fog plane of its own (some campaign oceans): the whole BSP below it.
			if ( openWater is { } height && !foundOpenWater && TryClusterBounds( bsp, out var bspMin, out var bspMax ) )
			{
				boxes.Add( (new System.Numerics.Vector3( bspMin.X - OpenWaterPadWu, bspMin.Y - OpenWaterPadWu, MathF.Min( bspMin.Z - OpenWaterDepthPadWu, height - DefaultOpenWaterDepthWu ) ),
					new System.Numerics.Vector3( bspMax.X + OpenWaterPadWu, bspMax.Y + OpenWaterPadWu, height )) );
			}

			for ( var i = 0; i < boxes.Count; i++ )
				AddTrigger( ref root, $"{bspName} water {i}", boxes[i].Min, boxes[i].Max, surface );

			// 2. Water pool meshes on BSP clusters and instances (Waterworks, Coagulation, Sanctuary/DeltaTap, Backwash, Warlock...).
			var pools = CollectPoolBoxes( bsp, boxes );
			for ( var i = 0; i < pools.Count; i++ )
			{
				var (pMin, pMax) = pools[i];
				AddTrigger( ref root, $"{bspName} water pool {i}", pMin, pMax, surface );
			}
		}
	}

	// Halo's own water test: a point is in water when its cluster is under a fog plane and the point is below it, or its cluster is a fog zone, and that fog plane has a water material; the open water's plane counts as water without one (Zanzibar's sea has none).
	static List<(System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)> FogWater( StructureBspTag bsp, float? openWater, out bool foundOpenWater )
	{
		var boxes = new List<(System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)>();
		foundOpenWater = false;
		for ( var c = 0; c < bsp.ClusterBoxes.Count; c++ )
		{
			var under = c < bsp.ClusterPlanarFog.Count ? bsp.ClusterPlanarFog[c] : -1;
			var zone = c < bsp.ClusterFogZone.Count ? bsp.ClusterFogZone[c] : -1;
			var plane = under >= 0 ? under : zone;
			if ( plane < 0 || plane >= bsp.FogPlanes.Count )
				continue;

			var (_, material, normal, distance) = bsp.FogPlanes[plane];
			var isOpenWater = openWater is { } height && normal.Z > LevelPlaneNormalZ && MathF.Abs( distance / normal.Z - height ) <= OpenWaterPlaneToleranceWu;
			if ( material < 0 && !isOpenWater )
				continue;

			var (min, max) = bsp.ClusterBoxes[c];
			if ( !IsFiniteBox( min, max ) )
				continue;

			// Under the plane (n·p < d); a sloped plane makes no box.
			if ( under >= 0 )
			{
				if ( MathF.Abs( normal.Z ) < LevelPlaneNormalZ )
					continue;

				var centre = (min + max) * 0.5f;
				var z = (distance - normal.X * centre.X - normal.Y * centre.Y) / normal.Z;
				if ( normal.Z > 0 )
					max.Z = MathF.Min( max.Z, z );
				else
					min.Z = MathF.Max( min.Z, z );
			}

			if ( max.Z <= min.Z + 0.1f )
				continue;

			foundOpenWater |= isOpenWater;
			boxes.Add( (min, max) );
		}
		return boxes;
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
		go.Tags.Add( LevelNavMesh.ExcludedTag );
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

	static List<(System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)> CollectPoolBoxes( StructureBspTag bsp, IReadOnlyList<(System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)> water )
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

			// Skip pool surfaces already inside the water found from the fog planes.
			var centre = (min + max) * 0.5f;
			if ( water.Any( w => centre.X >= w.Min.X && centre.X <= w.Max.X && centre.Y >= w.Min.Y && centre.Y <= w.Max.Y && max.Z <= w.Max.Z + 0.25f && max.Z >= w.Min.Z ) )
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
