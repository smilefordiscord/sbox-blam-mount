using System;
using System.Collections.Generic;
using Blam.Halo1.Tags;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// Builds both games' suspension definitions from a graph's entries and their decoded frames.
public static class VehicleSuspensionTracks
{
	// The nodes whose parent-relative pose differs from the default pose in any frame, each with its pose per frame.
	public static IReadOnlyList<HavokSuspensionTrack> Tracks( IReadOnlyList<NodePose> defaultPose, IReadOnlyList<string> nodeNames, int frameCount, Func<int, NodePose[]> frame )
	{
		if ( frameCount <= 0 ) return [];
		var frames = new NodePose[frameCount][];
		for ( var f = 0; f < frameCount; f++ ) frames[f] = frame( f );

		var tracks = new List<HavokSuspensionTrack>();
		for ( var node = 0; node < defaultPose.Count; node++ )
		{
			var moves = false;
			for ( var f = 0; f < frameCount && !moves; f++ )
			{
				var pose = frames[f][node];
				moves = Vector3.DistanceSquared( pose.Translation, defaultPose[node].Translation ) > 1e-12f
					|| MathF.Abs( Quaternion.Dot( pose.Rotation, defaultPose[node].Rotation ) ) < 0.9999999f;
			}
			if ( !moves ) continue;

			var translations = new Vector3[frameCount];
			var rotations = new Quaternion[frameCount];
			for ( var f = 0; f < frameCount; f++ )
			{
				translations[f] = frames[f][node].Translation;
				rotations[f] = frames[f][node].Rotation;
			}
			tracks.Add( new HavokSuspensionTrack( node, node < nodeNames.Count ? nodeNames[node] : "", translations, rotations ) );
		}
		return tracks;
	}
}
