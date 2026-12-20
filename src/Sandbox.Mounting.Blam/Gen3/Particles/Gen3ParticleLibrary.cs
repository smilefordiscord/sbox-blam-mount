using Blam;
using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// A particle tag (prt3) ready to draw: its material in halo3_particle.shader, its frames and sprite rectangle, its flags.
sealed class Gen3ParticleDefinition
{
	public ParticleTag Tag;
	public Material Material;
	public bool Adds;
	public int DefaultBillboard;

	// Texture rectangles (u, v, width, height) of its frames; one whole-texture frame when the tag has none.
	public Vector4[] Frames;

	// The runtime sprite rectangle in units of the particle's size (x, y, width, height; y up).
	public Vector4 SpriteRect;
	public bool FrameBlend;

	// Effects it makes at its first collision, collision and death (prt3 attachments with triggers 3, 1 and 2).
	public TagEntry FirstCollisionEffect;
	public TagEntry CollisionEffect;
	public TagEntry DeathEffect;

	// A distortion particle's look (specialized_rendering distortion or distortion_expensive): drawn into Gen3PostFx's offset target, not the scene.
	public Gen3DistortionLook Distortion;
}

// The base map (a signed offset map, by bindless index), depth fade range (s&box units), distortion_scale and whether it's the expensive kind (which keeps things in front from being pulled in).
sealed class Gen3DistortionLook
{
	public int Texture;

	// The offset map Texture indexes, held so the index stays its own, and asked for by the draws (an index asks texture streaming for no mips).
	public Texture Source;
	public float DepthFadeRange;
	public float Scale;
	public bool Expensive;
}

// A decoded 2D vector field from a Reach turbulence or cheap-particle texture, sampled with bilinear wrap on CPU.
sealed class Gen3VectorField
{
	public readonly int Width;
	public readonly int Height;
	public readonly Vector3[] Samples;

	Gen3VectorField( int width, int height, Vector3[] samples )
	{
		Width = width;
		Height = height;
		Samples = samples;
	}

	// Samples the field at wrapped UV coordinates (returns RGB in [0, 1] or signed values for float textures).
	public Vector3 Sample( float u, float v )
	{
		u -= MathF.Floor( u );
		v -= MathF.Floor( v );
		var fx = u * Width - 0.5f;
		var fy = v * Height - 0.5f;
		var x0 = (int)MathF.Floor( fx );
		var y0 = (int)MathF.Floor( fy );
		var tx = fx - x0;
		var ty = fy - y0;
		x0 = ((x0 % Width) + Width) % Width;
		y0 = ((y0 % Height) + Height) % Height;
		var x1 = (x0 + 1) % Width;
		var y1 = (y0 + 1) % Height;

		var a = Samples[y0 * Width + x0];
		var b = Samples[y0 * Width + x1];
		var c = Samples[y1 * Width + x0];
		var d = Samples[y1 * Width + x1];
		return Vector3.Lerp( Vector3.Lerp( a, b, tx ), Vector3.Lerp( c, d, tx ), ty );
	}

	public static Gen3VectorField Load( TagEntry bitmapTag )
	{
		if ( bitmapTag is null || bitmapTag.Address == 0 || bitmapTag.Class != BitmapTag.Class )
			return null;
		try
		{
			var bm = new BitmapTag( bitmapTag );
			if ( bm.Images.Count == 0 )
				return null;
			var pixels = BitmapPixels.Read( bm.Images[0] );
			var upload = BitmapUpload.Texture2D( pixels, 0 );
			if ( upload.Width <= 0 || upload.Height <= 0 )
				return null;
			var count = upload.Width * upload.Height;
			if ( upload.Format == UploadFormat.Rgba8888 )
			{
				var bytes = count * 4;
				if ( upload.Data.Length < bytes )
					return null;
				var start = upload.Data.Length - bytes;
				var samples = new Vector3[count];
				for ( var i = 0; i < count; i++ )
				{
					var o = start + i * 4;
					samples[i] = new Vector3( upload.Data[o] / 255f, upload.Data[o + 1] / 255f, upload.Data[o + 2] / 255f );
				}
				return new Gen3VectorField( upload.Width, upload.Height, samples );
			}
			if ( upload.Format == UploadFormat.Rgba16F )
			{
				var bytes = count * 8;
				if ( upload.Data.Length < bytes )
					return null;
				var start = upload.Data.Length - bytes;
				var samples = new Vector3[count];
				for ( var i = 0; i < count; i++ )
				{
					var o = start + i * 8;
					samples[i] = new Vector3(
						(float)BitConverter.ToHalf( upload.Data, o ),
						(float)BitConverter.ToHalf( upload.Data, o + 2 ),
						(float)BitConverter.ToHalf( upload.Data, o + 4 ) );
				}
				return new Gen3VectorField( upload.Width, upload.Height, samples );
			}
		}
		catch
		{
		}
		return null;
	}
}

// What an emitter's movement does: physics (gravity, drag, angular drag), collider (friction, elasticity) and Reach turbulence (amplitude, UV offsets/scales, 2D vector texture).
sealed class Gen3Movement
{
	public ParticleProperty Gravity = ParticleProperty.None;
	public ParticleProperty Drag = ParticleProperty.None;
	public ParticleProperty AngularDrag = ParticleProperty.None;
	public ParticleProperty Friction = ParticleProperty.None;
	public ParticleProperty Elasticity = ParticleProperty.None;
	public ParticleProperty TurbulenceAmplitude = ParticleProperty.None;
	public ParticleProperty TurbulenceUOffset = ParticleProperty.None;
	public ParticleProperty TurbulenceVOffset = ParticleProperty.None;
	public ParticleProperty TurbulenceUScale = ParticleProperty.None;
	public ParticleProperty TurbulenceVScale = ParticleProperty.None;
	public Gen3VectorField TurbulenceField;
	public int CollisionFlags;
	public bool Physics;
	public bool Collides;
	public bool Turbulence;
}

sealed class Gen3EmitterDefinition
{
	public EffectEmitter Emitter;
	public Gen3Movement Movement;
	public CustomEmitterPoint[] CustomPoints;

