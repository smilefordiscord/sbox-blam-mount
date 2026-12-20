using Blam.Halo2;
using Blam.Halo2.Tags;
using Blam.Vehicles;
using HaloWeapons;

namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// Halo 2 (classic graphics), from <c>halo2/h2_maps_win64_dx11</c> in MCC.
/// </summary>
public sealed class Halo2Mount : MccMount
{
	public override string Ident => "halo2";
	public override string Title => "Halo 2";
	protected override string GameFolder => "halo2";

	/// <summary>
	/// Cache files beside the scenario maps that aren't scenarios. Nothing in MCC's maps points into
	/// single_player_shared.map; shared.map holds the tags every multiplayer map shares.
	/// </summary>
	static readonly HashSet<string> ResourceMapNames = new( StringComparer.OrdinalIgnoreCase ) { "shared", "single_player_shared" };

	internal TextureFile Textures { get; private set; }

	/// <summary>
	/// The sound tags as sound events and files, or null without the sample files.
	/// </summary>
	internal Halo2Sounds Sounds { get; private set; }

	string _sharedPath;
	readonly CacheFiles<CacheFile> _caches;
	SandboxVehicles.HavokSources _vehicles;

	// The font the weapon icons take their glyphs from (Halo2Fonts.WeaponGlyphFont), read on first use.
	internal FontFile WeaponGlyphFont
	{
		get
		{
			lock ( _weaponGlyphFontLock )
			{
				if ( !_weaponGlyphFontRead )
				{
					_weaponGlyphFont = Halo2Fonts.WeaponGlyphFont( GameDirectory );
					_weaponGlyphFontRead = true;
				}
				return _weaponGlyphFont;
			}
		}
	}

	readonly object _weaponGlyphFontLock = new();
	FontFile _weaponGlyphFont;
	bool _weaponGlyphFontRead;

	public Halo2Mount() => _caches = new( this );

