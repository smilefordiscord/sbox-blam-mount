using System.Buffers.Binary;
using Blam.Audio;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;

namespace Blam.Tests.Tier2;

// Halo 3 and ODST: every tag a typed reader handles, every bitmap image as it's uploaded, every sound's FMOD sample (as the Ogg stream handed to the decoder), the models' and BSPs' geometry, the scenario's scripts and the level's generated visibility.
public sealed class Halo3Snapshot : IGameSnapshot
{
	static readonly (string Class, Func<TagEntry, object> Read)[] Readers =
	[
		("jmad", t => new AnimationGraphTag( t )),
		("bitm", t => new BitmapTag( t )),
		("coll", t => new CollisionModelTag( t )),
		("decs", t => new DecalSystemTag( t )),
		("effe", t => new EffectTag( t )),
		("prt3", t => new ParticleTag( t )),
		("pmov", t => new ParticleMovementTag( t )),
		("lens", t => new LensFlareTag( t )),
		("ligh", t => new LightTag( t )),
		("ltvl", t => new LightVolumeTag( t )),
		("Lbsp", t => new LightmapBspTag( t )),
		("hlmt", t => new ModelTag( t )),
		("obje", t => new ObjectTag( t )),
		("phmo", t => new PhysicsModelTag( t )),
		("mode", t => new RenderModelTag( t )),
		("scnr", t => new ScenarioTag( t )),
		("sefc", t => new ScreenEffectTag( t )),
		("dctr", t => new DecoratorSetTag( t )),
		("sbsp", t => new StructureBspTag( t )),
		("lsnd", t => new LoopingSoundTag( t )),
		("mach", t => MachineTag.Read( t )),
		("cfxs", t => CameraFxTag.Get( t )),
	];

	// The Ogg stream Fsb5Bank hands the Vorbis decoder, caught on the decoding thread: the tests have no Vorbis decoder, and what's ours ends at the stream.
	[ThreadStatic] static ulong _ogg;

	readonly Gen3Game _game;
	readonly string _maps;
	readonly SoundBanks _banks;
	readonly ResourceStore _store = new();

	internal ResourceStore Store => _store;
	readonly Memo<uint> _sounds = new();

	public Halo3Snapshot( string gameDirectory, Gen3Game game )
	{
		Tier2Settings.ApplyPageBudget();
		_game = game;
		_maps = Path.Combine( gameDirectory, "maps" );
		var fmod = Path.Combine( gameDirectory, "fmod", "pc" );
		var dll = Path.Combine( gameDirectory, game.DllName );
		var banks = new SoundBanks( fmod, dll );
		_banks = banks.Exists && File.Exists( dll ) ? banks : null;
		Fsb5Vorbis.OggDecoder ??= CaptureOgg;
	}

	static (short[] Pcm, int Channels) CaptureOgg( byte[] ogg )
	{
		_ogg = StableHasher.HashBytes( ogg );
		// The identification header is the first page's only packet: 27 byte page header, one lacing byte, "\x01vorbis", version, channels.
		return ([], ogg[28 + 7 + 4]);
	}

	public IReadOnlyList<string> MapPaths => System.IO.Directory.EnumerateFiles( _maps, "*.map" )
		.Where( p => !Path.GetFileName( p ).StartsWith( "forge_halo - ", StringComparison.OrdinalIgnoreCase ) )
		.Order( StringComparer.OrdinalIgnoreCase ).ToList();

