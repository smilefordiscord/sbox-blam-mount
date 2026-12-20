using System;
using System.Collections.Generic;

namespace Blam.Gen3.Tags;

// Inside the namespace so these win over s&box's global vector types when this compiles into the mount.
using Matrix4x4 = System.Numerics.Matrix4x4;
using Vector3 = System.Numerics.Vector3;

// Reach's instanced rain-blocker geometry from structure design tags (sddt +0x13C, flag bit 5), used to occlude falling rain from above.
public sealed class RainBlockers
{
	// Instance flag bit 5: renders into Reach's top-down rain occlusion depth buffer.
	public const ushort RainBlockerFlag = 0x20;

	public sealed class Mesh
	{
		public Vector3[] Triangles { get; }
		public Vector3 Min { get; }
		public Vector3 Max { get; }

		public Mesh( Vector3[] triangles, Vector3 min, Vector3 max )
		{
			Triangles = triangles;
			Min = min;
			Max = max;
		}

		public int TriangleCount => Triangles.Length / 3;
	}

	public sealed class Instance
	{
		public string Name { get; }
		public Mesh Mesh { get; }
		public Matrix4x4 WorldToLocal { get; }
		public float MinX { get; }
		public float MaxX { get; }
		public float MinY { get; }
		public float MaxY { get; }
		public float MaxZ { get; }

		public Instance( string name, Mesh mesh, Matrix4x4 worldToLocal, float minX, float maxX, float minY, float maxY, float maxZ )
		{
			Name = name;
			Mesh = mesh;
			WorldToLocal = worldToLocal;
			MinX = minX;
			MaxX = maxX;
			MinY = minY;
			MaxY = maxY;
			MaxZ = maxZ;
		}
	}

	public static RainBlockers Empty { get; } = new( [] );

	public IReadOnlyList<Instance> Instances { get; }

	public RainBlockers( IReadOnlyList<Instance> instances )
	{
		Instances = instances ?? [];
	}

	// Builds one rain-blocker instance from local triangle vertices (3 per triangle) and its local-to-world transform.
	public static Instance CreateInstance( string name, Vector3[] triangles, Matrix4x4 localToWorld )
	{
		if ( triangles is null || triangles.Length < 3 || !Matrix4x4.Invert( localToWorld, out var worldToLocal ) )
			return null;
		var min = new Vector3( float.PositiveInfinity );
		var max = new Vector3( float.NegativeInfinity );
		for ( var i = 0; i < triangles.Length; i++ )
		{
			min = Vector3.Min( min, triangles[i] );
			max = Vector3.Max( max, triangles[i] );
		}
		return CreateInstance( name, new Mesh( triangles, min, max ), localToWorld, worldToLocal );
	}

	static Instance CreateInstance( string name, Mesh mesh, Matrix4x4 localToWorld, Matrix4x4 worldToLocal )
	{
		var minX = float.PositiveInfinity;
		var maxX = float.NegativeInfinity;
		var minY = float.PositiveInfinity;
		var maxY = float.NegativeInfinity;
		var maxZ = float.NegativeInfinity;
		for ( var corner = 0; corner < 8; corner++ )
		{
			var local = new Vector3(
				(corner & 1) == 0 ? mesh.Min.X : mesh.Max.X,
				(corner & 2) == 0 ? mesh.Min.Y : mesh.Max.Y,
				(corner & 4) == 0 ? mesh.Min.Z : mesh.Max.Z );
			var world = Vector3.Transform( local, localToWorld );
			if ( world.X < minX ) minX = world.X;
			if ( world.X > maxX ) maxX = world.X;
			if ( world.Y < minY ) minY = world.Y;
			if ( world.Y > maxY ) maxY = world.Y;
			if ( world.Z > maxZ ) maxZ = world.Z;
		}
		return new Instance( name, mesh, worldToLocal, minX, maxX, minY, maxY, maxZ );
	}

	// Reads every rain-blocker instance from the scenario's structure designs, optionally filtered by design bitmask.
	public static RainBlockers Read( CacheFile cache, uint? designMask = null )
	{
		var scenario = cache?.Scenario?.Data ?? default;
		var at = cache?.Game.Offsets.Scenario;
		if ( scenario.IsNull || at is null || at.StructureDesigns < 0 || at.DesignRenderGeometry < 0 || at.DesignInstancedDefinitions < 0 || at.DesignInstancedInstances < 0 )
			return Empty;

		var bspAt = cache.Game.Offsets.StructureBsp;
		var instances = new List<Instance>();
		var designs = scenario.Block( at.StructureDesigns, at.StructureDesignSize );
		for ( var i = 0; i < designs.Count; i++ )
		{
			if ( designMask is { } mask && (i >= 32 || (mask & 1u << i) == 0) )
				continue;
			ReadDesign( designs[i].Reference( 0 ), at, bspAt, instances );
		}
		return instances.Count == 0 ? Empty : new RainBlockers( instances );
	}

