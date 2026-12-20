using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

// A map's object models with phantoms that move things (lifts, jump pads), as PhantomVolumes reads them: by the model's resource path, and a crate's physics model's path too.
static class ObjectPhantoms
{
	public static Dictionary<string, PhantomVolumes.Volume[]> Build( CacheFile cache )
	{
		var table = new Dictionary<string, PhantomVolumes.Volume[]>( StringComparer.OrdinalIgnoreCase );
		foreach ( var tag in cache.Tags )
		{
			if ( tag.Class != ModelTag.Class || tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) )
				continue;
			try
			{
				if ( Volumes( new ModelTag( tag ) ) is { Length: > 0 } volumes )
				{
					table[Halo2Mount.ModelPath( tag.Path )] = volumes;
					table[Halo2Mount.PhysicsModelPath( tag.Path )] = volumes;
				}
			}
			catch ( Exception e )
			{
				MccMount.Find<Halo2Mount>( "halo2" )?.Logger.Warning( e, $"{cache.Name}: couldn't read the phantoms of {tag.Path}: {e.Message}" );
			}
		}
		return table;
	}

	static PhantomVolumes.Volume[] Volumes( ModelTag model )
	{
		// Most models have no phantom types; that's two counts to read.
		var physicsTag = model.PhysicsModel;
		if ( !PhysicsModelTag.IsPhysicsModel( physicsTag ) || physicsTag.Cache.TagData.Count( physicsTag.Address + 0x28 ) == 0
			|| physicsTag.Cache.TagData.Count( physicsTag.Address + 0x108 ) == 0 )
			return null;

		var plan = PhysicsModelPlan.For( model );
		var render = model.RenderModel is { Address: not 0 } r ? new RenderModelTag( r ) : null;
		var types = plan.PhysicsModel.PhantomTypes;
		var volumes = new List<PhantomVolumes.Volume>();
		foreach ( var phantom in plan.Phantoms )
		{
			if ( phantom.PhantomType < 0 || phantom.PhantomType >= types.Count || !types[phantom.PhantomType].Moves || Shape( phantom.Shape ) is not { } shape )
				continue;
			var type = types[phantom.PhantomType];
			volumes.Add( new PhantomVolumes.Volume( shape, type, MarkerLocal( render, type.Marker ) ) );
		}
		return volumes.ToArray();
	}

	static Transform? MarkerLocal( RenderModelTag render, string marker )
	{
		if ( render is null || string.IsNullOrEmpty( marker ) || render.FindMarker( marker ) is not var (rotation, translation) )
			return null;
		return new Transform( (Vector3)translation * Halo2Mount.WorldScale, new Rotation( rotation.X, rotation.Y, rotation.Z, rotation.W ) );
	}

	static PhantomVolumes.Shape Shape( PhysicsModelShape shape )
	{
		const float s = Halo2Mount.WorldScale;
		return shape.Kind switch
		{
			PhysicsModelShapeKind.Sphere => PhantomVolumes.Shape.Sphere( (Vector3)shape.Center * s, shape.Radius * s ),
			PhysicsModelShapeKind.Pill => PhantomVolumes.Shape.Pill( (Vector3)shape.Bottom * s, (Vector3)shape.Top * s, shape.Radius * s ),
			PhysicsModelShapeKind.Box => PhantomVolumes.Shape.Box( (Vector3)shape.Center * s, new Rotation( shape.Rotation.X, shape.Rotation.Y, shape.Rotation.Z, shape.Rotation.W ),
				(Vector3)shape.HalfExtents * s, shape.ConvexRadius * s ),
			PhysicsModelShapeKind.Hull => PhantomVolumes.Shape.Hull( shape.Points.Select( p => (Vector3)p * s ).ToList(), shape.ConvexRadius * s ),
			_ => null,
		};
	}
}