	// Whether size, tint and alpha are the same for every particle of the emitter at a time.
	public bool SharedLook;
}

// A compiled Reach cheap_particle_type_library (cptl): its types and per-type materials in halo3_particle.shader.
sealed class Gen3CheapLibraryDefinition
{
	public CheapParticleTypeLibraryTag Tag;
	public Gen3ParticleDefinition[] Looks;
	public Gen3VectorField TurbulenceField;
}

// A Reach cheap_particle_emitter (cpem) part of an effect event.
sealed class Gen3CheapEmitterPart
{
	public int Location;
	public CheapParticleEmitterTag Emitter;
	public Gen3CheapLibraryDefinition Library;
	public (int TypeIndex, float Weight)[] WeightedTypes;
	public float TotalWeight;
	public Gen3VectorField PositionField;
	public Gen3VectorField VelocityField;
	public Vector3 Offset;
	public Rotation Orientation = Rotation.Identity;
}

sealed class Gen3SystemDefinition
{
	public EffectParticleSystem System;
	public Gen3ParticleDefinition Particle;
	public Gen3EmitterDefinition[] Emitters;

	public bool Local => System.IsLocal;
}

// A sound an event plays at a location when its duration starts.
sealed class Gen3EffectSound
{
	public int Location;
	public string TagPath;
	public string Event;
}

// An area screen effect an event starts at a location (Gen3ScreenEffects).
sealed class Gen3EffectScreenEffect
{
	public int Location;
	public ScreenEffectTag Tag;
}

// A light volume an event shows at a location through its duration.
sealed class Gen3LightVolumePart
{
	public int Location;
	public Gen3LightVolumeDefinition[] Volumes;

	// The part's relative offset (world units) and orientation at its location.
	public Vector3 Offset;
	public Rotation Orientation = Rotation.Identity;
}

// A dynamic light (ligh or Reach gldf) an event keeps on at a location through its duration (Gen3ParticleWorld.Lights).
sealed class Gen3EffectLight
{
	public int Location;
	public LightTag Light;
	public CheapLightTag CheapLight;
	public Vector3 Offset;
	public Rotation Orientation = Rotation.Identity;
}

// A Reach water ripple (rwrd) an event spawns on water at a location (Gen3ParticleWorld.WaterRipples).
sealed class Gen3WaterRipplePart
{
	public int Location;
	public WaterRippleTag Tag;
	public Texture Pattern;
	public Vector3 Offset;
	public Rotation Orientation = Rotation.Identity;
}

// A Reach shield impact (shit) an event renders as an extruded plasma shell on the affected object (Gen3ParticleWorld.ShieldImpacts).
sealed class Gen3ShieldImpactPart
{
	public int Location;
	public ShieldImpactTag Tag;
	public Material Material;
	public Texture OscillationTexture0;
	public Texture OscillationTexture1;
	public Vector3 Offset;
	public Rotation Orientation = Rotation.Identity;
}

// A light volume (ltvl) ready to draw: its row of profiles' functions and its material in halo3_particle.shader.
sealed class Gen3LightVolumeDefinition
{
	public LightVolume Volume;
	public Gen3ParticleDefinition Look;
}

sealed class Gen3EventDefinition
{
	public EffectEvent Event;
	public System.Numerics.Vector2 Delay;
	public System.Numerics.Vector2 Duration;
	public float SkipFraction;
	public int Flags;
	public Gen3SystemDefinition[] Systems;
	public Gen3EffectSound[] Sounds;
	public Gen3EffectScreenEffect[] ScreenEffects;
	public Gen3LightVolumePart[] LightVolumes;
	public Gen3EffectLight[] Lights = [];
	public Gen3CheapEmitterPart[] CheapEmitters = [];
	public Gen3WaterRipplePart[] WaterRipples = [];
	public Gen3ShieldImpactPart[] ShieldImpacts = [];
}

sealed class Gen3EffectDefinition
{
	// The mount ident of the game the effect comes from, whose sounds it plays.
	public string Game;
	public bool FirstPerson;
	public string Path;
	public EffectTag Tag;
	public Gen3EventDefinition[] Events;
	public IReadOnlyList<string> Locations;
	public string LoopingSound;
	public string[] LoopingSounds = [];
	public int LoopStartEvent;
	public bool Parallel;
	public bool DeletedWhenDeactivated;

	// Whether an event that comes round again in the same slot skips the light parts it made the first time (MCC's default; the tag's "do not re-use parts when looping" turns it off).
	public bool ReusesParts;

	// The longest one run of its events takes (seconds), and the longest its particles live.
	public float LongestRun;
	public float LongestLife;
}

// A Gen3 game's effects, compiled on first use from the token their prefab roots carry (Gen3ParticleEffects).
sealed class Gen3ParticleLibrary( Gen3Mount mount )
{
	public const string ShaderPath = "shaders/halo3_particle.shader";
	public const string ShieldImpactShaderPath = "shaders/reach_shield_impact.shader";
	const string WaterRipplePatternPath = "levels\\shared\\bitmaps\\nature\\water\\water_ripples";

	readonly Dictionary<string, (string Map, uint Id)> Tokens = new();
	readonly Dictionary<(string Map, string Path), Gen3EffectDefinition> Effects = new();
	readonly Dictionary<(string Map, string Path), Gen3EffectDefinition> ViewEffects = new();
	readonly Dictionary<(string Map, string Path), Gen3ParticleDefinition> Particles = new();

	// Each map compiles its own particles (materials, textures): only the most recently used maps' stay (as Gen3Materials keeps materials), live worlds hold what they use themselves.
	const int MapsKept = 2;
	readonly List<string> UsedMaps = new();

