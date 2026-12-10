using Blam.Audio;
using Blam.Halo1;
using Blam.Halo1.Tags;
using Blam.Tests.Support;

namespace Blam.Tests.Tier2;

// Halo CE: every tag a typed reader handles, the bitmaps' pixels, every sound's bank samples, the models' vertices and triangles, the BSPs and the level's generated visibility.
public sealed class Halo1Snapshot : IGameSnapshot
{
	// Files beside the scenario maps that aren't scenarios, as HaloCeMount skips them.
	static readonly HashSet<string> ResourceMaps = new( StringComparer.OrdinalIgnoreCase ) { "bitmaps", "sounds", "loc" };

	static readonly TagClass ShaderTransparent = new( "sotr" );

	// Tag class, reader; a class matches tags of that class or inheriting from it.
	static readonly (string Class, Func<CacheFile, TagEntry, object> Read)[] Readers =
	[
		("bitm", ( c, t ) => new BitmapTag( c, t )),
		("coll", ( c, t ) => new CollisionModelTag( c, t )),
		("cont", ( c, t ) => new ContrailTag( c, t )),
		("deca", ( c, t ) => new DecalTag( c, t )),
		("dobc", ( c, t ) => new DetailObjectCollectionTag( c, t )),
		("proj", ( c, t ) => new ProjectileTag( c, t )),
		("weap", ( c, t ) => new WeaponEffectsTag( c, t )),
		("effe", ( c, t ) => new EffectTag( c, t )),
		("flag", ( c, t ) => new FlagTag( c, t )),
		("fog ", ( c, t ) => new FogTag( c, t )),
		("font", ( c, t ) => new FontTag( c, t )),
		("mod2", ( c, t ) => new GbxModelTag( c, t )),
		("itmc", ( c, t ) => new ItemCollectionTag( c, t )),
		("lens", ( c, t ) => new LensFlareTag( c, t )),
		("ligh", ( c, t ) => new LightTag( c, t )),
		("mgs2", ( c, t ) => new LightVolumeTag( c, t )),
		("elec", ( c, t ) => new LightningTag( c, t )),
		("lsnd", ( c, t ) => new LoopingSoundTag( c, t )),
		("snde", ( c, t ) => new SoundEnvironmentTag( c, t )),
		("antr", ( c, t ) => new ModelAnimationsTag( c, t )),
		("sky ", ( c, t ) => new SkyTag( c, t )),
		("part", ( c, t ) => new ParticleTag( c, t )),
		("pctl", ( c, t ) => new ParticleSystemTag( c, t )),
		("phys", ( c, t ) => new PhysicsTag( c, t )),
		("scnr", ( c, t ) => new ScenarioTag( c, t )),
		("senv", ( c, t ) => new ShaderEnvironmentTag( c, t )),
		("sgla", ( c, t ) => new ShaderGlassTag( c, t )),
		("soso", ( c, t ) => new ShaderModelTag( c, t )),
		("smet", ( c, t ) => new ShaderTransparentMeterTag( c, t )),
		("spla", ( c, t ) => new ShaderTransparentPlasmaTag( c, t )),
		("swat", ( c, t ) => new ShaderWaterTag( c, t )),
		("snd!", ( c, t ) => new SoundTag( c, t )),
		("rain", ( c, t ) => new WeatherParticleSystemTag( c, t )),
		("pphy", ( c, t ) => new PointPhysicsTag( c, t )),
	];

	// Per-object readers, run on every object tag.
	static readonly (string Name, Func<CacheFile, TagEntry, object> Read)[] ObjectReaders =
	[
		("attachments", ( c, t ) => ObjectAttachments.Read( c, t )),
		("change_colors", ( c, t ) => ObjectChangeColors.Read( c, t )),
		("functions", ( c, t ) => ObjectFunctions.Read( c, t )),
		("function_rest", ( c, t ) => ObjectFunctions.RestState( c, t )),
	];

	readonly string _maps;
	readonly ResourceMap _bitmaps;
	readonly SoundBankIndex _sounds;
	readonly Memo<(string Bank, int Sample)> _samples = new();

	public Halo1Snapshot( string gameDirectory )
	{
		_maps = Path.Combine( gameDirectory, "maps" );
		_bitmaps = new ResourceMap( Path.Combine( _maps, "bitmaps.map" ) );
		var soundDirectory = Path.Combine( gameDirectory, "sound", "pc" );
		_sounds = System.IO.Directory.Exists( soundDirectory ) ? new SoundBankIndex( soundDirectory ) : null;
	}

	public IReadOnlyList<string> MapPaths => System.IO.Directory.EnumerateFiles( _maps, "*.map" )
		.Where( p => !ResourceMaps.Contains( Path.GetFileNameWithoutExtension( p ) ) ).Order( StringComparer.OrdinalIgnoreCase ).ToList();

