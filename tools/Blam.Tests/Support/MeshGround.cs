using System.Globalization;
using System.Numerics;
using Blam.Vehicles;

namespace Blam.Tests.Support;

// Real level terrain for replays: triangles exported from s&box (scratch/vehicle_terrain/export.cs), dropped by Drop to where Havok's rays see them and queried with Havok's landscape shell for closest points.
public sealed class MeshGround : IVehiclePhysicsWorld
{
	readonly VehicleTriangleMesh mesh;

	public MeshGround( IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)> triangles, float drop, float shell )
	{
		Shell = shell;
		var vertices = new Vector3[triangles.Count * 3];
		var indices = new int[triangles.Count * 3];
		var down = new Vector3( 0f, 0f, drop );
		for ( var i = 0; i < triangles.Count; i++ )
		{
			vertices[3 * i] = triangles[i].A - down;
			vertices[3 * i + 1] = triangles[i].B - down;
			vertices[3 * i + 2] = triangles[i].C - down;
			indices[3 * i] = 3 * i;
			indices[3 * i + 1] = 3 * i + 1;
			indices[3 * i + 2] = 3 * i + 2;
		}
		mesh = new VehicleTriangleMesh( vertices, indices, 2f );
	}

	public float Shell { get; }
	public VehicleTriangleMesh Mesh => mesh;

	public static MeshGround Load( string path, float drop, float shell )
	{
		var triangles = new List<(Vector3, Vector3, Vector3)>();
		foreach ( var line in File.ReadLines( path ) )
		{
			var f = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries ).Select( x => float.Parse( x, CultureInfo.InvariantCulture ) ).ToArray();
			if ( f.Length < 9 ) continue;
			triangles.Add( (new Vector3( f[0], f[1], f[2] ), new Vector3( f[3], f[4], f[5] ), new Vector3( f[6], f[7], f[8] )) );
		}
		return new MeshGround( triangles, drop, shell );
	}

	public VehicleTraceHit Raycast( Vector3 start, Vector3 end )
	{
		if ( !mesh.Raycast( start, end, out var hit ) ) return default;
		return new VehicleTraceHit( true, hit.Distance / Vector3.Distance( start, end ), hit.Distance, hit.Point, hit.Normal, Vector3.Zero, false );
	}

	public VehicleTraceHit ClosestPoint( Vector3 center, float radius, float minimumNormalZ )
	{
		if ( !mesh.Closest( center, radius + Shell, minimumNormalZ, out var hit ) ) return default;
		var distance = hit.Distance - Shell;
		if ( distance > radius || distance < 0f ) return default;
		return new VehicleTraceHit( true, distance / MathF.Max( radius, 1e-6f ), distance, hit.Point + hit.Normal * Shell, hit.Normal, Vector3.Zero, false );
	}
}