	protected override Task MountGame( MountContext context )
	{
		var mapsDirectory = System.IO.Path.Combine( GameDirectory, "h2_maps_win64_dx11" );
		var sharedPath = System.IO.Path.Combine( mapsDirectory, "shared.map" );
		var texturesPath = System.IO.Path.Combine( mapsDirectory, "textures.dat" );
		if ( !File.Exists( sharedPath ) || !File.Exists( texturesPath ) )
		{
			Log.Warning( $"Couldn't find shared.map and textures.dat in {mapsDirectory}" );
			return Task.CompletedTask;
		}

		Textures = new TextureFile( texturesPath );
		_sharedPath = sharedPath;

		// The engine's periodic function shapes (flickering lights...), from the install's halo2.dll.
		if ( !global::Blam.Halo2.PeriodicTables.TryLoad( System.IO.Path.Combine( GameDirectory, "halo2.dll" ) ) )
			Log.Warning( "Couldn't read the periodic function tables from halo2.dll; using approximations" );
		var shared = GetCache( sharedPath );

		// Multiplayer maps take most of their tags from shared.map; the first map to contain a tag provides it.
		var registeredTextures = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		RegisterBitmaps( context, shared, registeredTextures );
		var models = new Dictionary<string, (string MapPath, uint Id, int Variants)>( StringComparer.OrdinalIgnoreCase );
		var modelFunctions = new Dictionary<string, IReadOnlyList<string>>( StringComparer.OrdinalIgnoreCase );
		var physicsModels = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var meshHullModels = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		_vehicles = new();
		FindModels( shared, models, modelFunctions, physicsModels, meshHullModels );
		var overlays = new ModelOverlayMaterials();
		overlays.Find( shared );
		var animationData = new Halo2AnimationData();
		animationData.Collect( shared );
		var firstPerson = new FirstPersonViews();
		firstPerson.Collect( shared );
		var firstPersonBodies = new FirstPersonBodies();
		firstPersonBodies.Collect( shared );
		var tagData = new TagDataResources();
		tagData.Collect( shared );
		Sounds = Halo2Sounds.Open( mapsDirectory, Log );
		Sounds?.Register( context, shared, Log );
		Halo2Surfaces.Register( context, shared, Sounds );
		var registeredEffects = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		Halo2Effects.Register( context, shared, Sounds, registeredEffects );
		LightVolumeModels.Register( context, shared, registeredEffects );
		LensFlareModels.Register( context, shared, registeredEffects );
		ExplosiveBarrelCatalog.AddRange( global::Blam.Halo2.ExplosiveBarrelReader.Read( shared ), preferred: true );
		DestructiblePropCatalog.AddRange( global::Blam.Halo2.DestructiblePropReader.Read( shared ), preferred: true );

		var sandboxWeapons = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var playerModels = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		PlayerModels.Register( context, Ident, shared, playerModels );
		foreach ( var mapPath in System.IO.Directory.EnumerateFiles( mapsDirectory, "*.map" ).Order() )
		{
			if ( ResourceMapNames.Contains( System.IO.Path.GetFileNameWithoutExtension( mapPath ) ) )
				continue;

			try
			{
				using var cache = CacheFile.Open( mapPath, shared );
				RegisterBitmaps( context, cache, registeredTextures );
				FindModels( cache, models, modelFunctions, physicsModels, meshHullModels );
				overlays.Find( cache );
				animationData.Collect( cache );
				firstPerson.Collect( cache );
				firstPersonBodies.Collect( cache );
				tagData.Collect( cache );
				Sounds?.Register( context, cache, Log );
				Halo2Effects.Register( context, cache, Sounds, registeredEffects );
				LightVolumeModels.Register( context, cache, registeredEffects );
				LensFlareModels.Register( context, cache, registeredEffects );
				ExplosiveBarrelCatalog.AddRange( global::Blam.Halo2.ExplosiveBarrelReader.Read( cache ), preferred: cache.Type == CacheType.Multiplayer );
				DestructiblePropCatalog.AddRange( global::Blam.Halo2.DestructiblePropReader.Read( cache ), preferred: cache.Type == CacheType.Multiplayer );
				RegisterSandboxWeapons( context, cache, sandboxWeapons );
				PlayerModels.Register( context, Ident, cache, playerModels );

				if ( cache.Type != CacheType.MainMenu )
					context.Add( ResourceType.Scene, $"maps/{cache.Name}", new ScenarioSceneLoader( mapPath ) );
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Skipping {mapPath}: {e.Message}" );
			}
		}

		foreach ( var (path, (mapPath, id, _)) in models )
		{
			if ( modelFunctions.TryGetValue( path, out var functions ) )
				DrivenParameters.RegisterSlots( context, path, functions );
			context.Add( ResourceType.Model, path, new RenderModelLoader( mapPath, id, meshHulls: meshHullModels.Contains( path ) ) );
			context.Add( ResourceType.Model, CamoModelLoader.ResourceName( path ), new CamoModelLoader( mapPath, id ) );
			if ( physicsModels.Contains( path ) )
				context.Add( ResourceType.Model, PhysicsModelName( path ), new RenderModelLoader( mapPath, id, physics: true ) );
		}
		overlays.Register( context );
		animationData.Register( context );
		firstPerson.Register( context );
		firstPersonBodies.Register( context );
		var fontTable = Halo2Fonts.Table( GameDirectory );
		Halo2Fonts.Register( context, GameDirectory, fontTable );
		tagData.Register( context, sharedPath, fontTable );
		HaloWeapons.SandboxEquipment.RegisterHalo2( context );
		HavokVehicleCatalog.RegisterReader( Ident, ReadVehicleDefinition );
		DeviceCatalog.RegisterReader( Ident, ReadDevices );
		_vehicles.Register( context, Ident, SandboxVehicles.Halo2 );
		Halo2ParticleWorld.Watch();
		HaloMotionBlurScene.Watch();

		// Crates and bipeds spawn with Halo's physics.
		ShowInSpawnMenus( models.Keys.Select( x => physicsModels.Contains( x ) ? PhysicsModelName( x ) : x ) );

		IsMounted = true;
		return Task.CompletedTask;
	}

