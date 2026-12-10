using Blam.Halo2;
using Blam.Halo2.Tags;
using Blam.Tests.Support;

namespace Blam.Tests.Tier2;

// Halo 2: every tag a typed reader handles, the bitmaps' pixels from textures.dat, every sound's samples, the models' and BSPs' geometry sections and the level's generated visibility.
public sealed class Halo2Snapshot : IGameSnapshot
{
	// shared.map is snapshotted on its own, as the "shared" map; the mount opens every other map with it.
	static readonly HashSet<string> ResourceMaps = new( StringComparer.OrdinalIgnoreCase ) { "shared", "single_player_shared" };

	static readonly (string Class, Func<TagEntry, object> Read)[] Readers =
	[
		("jmad", t => new AnimationGraphTag( t )),
		("bitm", t => new BitmapTag( t )),
		("coll", t => new CollisionModelTag( t )),
		("cont", t => new ContrailTag( t )),
		("deca", t => new DecalTag( t )),
		("DECR", t => new DecoratorSetTag( t )),
		("effe", t => new EffectTag( t )),
		("prt3", t => new ParticleTag( t )),
		("pmov", t => new ParticleMovementTag( t )),
		("fog ", t => new FogTag( t )),
		("gldf", t => new GlobalLightingTag( t )),
		("matg", t => new GlobalsTag( t )),
		("itmc", t => new ItemCollectionTag( t )),
		("vehc", t => new ItemCollectionTag( t )),
		("lens", t => new LensFlareTag( t )),
		("MGS2", t => new LightVolumeTag( t )),
		("ltmp", t => new LightmapTag( t )),
		("lsnd", t => new LoopingSoundTag( t )),
		("obje", t => new ObjectTag( t )),
		("hlmt", t => new ModelTag( t )),
		("fpch", t => new PatchyFogTag( t )),
		("phmo", t => new PhysicsModelTag( t )),
		("mode", t => new RenderModelTag( t )),
		("scnr", t => new ScenarioTag( t )),
		("shad", t => new ShaderTag( t )),
		("stem", t => new ShaderTemplateTag( t )),
		("sky ", t => new SkyTag( t )),
		("snd!", t => new SoundTag( t )),
		("unic", t => new StringListTag( t )),
		("sbsp", t => new StructureBspTag( t )),
		("weat", t => new WeatherTag( t )),
		("mach", t => MachineTag.Read( t )),
	];

	readonly string _maps;
	readonly CacheFile _shared;
	readonly TextureFile _textures;
	readonly SoundSamples _samples;
	readonly Memo<uint> _pixels = new();
	readonly Memo<(string File, long Offset)> _sounds = new();

	public Halo2Snapshot( string gameDirectory )
	{
		_maps = Path.Combine( gameDirectory, "h2_maps_win64_dx11" );
		// The mount reads Halo's periodic function shapes from the install; without them some functions use approximations.
		PeriodicTables.TryLoad( Path.Combine( gameDirectory, "halo2.dll" ) );
		_shared = CacheFile.Open( Path.Combine( _maps, "shared.map" ) );
		_textures = new TextureFile( Path.Combine( _maps, "textures.dat" ) );
		_samples = new SoundSamples( _maps, PackageOpusStream.Open );
	}

	public IReadOnlyList<string> MapPaths => System.IO.Directory.EnumerateFiles( _maps, "*.map" )
		.Where( p => !ResourceMaps.Contains( Path.GetFileNameWithoutExtension( p ) ) )
		.Append( Path.Combine( _maps, "shared.map" ) )
		.Order( StringComparer.OrdinalIgnoreCase ).ToList();

	public MapSnapshot Take( string mapPath )
	{
		var name = Path.GetFileNameWithoutExtension( mapPath ).ToLowerInvariant();
		var snapshot = new MapSnapshot( "halo2", name );
		var isShared = name == "shared";
		var cache = isShared ? _shared : CacheFile.Open( mapPath, _shared );
		try
		{
			var classes = SoundClassesTag.ForCache( cache );
			Parallel.ForEach( cache.Tags, Tier2Settings.Options, tag =>
			{
				if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) )
					return;
				// A multiplayer map lists the tags it takes from shared.map too; those are covered by the shared map's snapshot.
				if ( !isShared && tag.Cache == _shared )
					return;

				var key = $"{tag.Path}.{tag.Class}";
				foreach ( var (code, read) in Readers )
				{
					if ( tag.Is( new TagClass( code ) ) )
						snapshot.Read( "tag:" + code.TrimEnd(), key, () => read( tag ) );
				}

				if ( tag.Class == BitmapTag.Class )
					snapshot.Record( "bitmaps", key, () => Pixels( tag ) );
				if ( tag.Class == RenderModelTag.Class )
					snapshot.Record( "geometry:mode", key, () => Geometry( tag ) );
				if ( tag.Class == SoundTag.Class )
					snapshot.Record( "sounds", key, () => Sound( tag, classes ) );
			} );

