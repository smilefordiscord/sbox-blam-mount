using System;

namespace Blam.Vehicles;

using Vector3 = System.Numerics.Vector3;

// Each wheel's suspension animation value as both games set it once a vehicle update (halo3.dll 3da15c, halo2.dll 917720).
public sealed partial class HavokVehicleSimulation
{
	byte[] suspensionRaw, suspensionDrawn;
	float suspensionSound;

	// The largest suspension sound scale since the host last asked, 0 for none.
	public float TakeSuspensionSound()
	{
		var scale = suspensionSound;
		suspensionSound = 0f;
		return scale;
	}

	// Each value moves half way to its ray's compression a tick; the largest rise over 0.3 plays the suspension sound at (rise - 0.3) / 0.6.
	void UpdateSuspension( IVehiclePhysicsWorld world )
	{
		var entries = Definition.Suspensions;
		if ( entries.Count == 0 ) return;
		suspensionRaw ??= new byte[entries.Count];
		suspensionDrawn ??= new byte[entries.Count];

		var largestRise = 0f;
		for ( var i = 0; i < entries.Count; i++ )
		{
			var previous = Decode( suspensionDrawn[i] );
			// Halo 2 casts each wheel's ray every 4th tick, the wheels in turn, and keeps the last value in between.
			var compression = !Rules.IsHalo3 && (GameTick + i) % 4 != 0 ? Decode( suspensionRaw[i] ) : Cast( world, entries[i] );
			suspensionRaw[i] = Encode( compression );
			largestRise = MathF.Max( largestRise, compression - previous );
			suspensionDrawn[i] = Encode( 0.5f * compression + 0.5f * previous );
			Current.SuspensionCompression[i] = Decode( suspensionDrawn[i] );
		}
		if ( largestRise > 0.3f ) suspensionSound = MathF.Max( suspensionSound, MathF.Min( 1f, (largestRise - 0.3f) / 0.6f ) );
	}

	// A ray from the marker, raised by the mass point offset, down the hull's up axis for the full extension depth: 0 at its end, 1 at the full compression depth.
	float Cast( IVehiclePhysicsWorld world, HavokSuspensionDefinition entry )
	{
		// Both games only take a marker on the root node.
		if ( Definition.FindMarker( entry.MarkerName ) is not { NodeIndex: 0 } marker ) return 0f;
		var destroyed = SuspensionDestroyed( entry.RegionName );
		var offset = destroyed ? entry.DestroyedMassPointOffset : entry.MassPointOffset;
		var extension = destroyed ? entry.DestroyedFullExtensionGroundDepth : entry.FullExtensionGroundDepth;
		var full = destroyed ? entry.DestroyedFullCompressionGroundDepth : entry.FullCompressionGroundDepth;
		if ( MathF.Abs( extension - full ) < 0.0001f ) return 0f;

		var start = state.Position + Vector3.Transform( marker.Position, state.Rotation ) + up * offset;
		var hit = world.Raycast( start, start - up * extension );
		if ( !hit.Hit ) return 0f;
		return Math.Clamp( 1f - (hit.Fraction * extension - full) / (extension - full), 0f, 1f );
	}

	// A friction point of the suspension's region whose damage state has reached its destroyed state.
	bool SuspensionDestroyed( string region )
	{
		if ( string.IsNullOrEmpty( region ) ) return false;
		foreach ( var point in Definition.FrictionPoints )
		{
			var index = point.DamageRegionIndex;
			if ( index < 0 || index >= Definition.RegionNames.Count || !string.Equals( Definition.RegionNames[index], region, StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( RegionState( index ) >= point.DestroyedState ) return true;
		}
		return false;
	}

	// Halo keeps the value as a byte: floor(255 x), 255 reading back as exactly 1.
	static byte Encode( float value ) => (byte)Math.Clamp( (int)(Math.Clamp( value, 0f, 1f ) * 255f), 0, 255 );

	static float Decode( byte value ) => value == 255 ? 1f : value / 255f;
}
