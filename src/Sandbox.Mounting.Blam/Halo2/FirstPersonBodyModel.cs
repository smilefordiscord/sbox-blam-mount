using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

// A player representation's first person body (FirstPersonBody) as a model on its third person unit's skeleton: the unit's bones in its order, under its names.
// Halo poses it with the unit's own node matrices, so a game bone merges it onto the unit's model (or copies its bones) and it follows the third person animations.
// Every region shows its first permutation, as Halo draws it; materials are the unit's kind, with its variants' change colours as material groups.
// Bones are bound in the body's own default pose, the way its vertices are stored.
static class FirstPersonBodyModel
{
	// Precomputed first-person body geometry, skeleton, markers and variant colours ready to commit on the main thread.
	public sealed class Prepared
	{
		public string Name;
		public string MaterialBase;
		public FirstPersonBody Body;
		public bool Camouflaged;
		public IReadOnlyList<string> Functions;
		public List<RenderModelBuilder.PreparedChoice> Choices;
		public RenderModelBuilder.PreparedVariantColors Variants;
		public string[] Bones;
		public Transform[] Bind;
		public List<RenderModelBuilder.PreparedMarker> Markers;
	}

	// Decodes a first-person body model into plain arrays off the main thread.
	public static Prepared Prepare( string name, FirstPersonBody body, float scale, bool camouflaged )
	{
		var model = body.Body;
		var materialBase = System.IO.Path.ChangeExtension( name, null );
		var functions = ShaderFunctions.Slots( model.Materials );
		var choices = new List<RenderModelBuilder.PreparedChoice>();
		var hasAnyPart = false;

		foreach ( var region in model.Regions.Where( r => r.Permutations.Count > 0 ) )
		{
			ModelParts.PrepareRegion( choices, model, region, [0], null, skinned: true,
				( permutation, section ) => RenderModelBuilder.ReadVertices( section, model, scale, permutation.HighestSection, permutation.HighestLevel, default ),
				decoded: ( _, _, _ ) => hasAnyPart = true );
		}

		if ( !hasAnyPart )
			return null;

		var variants = RenderModelBuilder.PrepareVariantColors( model, body.UnitModel );
		var bones = global::Blam.UniqueBoneNames.Of( body.Skeleton.Nodes.Select( n => n.Name ) );
		var bind = RenderModelBuilder.DefaultPose( model, scale );
		var markers = RenderModelBuilder.PrepareMarkers( model, bones, bind, scale );
		return new Prepared
		{
			Name = name,
			MaterialBase = materialBase,
			Body = body,
			Camouflaged = camouflaged,
			Functions = functions,
			Choices = choices,
			Variants = variants,
			Bones = bones,
			Bind = bind,
			Markers = markers,
		};
	}

	// Creates materials, meshes and the final s&box Model on the main thread from prepared data.
	public static Model BuildPrepared( Prepared prepared )
	{
		var builder = Model.Builder.WithName( prepared.Name );
		var materials = new Dictionary<int, Material>();
		var parts = new ModelParts( builder, prepared.MaterialBase, ModelLighting.Object, named: true, prepared.Camouflaged, grouped: false )
		{
			Functions = prepared.Functions,
		};

		var vertices = new List<Halo2SkinnedVertex>();
		foreach ( var choice in prepared.Choices )
		{
			parts.AddPreparedChoice( materials, choice, skinned: true,
				( _, drawnVertices, drawn ) =>
				{
					if ( drawn )
						vertices.AddRange( drawnVertices );
				} );
		}

		if ( parts.Count == 0 )
			return null;

		List<Material> variantMaterials = null;
		if ( prepared.Variants is not null )
			variantMaterials = RenderModelBuilder.ApplyVariantColors( builder, prepared.Body.Body, prepared.Variants, materials, parts.Used, prepared.MaterialBase, ModelLighting.Object, prepared.Camouflaged, parts.Functions );

		RenderModelBuilder.AddBones( builder, prepared.Body.Skeleton.Nodes, prepared.Bones, prepared.Bind, vertices );
		RenderModelBuilder.ApplyMarkers( builder, prepared.Markers );
		var built = builder.Create().HoldMaterials( variantMaterials is null ? parts.Used : parts.Used.Concat( variantMaterials ) );
		MovingObjectLights.RegisterModel( built, prepared.Name, firstPerson: false );
		return built;
	}

	public static Model Build( string name, FirstPersonBody body, float scale, bool camouflaged ) =>
		Prepare( name, body, scale, camouflaged ) is { } prepared ? BuildPrepared( prepared ) : null;
}

// Every player representation's first person body, noted when mounting and built when loaded: mount://halo2/<body render model path>.vmdl, and _camo.vmdl camouflaged (as CamoModelLoader's models).
// A body several representations share is built for the first of them, a multiplayer map's where there is one, as their units share a skeleton.
// Bodies Halo wouldn't draw on their unit (FirstPersonBody.Drawn) aren't registered.
sealed class FirstPersonBodies
{
	readonly Dictionary<string, (string MapPath, int Representation, bool Multiplayer, IReadOnlyList<string> Functions)> _bodies = new( StringComparer.OrdinalIgnoreCase );

	public void Collect( CacheFile cache )
	{
		var multiplayer = cache.Type is CacheType.Multiplayer or CacheType.Shared;
		foreach ( var body in FirstPersonBody.All( cache ) )
		{
			var name = ResourceName( body );
			if ( !body.Drawn || (_bodies.TryGetValue( name, out var found ) && (found.Multiplayer || !multiplayer)) )
				continue;

			_bodies[name] = (cache.FilePath, body.Representation, multiplayer, ShaderFunctions.Slots( body.Body.Materials ));
		}
	}

	public void Register( MountContext context )
	{
		foreach ( var (name, (mapPath, representation, _, functions)) in _bodies )
		{
			if ( functions.Count > 0 )
				DrivenParameters.RegisterSlots( context, name, functions );
			context.Add( ResourceType.Model, name, new FirstPersonBodyLoader( mapPath, representation, camouflaged: false ) );
			context.Add( ResourceType.Model, CamoModelLoader.ResourceName( name ), new FirstPersonBodyLoader( mapPath, representation, camouflaged: true ) );
		}
	}

	static string ResourceName( FirstPersonBody body ) => Halo2Mount.ResourcePath( body.Body.Tag.Path );
}

// Loads a first person body model, preparing geometry off the main thread and building on the main thread.
sealed class FirstPersonBodyLoader( string mapPath, int representation, bool camouflaged ) : Halo2Loader
{
	protected override bool PreparesOffMainThread => true;

	protected override object Prepare()
	{
		try
		{
			var body = FirstPersonBody.All( Host.GetCache( mapPath ) ).FirstOrDefault( b => b.Representation == representation );
			return body is null ? null : FirstPersonBodyModel.Prepare( Path, body, Halo2Mount.WorldScale, camouflaged );
		}
		catch ( Exception e )
		{
			Host.Logger.Warning( e, $"Couldn't build {Path}: {e.Message}" );
			return null;
		}
	}

	protected override object Build( object prepared )
	{
		try
		{
			return FirstPersonBodyModel.BuildPrepared( (FirstPersonBodyModel.Prepared)prepared );
		}
		catch ( Exception e )
		{
			Host.Logger.Warning( e, $"Couldn't build {Path}: {e.Message}" );
			return null;
		}
	}
}