	public MapSnapshot Take( string mapPath )
	{
		var snapshot = new MapSnapshot( "halo1", Path.GetFileNameWithoutExtension( mapPath ).ToLowerInvariant() );
		using var cache = CacheFile.Open( mapPath, _bitmaps );
		var objectClass = TagClasses.Object;

		Parallel.ForEach( cache.Tags, Tier2Settings.Options, tag =>
		{
			if ( tag.Address == 0 && !tag.IsExternal || string.IsNullOrEmpty( tag.Path ) )
				return;

			var key = $"{tag.Path}.{tag.Class}";
			foreach ( var (code, read) in Readers )
			{
				if ( tag.Is( new TagClass( code ) ) )
					snapshot.Read( "tag:" + code.TrimEnd(), key, () => read( cache, tag ) );
			}
			if ( ShaderTransparentTag.IsTransparent( tag.Class ) )
				snapshot.Read( "tag:sotr", key, () => new ShaderTransparentTag( cache, tag ) );
			if ( tag.Is( objectClass ) )
			{
				foreach ( var (name, read) in ObjectReaders )
					snapshot.Read( "object:" + name, key, () => read( cache, tag ) );
			}

			if ( tag.Class == TagClasses.Bitmap )
				snapshot.Record( "bitmaps", key, () => Pixels( cache, tag ) );
			if ( tag.Class == TagClasses.GbxModel )
				snapshot.Record( "geometry:mod2", key, () => Geometry( cache, tag ) );
			if ( tag.Class == SoundTagClasses.Sound && _sounds is not null )
				snapshot.Record( "sounds", key, () => Sound( cache, tag ) );
		} );

		if ( cache.Scenario is { } scenarioTag )
		{
			var scenario = new ScenarioTag( cache, scenarioTag );
			var bsps = new List<StructureBspTag>();
			foreach ( var reference in scenario.StructureBsps )
			{
				var key = reference.Tag?.Path ?? $"bsp{reference.Index}";
				snapshot.Read( "tag:sbsp", key, () =>
				{
					var bsp = new StructureBspTag( cache, reference );
					lock ( bsps )
						bsps.Add( bsp );
					return bsp;
				} );
				snapshot.Read( "bsp:visibility", key, () => new StructureBspTag( cache, reference ).ReadVisibility() );
				snapshot.Read( "bsp:collision", key, () => new StructureBspTag( cache, reference ).ReadCollisionSurfaces() );
				snapshot.Read( "bsp:fog", key, () => StructureBspTag.ReadFog( cache, reference ) );
				snapshot.Read( "bsp:cluster_tree", key, () => StructureBspTag.ReadClusterTree( cache, reference ) );
			}
			snapshot.Record( "visibility", "level", () =>
			{
				var ordered = scenario.StructureBsps.Select( r => new StructureBspTag( cache, r ).ReadVisibility() ).ToList();
				return StableHasher.HashBytes( WorldVisibility.Build( ordered, WorldUnits.SboxScale, out _ ) );
			} );
		}
		return snapshot;
	}

	static ulong Pixels( CacheFile cache, TagEntry tag )
	{
		var hashes = new List<ulong>();
		foreach ( var bitmap in new BitmapTag( cache, tag ).Bitmaps )
		{
			var pixels = BitmapTag.ReadPixels( cache, bitmap );
			hashes.Add( StableHasher.HashBytes( pixels ) );
			if ( bitmap.Type == BitmapType.Texture2D && pixels.Length >= bitmap.GetLevelSize( 0 ) )
				hashes.Add( StableHasher.Hash( BitmapDecoder.DecodeTopLevel( bitmap, pixels ) ) );
		}
		return Hashes.Combine( hashes );
	}

	static ulong Geometry( CacheFile cache, TagEntry tag )
	{
		var model = new GbxModelTag( cache, tag );
		var hasher = new StableHasher();
		foreach ( var parts in model.Geometries )
		{
			foreach ( var part in parts )
			{
				hasher.Add( model.ReadVertices( cache, part ) );
				hasher.Add( GbxModelTag.ReadTriangles( cache, part ) );
			}
		}
		return hasher.Digest;
	}

	ulong Sound( CacheFile cache, TagEntry tag )
	{
		var sound = new SoundTag( cache, tag );
		var entry = _sounds.Find( tag.Path, sound.PermutationCount );
		if ( entry is null )
			return 0;
		var hashes = new List<ulong>();
		for ( var i = 0; i < entry.SampleCount; i++ )
		{
			var sample = entry.Bank.Samples[entry.FirstSample + i];
			hashes.Add( _samples.Get( (entry.Bank.FilePath, sample.Index), () =>
			{
				var pcm = entry.Bank.Decode( sample, out var channels );
				return Hashes.Combine( [StableHasher.HashShorts( pcm ), (ulong)channels, (ulong)sample.SampleRate] );
			} ) );
		}
		return Hashes.Combine( hashes );
	}

	public string Summary => $"{_samples.Count} bank samples decoded";

	public void Dispose()
	{
		_bitmaps.Dispose();
		_sounds?.Dispose();
	}
}