			if ( !isShared && cache.Scenario is { } scenarioTag )
			{
				snapshot.Record( "visibility", "level", () =>
				{
					var scenario = new ScenarioTag( scenarioTag );
					var bsps = scenario.StructureBsps.Where( b => b.Bsp is not null ).Select( b => new StructureBspTag( b.Bsp ) ).ToList();
					return StableHasher.HashBytes( WorldVisibility.Build( bsps, WorldUnits.SboxScale, out _ ) );
				} );
			}
		}
		finally
		{
			if ( !isShared )
				cache.Dispose();
		}
		return snapshot;
	}

	ulong Pixels( TagEntry tag )
	{
		var hashes = new List<ulong>();
		foreach ( var bitmap in new BitmapTag( tag ).Bitmaps )
		{
			hashes.Add( _pixels.Get( bitmap.PixelDataOffset, () =>
			{
				var pixels = _textures.Read( bitmap.PixelDataOffset, bitmap.PixelDataSize );
				var hash = StableHasher.HashBytes( pixels );
				if ( bitmap.Type != BitmapType.Texture2D || !bitmap.IsBlockCompressed )
					return hash;
				var rgba = new byte[bitmap.Width * bitmap.Height * 4];
				switch ( bitmap.Format )
				{
					case BitmapFormat.Dxt1: Blam.Halo1.BitmapDecoder.Dxt1ToRgba8888( pixels, rgba, bitmap.Width, bitmap.Height ); break;
					case BitmapFormat.Dxt3: Blam.Halo1.BitmapDecoder.Dxt3ToRgba8888( pixels, rgba, bitmap.Width, bitmap.Height ); break;
					default: Blam.Halo1.BitmapDecoder.Dxt5ToRgba8888( pixels, rgba, bitmap.Width, bitmap.Height ); break;
				}
				return Hashes.Combine( [hash, StableHasher.HashBytes( rgba )] );
			} ) );
		}
		return Hashes.Combine( hashes );
	}

	static ulong Geometry( TagEntry tag )
	{
		var model = new RenderModelTag( tag );
		var hasher = new StableHasher();
		for ( var i = 0; i < model.SectionCount; i++ )
		{
			var section = model.GetSection( i );
			hasher.Add( section );
			foreach ( var part in section?.Parts ?? [] )
				hasher.Add( section.Triangles( part ).ToList() );
		}
		return hasher.Digest;
	}

	ulong Sound( TagEntry tag, SoundClassesTag classes )
	{
		var sound = new SoundTag( tag, SoundLanguage.English );
		if ( sound.IsRemasteredOnly || !_samples.CanDecode( sound.Compression, sound.Channels ) )
			return 1;
		var fileName = SoundSamples.FileName( sound, classes?.Get( sound.SoundClass )?.Multilingual ?? false, SoundLanguage.English );
		if ( fileName is null || !_samples.Exists( fileName ) )
			return 2;

		var hashes = new List<ulong>();
		foreach ( var range in sound.PitchRanges )
		{
			foreach ( var permutation in range.Permutations )
			{
				if ( permutation.Chunks.Count == 0 )
					continue;
				hashes.Add( _sounds.Get( (fileName, permutation.Chunks[0].Offset), () =>
					StableHasher.HashShorts( _samples.Decode( fileName, sound.Compression, sound.Channels, permutation.Chunks ) ) ) );
			}
		}
		return Hashes.Combine( hashes );
	}

	public string Summary => $"{_pixels.Count} bitmaps and {_sounds.Count} sound permutations decoded";

	public void Dispose()
	{
		_samples.Dispose();
		_textures.Dispose();
		_shared.Dispose();
	}
}
