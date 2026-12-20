using System.Text;
using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

// A weapon's first person view model for the multiplayer Spartan (FirstPersonWeapon): the hands and the weapon's first person model on one skeleton.
// The bones are the first person graph's nodes, its animations the sequences, named as Halo names them ("first_person:idle", "first_person:dual:fire_1:var0").
// The origin is the camera, x forward and z up, as Halo poses the graph: parent it to the camera with no offset.
// "camera_control" is a bone of its own that some animations move (melee, reloads); it rests at the origin.
// Overlays and replacements are baked over the first frame of their weapon class's idle, so each plays on its own.
// Bones are bound in each model's own default pose, the way the vertices are stored.
static class FirstPersonModel
{
	// Precomputed first-person view geometry, skeleton, markers and animations ready to commit on the main thread.
	public sealed class Prepared
	{
		public string Name;
		public string MaterialBase;
		public FirstPersonSkeleton Skeleton;
		public bool Camouflaged;
		public IReadOnlyList<string> Functions;
		public List<RenderModelBuilder.PreparedChoice> HandsChoices;
		public List<RenderModelBuilder.PreparedChoice> WeaponChoices;
		public string[] Names;
		public Transform[] Bind;
		public List<RenderModelBuilder.PreparedMarker> Markers;
		public List<Halo2ModelAnimations.PreparedAnimation> Animations;
	}

	// Decodes hands, weapon geometry, markers and first-person animations off the main thread.
	public static Prepared Prepare( string name, FirstPersonSkeleton skeleton, float scale, bool camouflaged )
	{
		var functions = FirstPersonViews.Functions( skeleton );
		var handsChoices = new List<RenderModelBuilder.PreparedChoice>();
		var weaponChoices = new List<RenderModelBuilder.PreparedChoice>();
		var hasAnyPart = false;
		PrepareModel( handsChoices, skeleton.HandsModel, skeleton.HandsBones, scale, arms: true, () => hasAnyPart = true );
		PrepareModel( weaponChoices, skeleton.WeaponModel, skeleton.WeaponBones, scale, arms: false, () => hasAnyPart = true );
		if ( !hasAnyPart )
			return null;

		var names = global::Blam.UniqueBoneNames.Of( skeleton.Nodes.Select( n => n.Name ) );
		var bind = skeleton.Bind.Select( b => new Transform( (Vector3)b.Translation * scale, new Rotation( b.Rotation.X, b.Rotation.Y, b.Rotation.Z, b.Rotation.W ) ) ).ToArray();

		// The weapon's markers first ("primary_trigger", "left_hand" where the left hand holds it), then the hands' under names left.
		var taken = new HashSet<string>( names, StringComparer.OrdinalIgnoreCase );
		var markers = RenderModelBuilder.PrepareMarkers( skeleton.WeaponModel, skeleton.WeaponBones.Select( b => names[b] ).ToArray(), skeleton.WeaponBones.Select( b => bind[b] ).ToArray(), scale, taken );
		markers.AddRange( RenderModelBuilder.PrepareMarkers( skeleton.HandsModel, skeleton.HandsBones.Select( b => names[b] ).ToArray(), skeleton.HandsBones.Select( b => bind[b] ).ToArray(), scale, taken ) );

		var set = skeleton.Animations();
		var animations = Halo2ModelAnimations.Prepare( set, scale, entry => skeleton.BasePose( set, entry ) );
		return new Prepared
		{
			Name = name,
			MaterialBase = System.IO.Path.ChangeExtension( name, null ),
			Skeleton = skeleton,
			Camouflaged = camouflaged,
			Functions = functions,
			HandsChoices = handsChoices,
			WeaponChoices = weaponChoices,
			Names = names,
			Bind = bind,
			Markers = markers,
			Animations = animations,
		};
	}