	// A map's doors, switches, elevators and bridges (DeviceCatalog).
	global::Blam.DeviceMapData ReadDevices( string mapName )
	{
		if ( !IsActive || IsClosed )
			return null;

		try
		{
			return Read( () => GetMap( mapName ) is { } cache ? global::Blam.Halo2.DeviceReader.Read( cache ) : null );
		}
		catch ( Exception e )
		{
			Logger.Warning( e, $"DeviceCatalog: couldn't read Halo 2 devices for {mapName}: {e.Message}" );
			return null;
		}
	}

	static void RegisterBitmaps( MountContext context, CacheFile cache, HashSet<string> registered )
	{
		foreach ( var tag in cache.Tags )
		{
			if ( tag.Class != BitmapTag.Class || string.IsNullOrEmpty( tag.Path ) || tag.Cache != cache )
				continue;

			if ( !registered.Add( ResourcePath( tag.Path ) ) )
				continue;

			var bitmapTag = new BitmapTag( tag );
			var loaders = new BitmapTextureLoader[bitmapTag.Bitmaps.Count];
			foreach ( var bitmap in bitmapTag.Bitmaps )
			{
				if ( !BitmapTextureLoader.IsSupported( bitmap ) )
					continue;

				loaders[bitmap.Index] = new BitmapTextureLoader( bitmap );
				context.Add( ResourceType.Texture, TextureName( tag.Path, bitmap.Index ), loaders[bitmap.Index] );
			}

			RegisterFrames( context, bitmapTag, loaders );
		}
	}

	// Registers every sequence frame on its own (FrameTextureName): a sprite cropped out of its page, or a sequence's bitmap.
	// The HUD picks images by bitmap, sequence and frame, so this gives a game one name for all of them.
	// Nothing is decoded until it's loaded.
	static void RegisterFrames( MountContext context, BitmapTag bitmapTag, BitmapTextureLoader[] loaders )
	{
		var tagPath = bitmapTag.Tag.Path;
		for ( var s = 0; s < bitmapTag.Sequences.Count; s++ )
		{
			var sequence = bitmapTag.Sequences[s];
			if ( sequence.Sprites.Count > 0 )
			{
				for ( var i = 0; i < sequence.Sprites.Count; i++ )
				{
					var sprite = sequence.Sprites[i];
					if ( sprite.BitmapIndex < 0 || sprite.BitmapIndex >= bitmapTag.Bitmaps.Count )
						continue;

					var page = bitmapTag.Bitmaps[sprite.BitmapIndex];
					if ( SpriteFrameLoader.CanCrop( page ) )
						context.Add( ResourceType.Texture, FrameTextureName( tagPath, s, i ), new SpriteFrameLoader( page, sprite.GetPixelRect( page ) ) );
				}
			}
			else
			{
				for ( var i = 0; i < sequence.BitmapCount; i++ )
				{
					var index = sequence.FirstBitmapIndex + i;
					if ( index >= 0 && index < loaders.Length && loaders[index] is not null )
						context.Add( ResourceType.Texture, FrameTextureName( tagPath, s, i ), new FrameTextureLoader( loaders[index] ) );
				}
			}
		}
	}