	public MapSnapshot Take( string mapPath )
	{
		var snapshot = new MapSnapshot( _game.Ident, Path.GetFileNameWithoutExtension( mapPath ).ToLowerInvariant() );
		using var cache = CacheFile.Open( mapPath, _game, _store );
		if ( !cache.HasTags )
			return snapshot;

		var gestalt = SoundGestalt.ForCache( cache );
		Parallel.ForEach( cache.Tags, Tier2Settings.Options, tag =>
		{
			if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) )
				return;

			var key = $"{tag.Path}.{tag.Class}";
			foreach ( var (code, read) in Readers )
			{
				if ( tag.Is( new TagClass( code ) ) )
					snapshot.Read( "tag:" + code.TrimEnd(), key, () => read( tag ) );
			}
			if ( ShaderTag.Groups.Contains( tag.Class.ToString().PadRight( 4 ) ) && tag.Class.ToString() != "prt3" )
				snapshot.Read( "tag:rm", key, () => ShaderTag.Get( tag ) );

			switch ( tag.Class.ToString() )
			{
				case "bitm":
					snapshot.Record( "bitmaps", key, () => Pixels( tag ) );
					break;
				case "mode":
					snapshot.Record( "geometry:mode", key, () => Geometry( new RenderModelTag( tag ).Geometry(), true ) );
					break;
				case "sbsp":
					snapshot.Record( "geometry:sbsp", key, () => Geometry( new StructureBspTag( tag ).Geometry, false ) );
					snapshot.Read( "bsp:resources", key, () => new StructureBspTag( tag ).LoadResources() );
					break;
				case "Lbsp":
					snapshot.Record( "geometry:Lbsp", key, () => Geometry( new LightmapBspTag( tag ).Geometry(), false ) );
					break;
				case "snd!":
					if ( _banks is not null && gestalt is not null )
						snapshot.Record( "sounds", key, () => Sound( tag, gestalt ) );
					break;
			}
		} );

		snapshot.Read( "scenario:scripts", "scenario", () => ScenarioScripts.Read( cache.Scenario ) );
		snapshot.Read( "scenario:bsps", "scenario", () => new ScenarioStructureBsps( cache ) );
		snapshot.Read( "scenario:zone_sets", "scenario", () => ZoneSetVisibility.Read( cache ) );
		snapshot.Read( "scenario:atmospherics", "scenario", () => new ClusterAtmospherics( cache ) );
		snapshot.Read( "scenario:weather", "scenario", () => new ClusterAtmospherics( cache ).Settings.Where( s => s.Effect is { Address: not 0 } ).Select( s => new WeatherEffectTag( s.Effect ) ).ToList() );
		snapshot.Read( "scenario:camera_fx", "scenario", () => CameraFxTag.ForScenario( cache ) );
		snapshot.Read( "scenario:screen_effect", "scenario", () => ScreenEffectTag.ForScenario( cache ) );
		snapshot.Read( "scenario:sound_classes", "scenario", () => SoundClasses.ForCache( cache ) );

		snapshot.Record( "visibility", "level", () => Visibility( cache ) );
		return snapshot;
	}

	static ulong Visibility( CacheFile cache )
	{
		var scenario = new ScenarioStructureBsps( cache );
		var bsps = scenario.SceneBsps.Where( b => b.Bsp is not null && b.Lightmap is not null ).Select( r =>
		{
			var tag = new StructureBspTag( r.Bsp );
			return new WorldVisibility.Bsp( r.Index, tag, tag.LoadResources()?.Collision );
		} ).ToList();
		return StableHasher.HashBytes( WorldVisibility.Build( bsps, ZoneSetVisibility.Read( cache ), WorldUnits.SboxScale, out _ ) );
	}

	static ulong Pixels( TagEntry tag )
	{
		var hashes = new List<ulong>();
		foreach ( var image in new BitmapTag( tag ).Images )
		{
			try
			{
				var pixels = BitmapPixels.Read( image );
				if ( !BitmapUpload.IsSupported( image.Type, pixels.Format ) )
				{
					hashes.Add( StableHasher.Hash( pixels.Levels ) );
					continue;
				}
				var upload = image.Type switch
				{
					BitmapType.CubeMap => BitmapUpload.Cube( pixels ),
					BitmapType.Array => BitmapUpload.Array( pixels ),
					BitmapType.Texture3D => BitmapUpload.Volume( pixels ),
					_ => BitmapUpload.Texture2D( pixels, 0 ),
				};
				hashes.Add( Hashes.Combine( [StableHasher.HashBytes( upload.Data ), (ulong)upload.Format, (ulong)upload.Width, (ulong)upload.Height, (ulong)upload.Layers, (ulong)upload.LevelCount] ) );
			}
			catch ( BitmapUnavailableException e )
			{
				// Stripped or missing pages are a property of the map, not a failure.
				hashes.Add( StableHasher.Hash( "unavailable " + e.Message ) );
			}
		}
		return Hashes.Combine( hashes );
	}

	static ulong Geometry( RenderGeometry geometry, bool compressed )
	{
		if ( !geometry.Load() )
			return 0;
		var compression = compressed && geometry.Compression.Count > 0 ? geometry.Compression[0] : GeometryCompression.Identity;
		var hasher = new StableHasher();
		hasher.Add( geometry.Meshes );
		foreach ( var mesh in geometry.Meshes )
		{
			hasher.Add( geometry.Vertices( mesh, compression ) );
			hasher.Add( geometry.Indices( mesh ) );
		}
		return hasher.Digest;
	}

	ulong Sound( TagEntry tag, SoundGestalt gestalt )
	{
		var sound = new SoundTag( tag, gestalt );
		var hashes = new List<ulong>();
		foreach ( var range in sound.PitchRanges )
		{
			foreach ( var permutation in range.Permutations )
			{
				hashes.Add( _sounds.Get( permutation.Hash, () =>
				{
					if ( _banks.Find( permutation.Hash ) is not var (bank, sample) )
						return 3;
					_ogg = 0;
					var pcm = bank.Decode( sample, out var channels );
					return Hashes.Combine( [_ogg, StableHasher.HashShorts( pcm ), (ulong)channels, (ulong)sample.SampleRate] );
				} ) );
			}
		}
		return Hashes.Combine( hashes );
	}

	public string Summary => $"{_sounds.Count} FMOD samples decoded";

	public void Dispose()
	{
		_banks?.Dispose();
		_store.Dispose();
	}
}