	// Beams, contrails and light gels the particle worlds compiled from this game's tags (Gen3ParticleWorld).
	internal readonly Dictionary<(string Map, string Path), Gen3ParticleWorld.CompiledBeam[]> Beams = new();
	internal readonly Dictionary<(string Map, string Path), Gen3ParticleWorld.CompiledContrail[]> Contrails = new();
	readonly Dictionary<string, Texture> Gels = new();
	readonly Dictionary<(string Map, string Path), Gen3CheapLibraryDefinition> CheapLibraries = new();
	readonly Dictionary<(string Map, string Path), Gen3VectorField> VectorFields = new();
	readonly Dictionary<(string Map, string Path), (Material Material, Texture Osc0, Texture Osc1)> ShieldImpactLooks = new();
	Texture _waterRipplePattern;
	bool _waterRipplePatternLoaded;

	// A light's gel bitmap as its cookie texture, loaded once; null if it doesn't load.
	internal Texture Gel( TagEntry gel )
	{
		lock ( Gels )
		{
			if ( Gels.TryGetValue( gel.Path, out var cached ) )
				return cached;
		}

		var texture = Texture.Load( mount.TexturePath( gel.Path ) );
		var cookie = texture is null || texture.IsError ? null : texture;
		lock ( Gels )
			Gels[gel.Path] = cookie;
		return cookie;
	}

	// Marks a map as just used; forgets what the maps past the last MapsKept compiled.
	void Touch( string map )
	{
		string[] dropped;
		lock ( UsedMaps )
		{
			if ( UsedMaps.Count > 0 && UsedMaps[0] == map )
				return;

			UsedMaps.Remove( map );
			UsedMaps.Insert( 0, map );
			if ( UsedMaps.Count <= MapsKept )
				return;

			dropped = UsedMaps.Skip( MapsKept ).ToArray();
			UsedMaps.RemoveRange( MapsKept, UsedMaps.Count - MapsKept );
		}

		lock ( Effects )
		{
			Forget( Effects, dropped );
			Forget( ViewEffects, dropped );
		}
		lock ( Particles )
			Forget( Particles, dropped );
		lock ( Volumes )
			Forget( Volumes, dropped );
		lock ( CheapLibraries )
			Forget( CheapLibraries, dropped );
		lock ( VectorFields )
			Forget( VectorFields, dropped );
		lock ( Beams )
			Forget( Beams, dropped );
		lock ( Contrails )
			Forget( Contrails, dropped );
		lock ( ShieldImpactLooks )
			Forget( ShieldImpactLooks, dropped );
	}

	static void Forget<T>( Dictionary<(string Map, string Path), T> cache, string[] maps )
	{
		foreach ( var key in cache.Keys.Where( k => maps.Contains( k.Map ) ).ToList() )
			cache.Remove( key );
	}

	// An effect tag's token: <ident>_fx_ and 32 bits of its path's hash.
	public static string Token( string game, string effectPath ) => $"{game?.ToLowerInvariant()}_fx_{Hash( effectPath ):x8}";

	// The game a token names, or null for a tag that isn't one.
	public static string GameOf( string tag )
	{
		if ( string.IsNullOrEmpty( tag ) )
			return null;
		foreach ( var game in Gen3Game.All )
		{
			var ident = game.Ident;
			if ( tag.Length == ident.Length + 12 && tag.StartsWith( ident, StringComparison.OrdinalIgnoreCase ) && string.Compare( tag, ident.Length, "_fx_", 0, 4, StringComparison.OrdinalIgnoreCase ) == 0 )
				return ident;
		}
		return null;
	}

	public static bool IsToken( string tag ) => GameOf( tag ) is not null;

	// The library of the mount a token's effect comes from.
	public static Gen3ParticleLibrary Of( string token ) => Gen3Mount.Find( GameOf( token ) )?.Particles;

	static uint Hash( string text )
	{
		var hash = 2166136261u;
		foreach ( var c in text.ToLowerInvariant() )
		{
			hash ^= c;
			hash *= 16777619u;
		}

		return hash;
	}

	// Makes an effect known by its token, unless an earlier map has.
	public void Register( CacheFile cache, TagEntry tag )
	{
		if ( !(EffectTag.IsEffect( tag ) || LightVolumeTag.IsLightVolume( tag )) || string.IsNullOrEmpty( tag.Path ) )
			return;

		lock ( Tokens )
			Tokens.TryAdd( Token( mount.Ident, tag.Path ), (cache.FilePath, tag.Id) );
	}

	// The effect a token names: the given map's copy of it when that map has one (a level's effects take its exposure), else the registering map's.
	public Gen3EffectDefinition Get( string token, string mapName = null, bool firstPerson = false )
	{
		(string Map, uint Id) source;
		lock ( Tokens )
		{
			if ( !Tokens.TryGetValue( token, out source ) )
				return null;
		}

		var registered = mount.GetCache( source.Map )?.GetTag( source.Id );
		if ( registered is not null && mapName is not null && mount.GetMap( mapName ) is { } map && map != registered.Cache
			&& map.FindTag( registered.Path, registered.Class.ToString() ) is { } own )
			return Effect( own, firstPerson );

		return Effect( registered, firstPerson );
	}

	// An effect tag compiled once per map and path (its materials take that map's exposure); null if it isn't one or can't be read.
	public Gen3EffectDefinition Effect( TagEntry tag, bool firstPerson = false )
	{
		if ( !(EffectTag.IsEffect( tag ) || LightVolumeTag.IsLightVolume( tag )) || string.IsNullOrEmpty( tag.Path ) )
			return null;

		var key = (tag.Cache.FilePath, tag.Path);
		Touch( key.FilePath );
		var cache = firstPerson ? ViewEffects : Effects;
		lock ( Effects )
		{
			if ( cache.TryGetValue( key, out var cached ) )
				return cached;
		}

		Gen3EffectDefinition result = null;
		try
		{
			result = EffectTag.IsEffect( tag ) ? Compile( tag, firstPerson ) : CompileLightVolumeEffect( tag );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"Couldn't read the effect {tag.Path}: {e.Message}" );
		}