	/// <summary>
	/// Every model tag (<c>hlmt</c>) to register as <c>mount://halo2/&lt;hlmt path&gt;.vmdl</c> (see
	/// <see cref="RenderModelBuilder"/> for why per hlmt and not per render model). Campaign maps leave out the
	/// variants they don't use (the marine's has 20 in 00a_introduction, 6 in 08b_deltacontrol), so the copy
	/// with the most variants provides it, the first of those.
	/// </summary>
	// Also notes each model's function slots (ShaderFunctions), where its shaders follow any, and the models with Halo's physics.
	// Those are crates' models, weapons' with a physics model, and for their ragdolls every biped's with one.
	// Halo 2's multiplayer weapons as Sandbox weapons (HaloWeapons.SandboxWeapons), each from the first map that has it.
	void RegisterSandboxWeapons( MountContext context, CacheFile cache, HashSet<string> registered )
	{
		foreach ( var entry in HaloWeapons.SandboxWeapons.Halo2 )
		{
			if ( registered.Contains( entry.Tag ) )
				continue;

			var path = HaloWeapons.SandboxWeapons.CachePath( entry.Tag );
			var tag = cache.Tags.FirstOrDefault( t => t.Class.ToString() == "weap" && t.Address != 0 && string.Equals( t.Path, path, StringComparison.OrdinalIgnoreCase ) );
			if ( tag is null || !ObjectTag.IsObject( tag ) || new ObjectTag( tag ).Model is not { Address: not 0 } model || string.IsNullOrEmpty( model.Path ) )
				continue;

			registered.Add( entry.Tag );
			var icon = WeaponGlyph.CodePoint( cache, tag ) is { } codePoint ? new WeaponIconLoader( codePoint ) : null;
			HaloWeapons.SandboxWeapons.Register<HaloWeapons.Halo2Weapon>( context, entry, $"mount://{Ident}/{ResourcePath( model.Path )}.vmdl", icon );
		}
	}

	internal HavokVehicleDefinition ReadVehicleDefinition( string tagPath, string variant = null )
	{
		if ( string.IsNullOrEmpty( tagPath ) || IsClosed ) return null;
		return Read( () =>
		{
			if ( _vehicles?.Find( tagPath ) is not { } source ) return null;
			var tag = GetCache( source.MapPath ).GetTag( source.TagId );
			return global::Blam.Halo2.VehicleReader.Read( tag, variant );
		} );
	}

	void FindModels( CacheFile cache, Dictionary<string, (string MapPath, uint Id, int Variants)> models, Dictionary<string, IReadOnlyList<string>> functions,
		HashSet<string> physicsModels, HashSet<string> meshHullModels )
	{
		foreach ( var tag in cache.Tags )
		{
			if ( tag.Cache == cache && ObjectTag.IsObject( tag ) )
			{
				var obje = new ObjectTag( tag );
				if ( tag.Class == VehicleClass && !string.IsNullOrEmpty( tag.Path ) && cache.Type != CacheType.MainMenu )
				{
					// shared.map is scanned first, then multiplayer takes precedence over campaign copies.
					var preview = obje.Model is { Address: not 0, Path.Length: > 0 } model ? ModelPath( model.Path ) : null;
					_vehicles.Add( tag.Path, cache.FilePath, tag.Id, preview, preferred: cache.Type is CacheType.Shared or CacheType.Multiplayer );
				}

				var shape = new MovingObjectLights.ObjectShape( obje.BoundingOffset, obje.BoundingRadius, obje.Type, obje.SearchesCardinalDirections );
				if ( !string.IsNullOrEmpty( tag.Path ) )
					MovingObjectLights.RegisterObjectShape( ResourcePath( tag.Path ), shape );

				if ( obje.Model is { Address: not 0 } objectModel )
				{
					var modelPath = ResourcePath( objectModel.Path );
					if ( !string.IsNullOrEmpty( modelPath ) )
						MovingObjectLights.RegisterObjectShape( modelPath, shape );

					if ( tag.Class == MachineTag.Class )
						RenderModelBuilder.MarkMachineModel( modelPath );

					// Vehicles use the normal model's coll hulls, with render hulls only when coll is missing.
					if ( tag.Class == VehicleClass && objectModel.Class == ModelTag.Class )
					{
						if ( !CollisionModelTag.IsCollisionModel( new ModelTag( objectModel ).CollisionModel ) )
							meshHullModels.Add( modelPath );
					}
					else if ( tag.Class == CrateClass )
						physicsModels.Add( modelPath );
					// Bipeds ragdoll from their physics model, campaign-only characters included.
					else if ( tag.Class == BipedClass && objectModel.Class == ModelTag.Class && PhysicsModelTag.IsPhysicsModel( new ModelTag( objectModel ).PhysicsModel ) )
						physicsModels.Add( modelPath );
					else if ( tag.Class == WeaponClass && objectModel.Class == ModelTag.Class )
					{
						var hlmt = new ModelTag( objectModel );
						if ( PhysicsModelTag.IsPhysicsModel( hlmt.PhysicsModel ) )
							physicsModels.Add( modelPath );
						else if ( !CollisionModelTag.IsCollisionModel( hlmt.CollisionModel ) )
							meshHullModels.Add( modelPath );
					}
				}
			}

			if ( tag.Class != ModelTag.Class || string.IsNullOrEmpty( tag.Path ) || tag.Cache != cache || tag.Address == 0 )
				continue;

			var path = ResourcePath( tag.Path );
			var variants = ModelTag.VariantCount( tag );
			if ( !models.TryGetValue( path, out var found ) || variants > found.Variants )
			{
				models[path] = (cache.FilePath, tag.Id, variants);
				var renderModel = new ModelTag( tag ).RenderModel;
				var slots = renderModel is { Address: not 0 } && renderModel.Class == RenderModelTag.Class ? ShaderFunctions.Slots( new RenderModelTag( renderModel ).Materials ) : [];
				if ( slots.Count > 0 )
					functions[path] = slots;
				else
					functions.Remove( path );
			}
		}
	}

