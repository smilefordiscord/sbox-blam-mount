using System.Collections.Concurrent;
using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// How far below each structure BSP vertex Havok's copy of the level sits for a vehicle (docs/sbox/vehicle-host-fidelity.md): the vertex's sink, 0.2 * sink / 32767, capped by the scenario's soft-surface maximum for the vehicle sink class.
public static class Halo3SoftSurfaces
{
	// Scenario soft_surfaces (+0x738): one element of six maximum sink depths indexed by sink class; vehicle bodies are class 3.
	const int SoftSurfacesBlock = 0x738;
	const int VehicleSinkClass = 3;

	// Sunk vertices by position in s&box units, kept for every map loaded (positions of different maps hardly ever meet).
	static readonly ConcurrentDictionary<(int X, int Y, int Z), float> Sinks = new();

	public static bool Any => !Sinks.IsEmpty;

	// The scenario's maximum sink depth for vehicles in world units; 0 without a soft_surfaces element.
	public static float VehicleMaximum( CacheFile cache )
	{
		var block = cache.Scenario?.Data.Block( SoftSurfacesBlock, 0x18 );
		return block is { Count: > 0 } ? Math.Max( 0f, block[0].F32( VehicleSinkClass * 4 ) ) : 0f;
	}

	// Records a structure BSP's sunk vertices, placed in s&box units.
	public static void Add( CollisionBsp collision, float maximum, float scale )
	{
		if ( maximum <= 0f ) return;
		for ( var i = 0; i < collision.Vertices.Count; i++ )
		{
			var depth = Math.Min( 0.2f / 32767f * (short)collision.Sinks[i], maximum );
			if ( depth != 0f ) Sinks[Key( (Vector3)collision.Vertices[i] * scale )] = depth;
		}
	}

	// The sink in world units of the vertex at a position in s&box units, 0 for none.
	public static float At( Vector3 position ) => Sinks.TryGetValue( Key( position ), out var depth ) ? depth : 0f;

	static (int, int, int) Key( Vector3 p ) => ((int)MathF.Round( p.x * 16f ), (int)MathF.Round( p.y * 16f ), (int)MathF.Round( p.z * 16f ));
}