		lock ( Effects )
			cache[key] = result;
		return result;
	}

	public void Clear()
	{
		lock ( Effects )
		{
			Effects.Clear();
			ViewEffects.Clear();
		}
		lock ( Particles ) Particles.Clear();
		lock ( Volumes ) Volumes.Clear();
		lock ( Tokens ) Tokens.Clear();
		lock ( UsedMaps ) UsedMaps.Clear();
		lock ( Beams ) Beams.Clear();
		lock ( Contrails ) Contrails.Clear();
		lock ( Gels ) Gels.Clear();
		lock ( CheapLibraries ) CheapLibraries.Clear();
		lock ( VectorFields ) VectorFields.Clear();
		lock ( ShieldImpactLooks ) ShieldImpactLooks.Clear();
		lock ( Gels )
		{
			_waterRipplePattern = null;
			_waterRipplePatternLoaded = false;
		}
	}

	Gen3EffectDefinition Compile( TagEntry tag, bool firstPerson )
	{
		var effect = new EffectTag( tag );
		var events = new List<Gen3EventDefinition>();
		var longestLife = 0f;
		foreach ( var ev in effect.Events )
		{
			var systems = new List<Gen3SystemDefinition>();
			if ( !ev.Disabled )
			{
				foreach ( var system in ev.ParticleSystems )
				{
					if ( !EffectTag.VisibleInCamera( system.CameraMode, firstPerson ) || CompileSystem( system ) is not { } compiled )
						continue;

					systems.Add( compiled );
					foreach ( var emitter in system.Emitters )
						longestLife = MathF.Max( longestLife, MathF.Max( emitter.Lifespan.Function.Highest, system.MaximumLifespan ) );
				}
			}

			var sounds = new List<Gen3EffectSound>();
			if ( !ev.Disabled )
			{
				foreach ( var part in ev.Parts )
				{
					if ( EffectTag.VisibleInCamera( part.CameraMode, firstPerson ) && part.Type is { Address: not 0 } sound && sound.Class.ToString() == "snd!" && mount.Sounds.GetSound( sound.Path ) is not null )
						sounds.Add( new Gen3EffectSound { Location = part.Location, TagPath = sound.Path, Event = mount.SoundPath( sound.Path ) } );
				}
			}

			var screenEffects = new List<Gen3EffectScreenEffect>();
			foreach ( var part in ev.Parts )
			{
				if ( !ev.Disabled && EffectTag.VisibleInCamera( part.CameraMode, firstPerson ) && ScreenEffectTag.IsScreenEffect( part.Type ) )
					screenEffects.Add( new Gen3EffectScreenEffect { Location = part.Location, Tag = new ScreenEffectTag( part.Type ) } );
			}

			var volumes = new List<Gen3LightVolumePart>();
			foreach ( var part in ev.Parts )
			{
				if ( !ev.Disabled && EffectTag.VisibleInCamera( part.CameraMode, firstPerson ) && LightVolumes( part.Type ) is { Length: > 0 } compiled )
					volumes.Add( new Gen3LightVolumePart
					{
						Location = part.Location,
						Volumes = compiled,
						Offset = new Vector3( part.RelativeOffset.X, part.RelativeOffset.Y, part.RelativeOffset.Z ),
						Orientation = Rotation.From( -part.RelativeOrientation.Y.RadianToDegree(), part.RelativeOrientation.X.RadianToDegree(), 0 ),
					} );
			}

			var lights = new List<Gen3EffectLight>();
			foreach ( var part in ev.Parts )
			{
				if ( ev.Disabled || !EffectTag.VisibleInCamera( part.CameraMode, firstPerson ) )
					continue;
				if ( LightTag.IsLight( part.Type ) )
					lights.Add( new Gen3EffectLight
					{
						Location = part.Location,
						Light = new LightTag( part.Type ),
						Offset = new Vector3( part.RelativeOffset.X, part.RelativeOffset.Y, part.RelativeOffset.Z ),
						Orientation = Rotation.From( -part.RelativeOrientation.Y.RadianToDegree(), part.RelativeOrientation.X.RadianToDegree(), 0 ),
					} );
				else if ( CheapLightTag.IsCheapLight( part.Type ) )
					lights.Add( new Gen3EffectLight
					{
						Location = part.Location,
						CheapLight = new CheapLightTag( part.Type ),
						Offset = new Vector3( part.RelativeOffset.X, part.RelativeOffset.Y, part.RelativeOffset.Z ),
						Orientation = Rotation.From( -part.RelativeOrientation.Y.RadianToDegree(), part.RelativeOrientation.X.RadianToDegree(), 0 ),
					} );
			}

			var cheapEmitters = new List<Gen3CheapEmitterPart>();
			var waterRipples = new List<Gen3WaterRipplePart>();
			var shieldImpacts = new List<Gen3ShieldImpactPart>();
			foreach ( var part in ev.Parts )
			{
				if ( ev.Disabled || !EffectTag.VisibleInCamera( part.CameraMode, firstPerson ) || part.Type is null || part.Type.Address == 0 )
					continue;
				if ( CheapParticleEmitterTag.IsCheapParticleEmitter( part.Type ) )
				{
					if ( CompileCheapEmitter( part ) is { } cheap )
						cheapEmitters.Add( cheap );
				}
				else if ( WaterRippleTag.IsWaterRipple( part.Type ) )
				{
					if ( CompileWaterRipple( part ) is { } ripple )
						waterRipples.Add( ripple );
				}
				else if ( ShieldImpactTag.IsShieldImpact( part.Type ) )
				{
					if ( CompileShieldImpact( part ) is { } shield )
						shieldImpacts.Add( shield );
				}
			}

			events.Add( new Gen3EventDefinition
			{
				Event = ev,
				Delay = ev.Delay,
				Duration = ev.Duration,
				SkipFraction = ev.SkipFraction,
				Flags = ev.Flags,
				Systems = systems.ToArray(),
				Sounds = sounds.ToArray(),
				ScreenEffects = screenEffects.ToArray(),
				LightVolumes = volumes.ToArray(),
				Lights = lights.ToArray(),
				CheapEmitters = cheapEmitters.ToArray(),
				WaterRipples = waterRipples.ToArray(),
				ShieldImpacts = shieldImpacts.ToArray(),
			} );
		}

		var loopingSounds = effect.GetLoopingSounds()
			.Where( l => l.Sound is { Address: not 0 } && !string.IsNullOrEmpty( l.Sound.Path ) )
			.Select( l => l.Sound.Path )
			.Distinct()
			.ToArray();

		return new Gen3EffectDefinition
		{
			Game = tag.Cache.Game.Ident,
			Path = tag.Path,
			FirstPerson = firstPerson,
			Tag = effect,
			Events = events.ToArray(),
			Locations = effect.Locations,
			LoopingSound = loopingSounds.Length > 0 ? loopingSounds[0] : null,
			LoopingSounds = loopingSounds,
			LoopStartEvent = effect.LoopStartEvent,
			Parallel = effect.RunsEventsInParallel,
			DeletedWhenDeactivated = effect.DeletedWhenAttachmentDeactivates,
			ReusesParts = !effect.DoesNotReusePartsWhenLooping,
			LongestRun = effect.Events.Sum( e => MathF.Max( e.Delay.X, e.Delay.Y ) + MathF.Max( e.Duration.X, e.Duration.Y ) ),
			LongestLife = longestLife,
		};
	}

	// A light volume system an object carries by itself, as an effect of one event that shows it for ever at the root.
	Gen3EffectDefinition CompileLightVolumeEffect( TagEntry tag )
	{
		if ( LightVolumes( tag ) is not { Length: > 0 } volumes )
			return null;

		var always = new System.Numerics.Vector2( 1e9f, 1e9f );
		return new Gen3EffectDefinition
		{
			Game = tag.Cache.Game.Ident,
			Path = tag.Path,
			Events = [new Gen3EventDefinition { Duration = always, Systems = [], Sounds = [], LightVolumes = [new Gen3LightVolumePart { Location = 0, Volumes = volumes }] }],
			Locations = [""],
		};
	}

	// The caller has already selected the effect's camera variant.
	Gen3SystemDefinition CompileSystem( EffectParticleSystem system )
	{
		if ( system.Disabled || system.NotRendered || Particle( system.Particle ) is not { } particle )
			return null;

		var isReach = Gen3ParticleInputs.IsReachGame( system.Particle?.Cache.Game.Ident );
		var emitters = system.Emitters.Select( e => new Gen3EmitterDefinition
		{
			Emitter = e,
			Movement = Movement( e, isReach ),
			CustomPoints = e.Shape == EmissionShape.CustomPoints && ParticleEmitterCustomPointsTag.IsCustomPoints( e.GetCustomShape() )
				? new ParticleEmitterCustomPointsTag( e.GetCustomShape() ).Points.ToArray()
				: null,
			SharedLook = !PerParticle( e.ParticleSize, isReach ) && !PerParticle( e.Scale, isReach ) && !PerParticle( e.Tint, isReach ) && !PerParticle( e.Alpha, isReach ),
		} ).ToArray();

		return emitters.Length == 0 ? null : new Gen3SystemDefinition { System = system, Particle = particle, Emitters = emitters };
	}

	public static bool PerParticle( ParticleProperty p, bool isReach = false ) => Gen3ParticleInputs.UsesPerParticle( p, isReach );

	Gen3VectorField VectorField( TagEntry bitmapTag )
	{
		if ( bitmapTag is null || bitmapTag.Address == 0 || string.IsNullOrEmpty( bitmapTag.Path ) )
			return null;
		var key = (bitmapTag.Cache.FilePath, bitmapTag.Path);
		lock ( VectorFields )
		{
			if ( VectorFields.TryGetValue( key, out var cached ) )
				return cached;
		}
		var loaded = Gen3VectorField.Load( bitmapTag );
		lock ( VectorFields )
			VectorFields[key] = loaded;
		return loaded;
	}

	// The emitter's own copy of its movement (the template's, copied in by the tools).
	Gen3Movement Movement( EffectEmitter e, bool isReach )
	{
		var turbulenceTexture = e.GetTurbulenceTexture();
		var hasTurbulence = e.Movements.Any( m => m.Type == Gen3ParticleMovement.TurbulenceType ) && turbulenceTexture is { Address: not 0 };
		var collisionFlags = isReach ? e.CollisionFlags : (e.CollidesWithStructure ? Gen3ParticleMovement.CollideStructure : 0);
		return new()
		{
			Gravity = e.MovementParameter( Gen3ParticleMovement.PhysicsType, 0 ),
			Drag = e.MovementParameter( Gen3ParticleMovement.PhysicsType, 1 ),
			AngularDrag = e.MovementParameter( Gen3ParticleMovement.PhysicsType, 2 ),
			Friction = e.MovementParameter( Gen3ParticleMovement.ColliderType, Gen3ParticleMovement.ColliderFriction ),
			Elasticity = e.MovementParameter( Gen3ParticleMovement.ColliderType, Gen3ParticleMovement.ColliderElasticity ),
			TurbulenceAmplitude = e.MovementParameter( Gen3ParticleMovement.TurbulenceType, Gen3ParticleMovement.TurbulenceAmplitude ),
			TurbulenceUOffset = e.MovementParameter( Gen3ParticleMovement.TurbulenceType, Gen3ParticleMovement.TurbulenceUOffset ),
			TurbulenceVOffset = e.MovementParameter( Gen3ParticleMovement.TurbulenceType, Gen3ParticleMovement.TurbulenceVOffset ),
			TurbulenceUScale = e.MovementParameter( Gen3ParticleMovement.TurbulenceType, Gen3ParticleMovement.TurbulenceUScale ),
			TurbulenceVScale = e.MovementParameter( Gen3ParticleMovement.TurbulenceType, Gen3ParticleMovement.TurbulenceVScale ),
			TurbulenceField = hasTurbulence ? VectorField( turbulenceTexture ) : null,
			CollisionFlags = collisionFlags,
			Physics = e.HasPhysics && e.Movements.Any( m => m.Type == Gen3ParticleMovement.PhysicsType ),
			Collides = collisionFlags != 0 && e.Movements.Any( m => m.Type == Gen3ParticleMovement.ColliderType ),
			Turbulence = hasTurbulence,
		};
	}

	Gen3CheapLibraryDefinition CheapLibrary( TagEntry tag )
	{
		if ( !CheapParticleTypeLibraryTag.IsTypeLibrary( tag ) || string.IsNullOrEmpty( tag.Path ) )
			return null;
		var key = (tag.Cache.FilePath, tag.Path);
		Touch( key.FilePath );
		lock ( CheapLibraries )
		{
			if ( CheapLibraries.TryGetValue( key, out var cached ) )
				return cached;
		}

		Gen3CheapLibraryDefinition compiled = null;
		try
		{
			var library = new CheapParticleTypeLibraryTag( tag );
			var looks = new Gen3ParticleDefinition[library.Types.Count];
			var materials = new Dictionary<(int Bitmap, bool Additive), Material>();
			for ( var i = 0; i < library.Types.Count; i++ )
			{
				var type = library.Types[i];
				if ( type.TextureIndex < 0 || type.TextureIndex >= library.Bitmaps.Count )
					continue;
				var bitmap = library.Bitmaps[type.TextureIndex];
				if ( bitmap is null || bitmap.Address == 0 || string.IsNullOrEmpty( bitmap.Path ) )
					continue;

				var matKey = (type.TextureIndex, type.Additive);
				if ( !materials.TryGetValue( matKey, out var material ) )
				{
					var texture = Texture.Load( mount.TexturePath( bitmap.Path, 0 ) );
					if ( texture is not null && !texture.IsError )
					{
						material = Material.Create( $"halo3 cheap particle {bitmap.Path} {(type.Additive ? "add" : "alpha")}", ShaderPath, anonymous: true ).AsTranslucent();
						if ( material is not null )
						{
							material.SetFeature( "F_BLEND_MODE", type.Additive ? 1 : 3 );
							material.Set( "g_flAlbedoMode", 0f );
							material.Set( "g_flExposureStops", mount.Materials.CameraExposure( tag.Cache ) );
							material.Set( "g_flAltExposure", 1f );
							mount.Materials.ApplyEffectFog( material, tag.Cache.Game.Look == Gen3Look.Reach, tag.Cache, extinctionOnly: type.Additive );
							material.Set( "g_tBaseMap", texture );
							material.Set( "g_flBaseMapSrgb", ShaderBitmaps.IsSrgb( bitmap, 0 ) ? 1f : 0f );
						}
					}
					materials[matKey] = material;
				}

				if ( material is not null )
				{
					looks[i] = new Gen3ParticleDefinition
					{
						Material = material,
						Adds = type.Additive,
						DefaultBillboard = type.ScreenFacing ? 0 : 2,
						Frames = [new Vector4( 0, 0, 1, 1 )],
						SpriteRect = new Vector4( -0.5f, -0.5f, 1, 1 ),
					};
				}
			}

			compiled = new Gen3CheapLibraryDefinition
			{
				Tag = library,
				Looks = looks,
				TurbulenceField = VectorField( library.TurbulenceTexture ),
			};
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"Couldn't read the cheap particle library {tag.Path}: {e.Message}" );
		}

		lock ( CheapLibraries )
			CheapLibraries[key] = compiled;
		return compiled;
	}

	Gen3CheapEmitterPart CompileCheapEmitter( EffectPart part )
	{
		var emitter = new CheapParticleEmitterTag( part.Type );
		var library = CheapLibrary( emitter.TypeLibrary );
		if ( library is null )
			return null;

		var weighted = new List<(int TypeIndex, float Weight)>( 4 );
		var total = 0f;
		foreach ( var tw in emitter.Types )
		{
			var idx = library.Tag.FindTypeIndex( tw.Name );
			if ( idx >= 0 && library.Looks[idx] is not null )
			{
				weighted.Add( (idx, tw.Weight) );
				total += tw.Weight;
			}
		}
		if ( weighted.Count == 0 || total <= 0 )
			return null;

		return new Gen3CheapEmitterPart
		{
			Location = part.Location,
			Emitter = emitter,
			Library = library,
			WeightedTypes = weighted.ToArray(),
			TotalWeight = total,
			PositionField = VectorField( emitter.PositionTexture ),
			VelocityField = VectorField( emitter.VelocityTexture ),
			Offset = new Vector3( part.RelativeOffset.X, part.RelativeOffset.Y, part.RelativeOffset.Z ),
			Orientation = Rotation.From( -part.RelativeOrientation.Y.RadianToDegree(), part.RelativeOrientation.X.RadianToDegree(), 0 ),
		};
	}

	Texture WaterRipplePattern()
	{
		lock ( Gels )
		{
			if ( _waterRipplePatternLoaded )
				return _waterRipplePattern;
		}
		var texture = Texture.Load( mount.TexturePath( WaterRipplePatternPath ) );
		var loaded = texture is null || texture.IsError ? null : texture;
		lock ( Gels )
		{
			_waterRipplePattern = loaded;
			_waterRipplePatternLoaded = true;
		}
		return loaded;
	}

	Gen3WaterRipplePart CompileWaterRipple( EffectPart part )
	{
		var pattern = WaterRipplePattern();
		if ( pattern is null )
			return null;
		return new Gen3WaterRipplePart
		{
			Location = part.Location,
			Tag = new WaterRippleTag( part.Type ),
			Pattern = pattern,
			Offset = new Vector3( part.RelativeOffset.X, part.RelativeOffset.Y, part.RelativeOffset.Z ),
			Orientation = Rotation.From( -part.RelativeOrientation.Y.RadianToDegree(), part.RelativeOrientation.X.RadianToDegree(), 0 ),
		};
	}

	Gen3ShieldImpactPart CompileShieldImpact( EffectPart part )
	{
		var tag = new ShieldImpactTag( part.Type );
		var key = (part.Type.Cache.FilePath, part.Type.Path);
		(Material Material, Texture Osc0, Texture Osc1) look;
		lock ( ShieldImpactLooks )
		{
			if ( !ShieldImpactLooks.TryGetValue( key, out look ) )
			{
				var material = Material.Create( $"reach shield impact {part.Type.Path}", ShieldImpactShaderPath, anonymous: true ).AsTranslucent();
				if ( material is not null )
				{
					material.Set( "g_flShieldWorldScale", Halo3Mount.WorldScale );
					if ( LoadShieldTexture( tag.PlasmaNoiseTexture0 ) is { } p0 )
					{
						material.Set( "g_tPlasmaNoise0", p0 );
						material.Set( "g_flHasPlasmaNoise0", 1f );
					}
					if ( LoadShieldTexture( tag.PlasmaNoiseTexture1 ) is { } p1 )
					{
						material.Set( "g_tPlasmaNoise1", p1 );
						material.Set( "g_flHasPlasmaNoise1", 1f );
					}
				}
				look = (material, LoadShieldTexture( tag.OscillationTexture0 ), LoadShieldTexture( tag.OscillationTexture1 ));
				ShieldImpactLooks[key] = look;
			}
		}

		if ( look.Material is null )
			return null;

		return new Gen3ShieldImpactPart
		{
			Location = part.Location,
			Tag = tag,
			Material = look.Material,
			OscillationTexture0 = look.Osc0,
			OscillationTexture1 = look.Osc1,
			Offset = new Vector3( part.RelativeOffset.X, part.RelativeOffset.Y, part.RelativeOffset.Z ),
			Orientation = Rotation.From( -part.RelativeOrientation.Y.RadianToDegree(), part.RelativeOrientation.X.RadianToDegree(), 0 ),
		};
	}

	Texture LoadShieldTexture( TagEntry bitmapTag )
	{
		if ( bitmapTag is null || bitmapTag.Address == 0 || string.IsNullOrEmpty( bitmapTag.Path ) )
			return null;
		var texture = Texture.Load( mount.TexturePath( bitmapTag.Path ) );
		return texture is null || texture.IsError ? null : texture;
	}

	// halo3_particle.shader's albedo modes, by shaders\particle's albedo option.
	static int AlbedoMode( string option ) => option switch
	{
		"diffuse_plus_billboard_alpha" => 1,
		"palettized" => 2,
		"palettized_plus_billboard_alpha" => 3,
		"diffuse_plus_sprite_alpha" => 4,
		"palettized_plus_sprite_alpha" => 5,
		_ => 0,
	};

	static readonly string[] BlendModes = ["opaque", "additive", "multiply", "alpha_blend", "double_multiply", "maximum", "multiply_add", "add_src_times_dstalpha", "add_src_times_srcalpha", "inv_alpha_blend", "pre_multiplied_alpha"];

	public Gen3ParticleDefinition Particle( TagEntry tag )
	{
		if ( !ParticleTag.IsParticle( tag ) || string.IsNullOrEmpty( tag.Path ) )
			return null;

		var key = (tag.Cache.FilePath, tag.Path);
		Touch( key.FilePath );
		lock ( Particles )
		{
			if ( Particles.TryGetValue( key, out var cached ) )
				return cached;
		}

		Gen3ParticleDefinition result = null;
		try
		{
			result = CompileParticle( tag );
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"Couldn't read the particle {tag.Path}: {e.Message}" );
		}

		lock ( Particles )
			Particles[key] = result;
		return result;
	}

	readonly Dictionary<(string Map, string Path), Gen3LightVolumeDefinition[]> Volumes = new();

	// A light volume system's volumes that can be drawn (a base map), compiled once per map and path.
	Gen3LightVolumeDefinition[] LightVolumes( TagEntry tag )
	{
		if ( !LightVolumeTag.IsLightVolume( tag ) || string.IsNullOrEmpty( tag.Path ) )
			return null;

		var key = (tag.Cache.FilePath, tag.Path);
		Touch( key.FilePath );
		lock ( Volumes )
		{
			if ( Volumes.TryGetValue( key, out var cached ) )
				return cached;
		}

		var result = new List<Gen3LightVolumeDefinition>();
		try
		{
			foreach ( var volume in new LightVolumeTag( tag ).Volumes )
			{
				if ( volume.BaseMap is null )
					continue;

				var blend = Array.IndexOf( BlendModes, volume.Option( "blend_mode" ) ?? "additive" );
				var material = Material.Create( $"halo3 light volume {tag.Path} {volume.Name}", ShaderPath, anonymous: true ).AsTranslucent();
				if ( material is null )
					continue;

				material.SetFeature( "F_BLEND_MODE", blend < 0 ? 1 : blend );
				material.Set( "g_flAlbedoMode", 0f );
				material.Set( "g_flExposureStops", mount.Materials.CameraExposure( tag.Cache ) );

				// MCC's light volume VS exposes the colour by g_alt_exposure.y (the self-illumination exposure) for every blend mode but multiply.
				material.Set( "g_flAltExposure", 1f );
				SetFog( material, volume.Option( "fog" ) == "on", tag.Cache );
				var texture = Texture.Load( mount.TexturePath( volume.BaseMap.Path, Math.Max( 0, volume.BaseMapIndex ) ) );
				if ( texture is null || texture.IsError )
					continue;
				material.Set( "g_tBaseMap", texture );
				material.Set( "g_flBaseMapSrgb", ShaderBitmaps.IsSrgb( volume.BaseMap, volume.BaseMapIndex ) ? 1f : 0f );

				result.Add( new Gen3LightVolumeDefinition
				{
					Volume = volume,
					Look = new Gen3ParticleDefinition { Material = material, Adds = blend is 1 or 5 or 6 or 7 or 8 or < 0, Frames = [new Vector4( 0, 0, 1, 1 )], SpriteRect = new Vector4( -0.5f, -0.5f, 1, 1 ) },
				} );
			}
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"Couldn't read the light volume {tag.Path}: {e.Message}" );
		}

		var array = result.ToArray();
		lock ( Volumes )
			Volumes[key] = array;
		return array;
	}

	// specialized_rendering distortion (and _expensive; the _diffuse kinds aren't used by any map): the offset map and the template's distortion_scale and depth_fade_range.
	Gen3ParticleDefinition CompileDistortion( ParticleTag particle, ShaderTag shader, string special )
	{
		if ( shader.Texture( "base_map" ) is not { Bitmap: not null } map )
			return null;
		var texture = Texture.Load( mount.TexturePath( map.Bitmap.Path, Math.Max( 0, map.BitmapIndex ) ) );
		if ( texture is null || texture.IsError )
			return null;

		var frames = particle.Frames.Select( f => new Vector4( f.X, f.Y, f.Z, f.W ) ).ToArray();
		return new Gen3ParticleDefinition
		{
			Tag = particle,
			Frames = frames.Length > 0 ? frames : [new Vector4( 0, 0, 1, 1 )],
			SpriteRect = new Vector4( particle.SpriteRectangle.X, particle.SpriteRectangle.Y, particle.SpriteRectangle.Z, particle.SpriteRectangle.W ),
			Distortion = new Gen3DistortionLook
			{
				Texture = texture.Index,
				Source = texture,
				DepthFadeRange = shader.Scalar( "depth_fade_range", 0 ) * Halo3Mount.WorldScale,
				Scale = shader.Scalar( "distortion_scale", 1 ),
				Expensive = special.Contains( "expensive" ),
			},
		};
	}

	// Render methods with fog on take the map's atmosphere fog, as halo3_shader's materials do.
	void SetFog( Material material, bool fog, CacheFile cache ) => mount.Materials.ApplyEffectFog( material, fog, cache );

	Gen3ParticleDefinition CompileParticle( TagEntry tag )
	{
		var particle = new ParticleTag( tag );
		var shader = ShaderTag.Get( tag );

		// Mesh particles need their models.
		if ( shader?.Definition is null || particle.IsModelParticle )
			return null;
		if ( shader.Option( "specialized_rendering" ) is { } special && special != "none" )
			return special.StartsWith( "distortion" ) ? CompileDistortion( particle, shader, special ) : null;

		var blend = Array.IndexOf( BlendModes, shader.Option( "blend_mode" ) ?? "alpha_blend" );
		if ( blend < 0 )
			blend = 3;

		var material = Material.Create( $"halo3 particle {tag.Path}", ShaderPath, anonymous: true ).AsTranslucent();
		if ( material is null )
			return null;

		material.SetFeature( "F_BLEND_MODE", blend );
		material.Set( "g_flAlbedoMode", (float)AlbedoMode( shader.Option( "albedo" ) ) );
		material.Set( "g_flFrameBlend", shader.Option( "frame_blend" ) == "on" ? 1f : 0f );
		material.Set( "g_flBlackPoint", shader.Option( "black_point" ) == "on" ? 1f : 0f );
		material.Set( "g_flDepthFadeRange", shader.Option( "depth_fade" ) == "on" ? shader.Scalar( "depth_fade_range", 0.25f ) * Halo3Mount.WorldScale : 0f );
		var selfIllum = shader.Option( "self_illumination" ) == "constant_color" ? shader.Vector( "self_illum_color", System.Numerics.Vector4.Zero ) : System.Numerics.Vector4.Zero;
		material.Set( "g_vSelfIllumColor", new Vector3( selfIllum.X, selfIllum.Y, selfIllum.Z ) * selfIllum.W );
		material.Set( "g_flExposureStops", mount.Materials.CameraExposure( tag.Cache ) );
		material.Set( "g_flAltExposure", 1f );

		// render_targets ldr_only: MCC writes these only to its 8-bit LDR target, never the HDR one bloom is built from.
		material.Set( "g_flLdrOnly", shader.Option( "render_targets" ) == "ldr_only" ? 1f : 0f );
		SetFog( material, shader.Option( "fog" ) == "on", tag.Cache );

		var hasBase = false;
		var hasPalette = false;
		foreach ( var (name, slot) in new[] { ("base_map", "BaseMap"), ("palette", "Palette"), ("alpha_map", "AlphaMap") } )
		{
			if ( shader.Texture( name ) is not { Bitmap: not null } texture )
				continue;

			var loaded = Texture.Load( mount.TexturePath( texture.Bitmap.Path, Math.Max( 0, texture.BitmapIndex ) ) );
			if ( loaded is null || loaded.IsError )
				continue;

			material.Set( $"g_t{slot}", loaded );
			material.Set( $"g_fl{slot}Srgb", ShaderBitmaps.IsSrgb( texture.Bitmap, texture.BitmapIndex ) ? 1f : 0f );
			hasBase |= slot == "BaseMap";
			hasPalette |= slot == "Palette";
		}

		// Reach stores some particle palettes directly on prt3 +0xC8 instead of inside the render method.
		if ( !hasPalette && particle.GetPalette() is { Address: not 0 } paletteTag && !string.IsNullOrEmpty( paletteTag.Path ) )
		{
			var loaded = Texture.Load( mount.TexturePath( paletteTag.Path, 0 ) );
			if ( loaded is not null && !loaded.IsError )
			{
				material.Set( "g_tPalette", loaded );
				material.Set( "g_flPaletteSrgb", ShaderBitmaps.IsSrgb( paletteTag, 0 ) ? 1f : 0f );
			}
		}

		if ( !hasBase )
			return null;

		var frames = particle.Frames.Select( f => new Vector4( f.X, f.Y, f.Z, f.W ) ).ToArray();
		return new Gen3ParticleDefinition
		{
			Tag = particle,
			Material = material,
			Adds = blend is 1 or 5 or 6 or 7 or 8,
			Frames = frames.Length > 0 ? frames : [new Vector4( 0, 0, 1, 1 )],
			SpriteRect = new Vector4( particle.SpriteRectangle.X, particle.SpriteRectangle.Y, particle.SpriteRectangle.Z, particle.SpriteRectangle.W ),
			FrameBlend = shader.Option( "frame_blend" ) == "on",
			FirstCollisionEffect = particle.Attachments.FirstOrDefault( a => a.Trigger == 3 && EffectTag.IsEffect( a.Type ) )?.Type,
			CollisionEffect = particle.Attachments.FirstOrDefault( a => a.Trigger == 1 && EffectTag.IsEffect( a.Type ) )?.Type,
			DeathEffect = particle.Attachments.FirstOrDefault( a => a.Trigger == 2 && EffectTag.IsEffect( a.Type ) )?.Type,
		};
	}
}