	/// <summary>
	/// The resource path of an object model (an <c>hlmt</c>'s path).
	/// </summary>
	internal static string ModelPath( string tagPath ) => $"mount://halo2/{ResourcePath( tagPath )}.vmdl";

	static readonly global::Blam.TagClass CrateClass = new( "bloc" );
	static readonly global::Blam.TagClass BipedClass = new( "bipd" );
	static readonly global::Blam.TagClass WeaponClass = new( "weap" );
	static readonly global::Blam.TagClass VehicleClass = new( "vehi" );

	// A crate's, biped's or weapon's model with Halo's physics (PhysicsModelBodies), by its model's resource name, and its resource path.
	internal static string PhysicsModelName( string modelResource ) => $"{modelResource}_physics";

	internal static string PhysicsModelPath( string tagPath ) => $"mount://halo2/{PhysicsModelName( ResourcePath( tagPath ) )}.vmdl";

	/// <summary>
	/// The cache file of a map by name (lockout), or null if there's none.
	/// </summary>
	internal CacheFile GetMap( string name )
	{
		var path = System.IO.Path.Combine( GameDirectory, "h2_maps_win64_dx11", $"{name}.map" );
		return File.Exists( path ) ? GetCache( path ) : null;
	}

	/// <summary>
	/// An opened cache file, kept open for loaders. Multiplayer maps open with shared.map.
	/// </summary>
	internal CacheFile GetCache( string mapPath ) => _caches.Get( mapPath, path =>
		CacheFile.Open( path, string.Equals( path, _sharedPath, StringComparison.OrdinalIgnoreCase ) ? null : GetCache( _sharedPath ) ) );

	protected override void ShutdownGame()
	{
		HavokVehicleCatalog.Clear( Ident );
		ExplosiveBarrelCatalog.Clear( Ident );
		DestructiblePropCatalog.Clear( Ident );
		DeviceCatalog.Clear( Ident );
		Halo2ParticleLibrary.Clear();
		ForgetSceneModels();
	}

	protected override void CloseFiles()
	{
		Textures?.Dispose();
		Textures = null;
		Sounds?.Dispose();
		Sounds = null;
		lock ( _weaponGlyphFontLock )
		{
			_weaponGlyphFont = null;
			_weaponGlyphFontRead = false;
		}
		_caches.Close();
		_vehicles = null;
	}
}