	static void ReadDesign( TagEntry design, ScenarioOffsets at, StructureBspOffsets bspAt, List<Instance> instances )
	{
		if ( design is null || design.Data.IsNull )
			return;

		var block = design.Data.Block( at.DesignInstancedInstances, at.DesignInstancedInstanceSize );
		var hasBlocker = false;
		for ( var i = 0; i < block.Count; i++ )
		{
			if ( (block[i].U16( 0x36 ) & RainBlockerFlag) != 0 )
			{
				hasBlocker = true;
				break;
			}
		}
		if ( !hasBlocker )
			return;

		var geometry = new RenderGeometry( design.Data, at.DesignRenderGeometry );
		if ( !geometry.Load() )
			return;

		var definitions = design.Data.Block( at.DesignInstancedDefinitions, bspAt.InstancedDefinitionSize );
		var meshes = new Dictionary<(int Mesh, int Compression), Mesh>();

		for ( var i = 0; i < block.Count; i++ )
		{
			var e = block[i];
			if ( (e.U16( 0x36 ) & RainBlockerFlag) == 0 )
				continue;

			var defIndex = (int)e.I16( 0x34 );
			var meshIndex = (int)e.I16( 0x38 );
			if ( meshIndex < 0 || meshIndex >= geometry.Meshes.Count )
				continue;
			var compressionIndex = defIndex >= 0 && defIndex < definitions.Count
				? (int)definitions[defIndex].I16( bspAt.InstancedDefinitionCompression )
				: -1;

			var key = (meshIndex, compressionIndex);
			if ( !meshes.TryGetValue( key, out var mesh ) )
				meshes[key] = mesh = BuildMesh( geometry, meshIndex, compressionIndex );
			if ( mesh is null )
				continue;

			var scale = e.F32( 0 );
			var forward = e.Vec3( 0x04 );
			var left = e.Vec3( 0x10 );
			var up = e.Vec3( 0x1C );
			var position = e.Vec3( 0x28 );
			var localToWorld = new Matrix4x4(
				scale * forward.X, scale * forward.Y, scale * forward.Z, 0,
				scale * left.X, scale * left.Y, scale * left.Z, 0,
				scale * up.X, scale * up.Y, scale * up.Z, 0,
				position.X, position.Y, position.Z, 1 );
			if ( !Matrix4x4.Invert( localToWorld, out var worldToLocal ) )
				continue;

			var name = e.StringId( 0x9C ) ?? "";
			instances.Add( CreateInstance( name, mesh, localToWorld, worldToLocal ) );
		}
	}

	static Mesh BuildMesh( RenderGeometry geometry, int meshIndex, int compressionIndex )
	{
		var geomMesh = geometry.Meshes[meshIndex];
		GeometryCompression? compression = compressionIndex >= 0 && compressionIndex < geometry.Compression.Count
			? geometry.Compression[compressionIndex]
			: null;
		var vertices = geometry.Vertices( geomMesh, compression );
		if ( vertices is null || vertices.Positions.Length == 0 )
			return null;

		var positions = vertices.Positions;
		var verts = new List<Vector3>();
		var min = new Vector3( float.PositiveInfinity );
		var max = new Vector3( float.NegativeInfinity );
		foreach ( var part in geomMesh.Parts )
		{
			foreach ( var (a, b, c) in geometry.Triangles( geomMesh, part ) )
			{
				if ( (uint)a >= (uint)positions.Length || (uint)b >= (uint)positions.Length || (uint)c >= (uint)positions.Length )
					continue;
				var va = positions[a];
				var vb = positions[b];
				var vc = positions[c];
				verts.Add( va );
				verts.Add( vb );
				verts.Add( vc );
				min = Vector3.Min( min, Vector3.Min( va, Vector3.Min( vb, vc ) ) );
				max = Vector3.Max( max, Vector3.Max( va, Vector3.Max( vb, vc ) ) );
			}
		}
		return verts.Count == 0 ? null : new Mesh( verts.ToArray(), min, max );
	}

	// Highest rain-blocker surface Z at world column (x, y), or NegativeInfinity when uncovered.
	public float CeilingAt( float x, float y )
	{
		var bestZ = float.NegativeInfinity;
		var down = new Vector3( 0, 0, -1 );
		var origin = new Vector3( x, y, 0 );
		for ( var i = 0; i < Instances.Count; i++ )
		{
			var inst = Instances[i];
			if ( x < inst.MinX || x > inst.MaxX || y < inst.MinY || y > inst.MaxY || inst.MaxZ <= bestZ )
				continue;

			var o = Vector3.Transform( origin, inst.WorldToLocal );
			var d = Vector3.TransformNormal( down, inst.WorldToLocal );
			var tris = inst.Mesh.Triangles;
			for ( var k = 0; k + 2 < tris.Length; k += 3 )
			{
				var a = tris[k];
				var e1 = tris[k + 1] - a;
				var e2 = tris[k + 2] - a;
				var h = Vector3.Cross( d, e2 );
				var det = Vector3.Dot( e1, h );
				if ( MathF.Abs( det ) < 1e-7f )
					continue;
				var inv = 1f / det;
				var s = o - a;
				var u = inv * Vector3.Dot( s, h );
				if ( u < -1e-5f || u > 1f + 1e-5f )
					continue;
				var q = Vector3.Cross( s, e1 );
				var v = inv * Vector3.Dot( d, q );
				if ( v < -1e-5f || u + v > 1f + 1e-5f )
					continue;
				var z = -(inv * Vector3.Dot( e2, q ));
				if ( z > bestZ )
					bestZ = z;
			}
		}
		return bestZ;
	}
}