	// Creates materials, meshes and the final s&box Model on the main thread from prepared data.
	public static Model BuildPrepared( Prepared prepared )
	{
		var builder = Model.Builder.WithName( prepared.Name );
		var parts = new ModelParts( builder, prepared.MaterialBase, ModelLighting.Object, named: false, prepared.Camouflaged, grouped: true )
		{
			Functions = prepared.Functions,
		};
		var vertices = new List<Halo2SkinnedVertex>();

		void Commit( List<RenderModelBuilder.PreparedChoice> choices )
		{
			var materials = new Dictionary<int, Material>();
			foreach ( var choice in choices )
			{
				parts.AddPreparedChoice( materials, choice, skinned: true,
					( index, drawnVertices, drawn ) =>
					{
						if ( index == 0 && drawn )
							vertices.AddRange( drawnVertices );
					} );
			}
		}

		Commit( prepared.HandsChoices );
		Commit( prepared.WeaponChoices );
		if ( parts.Count == 0 )
			return null;

		for ( var lod = 1; lod < 8; lod++ )
			builder.WithLodDistance( lod, RenderModelBuilder.NeverSwitchDistance );

		RenderModelBuilder.AddBones( builder, prepared.Skeleton.Nodes, prepared.Names, prepared.Bind, vertices );
		RenderModelBuilder.ApplyMarkers( builder, prepared.Markers );
		Halo2ModelAnimations.Apply( builder, prepared.Animations );
		var built = builder.Create().HoldMaterials( parts.Used );
		MovingObjectLights.RegisterModel( built, prepared.Name, firstPerson: true );
		return built;
	}

	public static Model Build( string name, FirstPersonSkeleton skeleton, float scale, bool camouflaged ) =>
		Prepare( name, skeleton, scale, camouflaged ) is { } prepared ? BuildPrepared( prepared ) : null;

	// A model's regions at their first permutation, skinned to the skeleton's bones.
	// The hands' regions ("left" and "right", an arm each) are body groups that can show "none": the right arm alone is what a dual wielded weapon's own hand needs.
	static void PrepareModel( List<RenderModelBuilder.PreparedChoice> output, RenderModelTag model, IReadOnlyList<int> bones, float scale, bool arms, Action onPart )
	{
		foreach ( var region in model.Regions.Where( r => r.Permutations.Count > 0 ) )
		{
			var group = arms ? new RegionChoices( region.Index, region.Name, [0, -1] ) : null;
			ModelParts.PrepareRegion( output, model, region, group?.Permutations ?? [0], group, skinned: true,
				( permutation, section ) => OnBones( RenderModelBuilder.ReadVertices( section, model, scale, permutation.HighestSection, permutation.HighestLevel, default ), bones ),
				decoded: ( _, _, _ ) => onPart() );
		}
	}

	// Vertices weighted to a model's nodes, weighted to their bones instead.
	static List<Halo2SkinnedVertex> OnBones( List<Halo2SkinnedVertex> vertices, IReadOnlyList<int> bones )
	{
		for ( var i = 0; i < vertices.Count; i++ )
		{
			var v = vertices[i];
			v.BlendIndices = new Color32( (byte)bones[v.BlendIndices.r], (byte)bones[v.BlendIndices.g], (byte)bones[v.BlendIndices.b], (byte)bones[v.BlendIndices.a] );
			vertices[i] = v;
		}

		return vertices;
	}
}

// Every multiplayer weapon's first person view, noted when mounting and built when loaded:
// mount://halo2/<weapon path>_fp.vmdl (FirstPersonModel), _fp_camo.vmdl camouflaged (as CamoModelLoader's models),
// and its animation data (AnimationDataExport): anims/<weapon path>_fp.json and anims/<weapon path>_fp/<animation name, ':' as '/'>.json.
sealed class FirstPersonViews
{
	readonly Dictionary<string, (string MapPath, uint Id, string[] Animations)> _weapons = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<(string MapPath, uint Id), (FirstPersonSkeleton Skeleton, ModelAnimationSet Set)> _sets = new();
	readonly Dictionary<string, IReadOnlyList<string>> _functions = new( StringComparer.OrdinalIgnoreCase );

	// The function slots of a weapon's first person view: those its hands' and its first person model's shaders follow.
	public static IReadOnlyList<string> Functions( FirstPersonSkeleton skeleton ) =>
		ShaderFunctions.Slots( skeleton.HandsModel.Materials.Concat( skeleton.WeaponModel.Materials ) );

