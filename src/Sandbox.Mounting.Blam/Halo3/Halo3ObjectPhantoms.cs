using Blam;
using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// A map's object models with phantoms that move things (man cannons, gravity lifts), as PhantomVolumes reads them, by the model's resource path.
// A phantom is in its rigid body's node space, placed by the render model node of the same name in its default pose.
static class Halo3ObjectPhantoms
{
	public static Dictionary<string, PhantomVolumes.Volume[]> Build( CacheFile cache )
	{
		var table = new Dictionary<string, PhantomVolumes.Volume[]>( StringComparer.OrdinalIgnoreCase );
		foreach ( var tag in cache.TagsOf( "hlmt" ) )
		{
			if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) )
				continue;
			try
			{
				if ( Volumes( new ModelTag( tag ) ) is { Length: > 0 } volumes )
					table[Halo3Mount.ModelPath( tag.Path )] = volumes;
			}
			catch ( Exception e )
			{
				MccMount.Find<Halo3Mount>( "halo3" )?.Logger.Warning( e, $"{cache.Name}: couldn't read the phantoms of {tag.Path}: {e.Message}" );
			}
		}
		return table;
	}

	static PhantomVolumes.Volume[] Volumes( ModelTag model )
	{
		// Most models have no phantom types; that's two counts to read.
		if ( model.PhysicsModel is not { } physicsTag || physicsTag.Data.Count( 0x34 ) == 0 || physicsTag.Data.Count( 0x18C ) == 0 )
			return null;

		var physics = new PhysicsModelTag( physicsTag );
		var hasLatchingDisabled = physics.PhantomTypes.Any( t => t.Moves && (t.Flags & PhantomFlags.LatchingDisabled) != 0 );
		var render = model.RenderModel is { } r ? new RenderModelTag( r ) : null;
		var pose = render?.DefaultPose() ?? [];
		var volumes = new List<PhantomVolumes.Volume>();
		foreach ( var phantom in physics.Phantoms )
		{
			if ( phantom.PhantomType < 0 || phantom.PhantomType >= physics.PhantomTypes.Count )
				continue;
			var type = physics.PhantomTypes[phantom.PhantomType];
			// Keep zero-acceleration entry pads (without LatchingDisabled) when the model has LatchingDisabled launch volumes:
			// Halo 3 requires touching a latching volume before LatchingDisabled volumes activate.
			if ( !type.Moves && !(hasLatchingDisabled && (type.Flags & PhantomFlags.LatchingDisabled) == 0) )
				continue;
			var node = NodePose( physics, render, pose, phantom.Node );
			if ( Shape( phantom, node ) is { } shape )
				volumes.Add( new PhantomVolumes.Volume( shape, type, MarkerLocal( render, pose, type.Marker ) ) );
		}
		return volumes.ToArray();
	}

	// The marker's default-pose transform in model space (s&box units), or null when unnamed or missing.
	static Transform? MarkerLocal( RenderModelTag render, (System.Numerics.Vector3 Translation, System.Numerics.Quaternion Rotation)[] pose, string marker )
	{
		if ( render is null || string.IsNullOrEmpty( marker ) )
			return null;
		var found = render.Markers.FirstOrDefault( m => string.Equals( m.Name, marker, StringComparison.OrdinalIgnoreCase ) );
		if ( found is null )
			return null;
		var local = new Transform( (Vector3)found.Translation * Halo3Mount.WorldScale, new Rotation( found.Rotation.X, found.Rotation.Y, found.Rotation.Z, found.Rotation.W ) );
		if ( found.Node >= 0 && found.Node < pose.Length )
		{
			var (t, q) = pose[found.Node];
			return new Transform( (Vector3)t * Halo3Mount.WorldScale, new Rotation( q.X, q.Y, q.Z, q.W ) ).ToWorld( local );
		}
		return local;
	}

	// The node's default pose in the model, in s&box units; the model's origin when the render model has no node of that name.
	static Transform NodePose( PhysicsModelTag physics, RenderModelTag render, (System.Numerics.Vector3 Translation, System.Numerics.Quaternion Rotation)[] pose, int node )
	{
		if ( render is null || node < 0 || node >= physics.Nodes.Count )
			return Transform.Zero;
		for ( var i = 0; i < render.Nodes.Count && i < pose.Length; i++ )
		{
			if ( string.Equals( render.Nodes[i].Name, physics.Nodes[node], StringComparison.OrdinalIgnoreCase ) )
			{
				var (t, q) = pose[i];
				return new Transform( (Vector3)t * Halo3Mount.WorldScale, new Rotation( q.X, q.Y, q.Z, q.W ) );
			}
		}
		return Transform.Zero;
	}

	static PhantomVolumes.Shape Shape( PhysicsPhantom phantom, Transform node )
	{
		const float s = Halo3Mount.WorldScale;
		Vector3 At( System.Numerics.Vector3 p ) => node.PointToWorld( (Vector3)p * s );
		return phantom.Kind switch
		{
			PhysicsPhantomShapeKind.Sphere => PhantomVolumes.Shape.Sphere( At( phantom.Center ), phantom.Radius * s ),
			PhysicsPhantomShapeKind.Pill => PhantomVolumes.Shape.Pill( At( phantom.Bottom ), At( phantom.Top ), phantom.Radius * s ),
			PhysicsPhantomShapeKind.Box => PhantomVolumes.Shape.Box( At( phantom.Center ),
				node.Rotation * new Rotation( phantom.Rotation.X, phantom.Rotation.Y, phantom.Rotation.Z, phantom.Rotation.W ), (Vector3)phantom.HalfExtents * s, phantom.Radius * s ),
			PhysicsPhantomShapeKind.Hull => PhantomVolumes.Shape.Hull( phantom.Points.Select( At ).ToList(), phantom.Radius * s ),
			_ => null,
		};
	}
}