	// Notes a map's weapons with a first person view (the first map to have a weapon provides it).
	public void Collect( CacheFile cache )
	{
		foreach ( var tag in cache.Tags )
		{
			if ( !FirstPersonWeapon.IsWeapon( tag ) || string.IsNullOrEmpty( tag.Path ) || tag.Cache != cache )
				continue;

			var name = AnimationDataExport.FirstPersonName( tag );
			if ( _weapons.ContainsKey( name ) || FirstPersonWeapon.Find( tag ) is not { } weapon || FirstPersonSkeleton.Create( weapon ) is not { } skeleton )
				continue;

			_weapons[name] = (cache.FilePath, tag.Id, AnimationDataExport.FirstPersonAnimationResources( skeleton, skeleton.Animations() ));
			if ( Functions( skeleton ) is { Count: > 0 } functions )
				_functions[name] = functions;
		}
	}

	public void Register( MountContext context )
	{
		foreach ( var (name, (mapPath, id, animations)) in _weapons )
		{
			context.Add( ResourceType.Model, name, new FirstPersonModelLoader( mapPath, id, camouflaged: false ) );
			if ( _functions.TryGetValue( name, out var functions ) )
				DrivenParameters.RegisterSlots( context, name, functions );
			context.Add( ResourceType.Model, CamoModelLoader.ResourceName( name ), new FirstPersonModelLoader( mapPath, id, camouflaged: true ) );
			context.Add( ResourceType.Text, $"anims/{name}.json", new GraphJsonLoader( this, mapPath, id ) );
			for ( var i = 0; i < animations.Length; i++ )
				context.Add( ResourceType.Text, animations[i], new AnimationJsonLoader( this, mapPath, id, i ) );
		}
	}

	// A weapon's skeleton and animations for its documents, read once.
	(FirstPersonSkeleton Skeleton, ModelAnimationSet Set) Get( Halo2Mount mount, string mapPath, uint id )
	{
		lock ( _sets )
		{
			if ( !_sets.TryGetValue( (mapPath, id), out var found ) )
			{
				var skeleton = Skeleton( mount, mapPath, id );
				_sets[(mapPath, id)] = found = (skeleton, skeleton?.Animations());
			}

			return found;
		}
	}

	public static FirstPersonSkeleton Skeleton( Halo2Mount mount, string mapPath, uint id ) =>
		FirstPersonWeapon.Find( mount.GetCache( mapPath ).GetTag( id ) ) is { } weapon ? FirstPersonSkeleton.Create( weapon ) : null;

	sealed class GraphJsonLoader( FirstPersonViews views, string mapPath, uint id ) : Halo2Loader
	{
		protected override object Load()
		{
			var (skeleton, set) = views.Get( Host, mapPath, id );
			if ( skeleton is null )
				return null;

			lock ( set )
				return Encoding.UTF8.GetString( AnimationDataExport.FirstPersonGraph( skeleton, set ) );
		}
	}

	sealed class AnimationJsonLoader( FirstPersonViews views, string mapPath, uint id, int index ) : Halo2Loader
	{
		protected override object Load()
		{
			var (skeleton, set) = views.Get( Host, mapPath, id );
			if ( skeleton is null || index >= set.Animations.Count )
				return null;

			try
			{
				lock ( set )
					return Encoding.UTF8.GetString( AnimationDataExport.FirstPersonAnimation( skeleton, set, index, Halo2Mount.WorldScale ) );
			}
			catch ( Exception e )
			{
				Host.Logger.Warning( $"{Path}: {e.Message}" );
				return null;
			}
		}
	}
}

// Loads a weapon's first person view model, preparing geometry and animations off the main thread.
sealed class FirstPersonModelLoader( string mapPath, uint weaponId, bool camouflaged ) : Halo2Loader
{
	protected override bool PreparesOffMainThread => true;

	protected override object Prepare()
	{
		try
		{
			var skeleton = FirstPersonViews.Skeleton( Host, mapPath, weaponId );
			return skeleton is null ? null : FirstPersonModel.Prepare( Path, skeleton, Halo2Mount.WorldScale, camouflaged );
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
			return FirstPersonModel.BuildPrepared( (FirstPersonModel.Prepared)prepared );
		}
		catch ( Exception e )
		{
			Host.Logger.Warning( e, $"Couldn't build {Path}: {e.Message}" );
			return null;
		}
	}
}
