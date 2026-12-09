using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Sandbox.Mounting.Blam;

// Every non-public s&box access the mount makes, bound from the hooks in EngineHooks; each one does nothing (or answers as if the engine had nothing to say) when its hook is missing, so a feature loses only what the hook gave it.
static class EngineInternals
{
	static readonly ConcurrentDictionary<EngineHook, MemberInfo> Bound = new();
	static int _reported;

	// Binds every hook once and logs one line naming any the running engine doesn't have.
	public static void Report( Sandbox.Diagnostics.Logger log )
	{
		if ( System.Threading.Interlocked.Exchange( ref _reported, 1 ) == 1 )
			return;

		var missing = EngineHooks.All.Where( hook => Member( hook ) is null ).ToArray();
		if ( missing.Length > 0 )
			log.Warning( $"This s&box build lacks {missing.Length} engine internal(s) the Halo mounts use: {string.Join( "; ", missing.Select( hook => $"{hook} ({hook.Fallback})" ) )}" );
	}

	public static MemberInfo Member( EngineHook hook ) => Bound.GetOrAdd( hook, Bind );

	static MemberInfo Bind( EngineHook hook )
	{
		try
		{
			return hook.Find( AssemblyNamed( hook.Assembly )?.GetType( hook.Type ) );
		}
		catch ( Exception )
		{
			return null;
		}
	}

	static Assembly AssemblyNamed( string name )
	{
		foreach ( var known in (Assembly[])[typeof( Scene ).Assembly, typeof( BaseFileSystem ).Assembly, typeof( BaseGameMount ).Assembly] )
		{
			if ( known.GetName().Name == name )
				return known;
		}

		return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault( a => a.GetName().Name == name );
	}

	static FieldInfo Field( EngineHook hook ) => Member( hook ) as FieldInfo;
	static PropertyInfo Property( EngineHook hook ) => Member( hook ) as PropertyInfo;
	static MethodInfo Method( EngineHook hook ) => Member( hook ) as MethodInfo;
	static object EnumValue( EngineHook hook ) => Field( hook )?.GetValue( null );

	// Scenes.

	// Every live scene, editor scenes included; only the game's (Scene.All) without the hook.
	public static List<Scene> LiveScenes()
	{
		try
		{
			if ( Property( EngineHooks.AllScenes )?.GetValue( null ) is System.Collections.IEnumerable all )
				return all.OfType<Scene>().ToList();
		}
		catch ( Exception )
		{
		}

		return Scene.All.ToList();
	}

	// Whether the engine is collecting GameObject callbacks into a batch (while a scene file is deserialized); no without the hook.
	public static bool IsCallbackBatchOpen()
	{
		try { return Property( EngineHooks.CallbackBatchCurrent )?.GetValue( null ) is not null; }
		catch ( Exception ) { return false; }
	}

	// The scene a Skybox3D builds from its scene file, or null.
	public static Scene SkyboxScene( Skybox3D skybox )
	{
		try { return Field( EngineHooks.SkyboxScene )?.GetValue( skybox ) as Scene; }
		catch ( Exception ) { return null; }
	}

	// File systems.

	// The Zio file system under a BaseFileSystem, or null.
	public static Zio.IFileSystem InnerFileSystem( BaseFileSystem files )
	{
		try { return Field( EngineHooks.FileSystemInner )?.GetValue( files ) as Zio.IFileSystem; }
		catch ( Exception ) { return null; }
	}

	// Sounds.

	delegate object FromOggCall( Span<byte> data );

	static readonly Lazy<Func<byte[], (short[] Pcm, int Channels)>> OggDecoder = new( BindOggDecoder );

	// s&box's native Ogg Vorbis decoder (SoundData.FromOGG, behind SoundFile.FromOgg), which returns PCM and is safe off the main thread; null without the hooks.
	public static Func<byte[], (short[] Pcm, int Channels)> DecodeOgg => OggDecoder.Value;

	static Func<byte[], (short[] Pcm, int Channels)> BindOggDecoder()
	{
		var method = Method( EngineHooks.SoundFromOgg );
		var pcmData = Property( EngineHooks.SoundPcmData );
		var channels = Property( EngineHooks.SoundChannels );
		var bits = Property( EngineHooks.SoundBitsPerSample );
		if ( method is null || pcmData is null || channels is null || bits is null )
			return null;

		FromOggCall fromOgg;
		try { fromOgg = (FromOggCall)Delegate.CreateDelegate( typeof( FromOggCall ), method ); }
		catch ( ArgumentException ) { return null; }

		return ogg =>
		{
			var data = fromOgg( ogg );
			var bytes = (byte[])pcmData.GetValue( data );
			var channelCount = Convert.ToInt32( channels.GetValue( data ) );
			return Convert.ToInt32( bits.GetValue( data ) ) switch
			{
				16 => (MemoryMarshal.Cast<byte, short>( bytes ).ToArray(), channelCount),
				32 => (FromFloat( MemoryMarshal.Cast<byte, float>( bytes ) ), channelCount),
				var b => throw new InvalidDataException( $"s&box decoded Vorbis to {b} bit samples" ),
			};
		};
	}

	static short[] FromFloat( ReadOnlySpan<float> samples )
	{
		var output = new short[samples.Length];
		for ( var i = 0; i < samples.Length; i++ )
			output[i] = (short)Math.Clamp( MathF.Round( samples[i] * 32767f ), -32768f, 32767f );
		return output;
	}

	// Models.

	static readonly Lazy<Func<ModelBuilder, Mesh, int, ulong, ModelBuilder>> AddMeshCall = new( () => Bind<Func<ModelBuilder, Mesh, int, ulong, ModelBuilder>>( EngineHooks.ModelBuilderAddMesh ) );
	static readonly Lazy<Func<ModelBuilder, string, int, int>> GroupChoiceCall = new( () => Bind<Func<ModelBuilder, string, int, int>>( EngineHooks.ModelBuilderGroupChoice ) );

	static T Bind<T>( EngineHook hook ) where T : Delegate
	{
		try { return Method( hook )?.CreateDelegate<T>(); }
		catch ( ArgumentException ) { return null; }
	}

	// Adds a mesh to the LODs in a mask (one bit each) for every body group, or one choice of one, as one mesh; false without the hooks.
	public static bool AddMesh( ModelBuilder builder, Mesh mesh, int lods, string group, int choice )
	{
		var addMesh = AddMeshCall.Value;
		var groupChoice = GroupChoiceCall.Value;
		if ( addMesh is null || (group is not null && groupChoice is null) )
			return false;

		addMesh( builder, mesh, lods, group is null ? ulong.MaxValue : 1UL << groupChoice( builder, group, choice ) );
		return true;
	}

	// Scene objects.

	// Sets the internal NoOcclusionCulling flag on a scene object; false without the hooks.
	public static bool KeepFromOcclusionCulling( SceneObject sceneObject )
	{
		var setFlag = Method( EngineHooks.SetSceneObjectFlag );
		var flag = EnumValue( EngineHooks.NoOcclusionCulling );
		if ( setFlag is null || flag is null )
			return false;

		try
		{
			setFlag.Invoke( sceneObject.Flags, [flag, true] );
			return true;
		}
		catch ( TargetInvocationException )
		{
			return false;
		}
	}

	// Whether DropEmptyAttributes can do anything.
	public static bool CanDropEmptyAttributes => Field( EngineHooks.SceneObjectAttributes ) is not null && Property( EngineHooks.RenderAttributesIsEmpty ) is not null
		&& Method( EngineHooks.SceneObjectNotifyChanged ) is not null && EnumValue( EngineHooks.AttributesChange ) is not null;

	// Drops a scene object's attribute set while nothing is set in it, telling the renderer; false when it kept it.
	public static bool DropEmptyAttributes( SceneObject sceneObject )
	{
		if ( !CanDropEmptyAttributes )
			return false;

		try
		{
			var attributesField = Field( EngineHooks.SceneObjectAttributes );
			if ( attributesField.GetValue( sceneObject ) is not RenderAttributes attributes || Property( EngineHooks.RenderAttributesIsEmpty ).GetValue( attributes ) is not true )
				return false;

			attributesField.SetValue( sceneObject, null );
			Method( EngineHooks.SceneObjectNotifyChanged ).Invoke( sceneObject, [EnumValue( EngineHooks.AttributesChange )] );
			return true;
		}
		catch ( TargetInvocationException )
		{
			return false;
		}
	}

	// Cameras.

	// Whether a camera's post-processing can be told it reads objects' motion.
	public static bool CanReadMotion => Property( EngineHooks.CameraPostProcess ) is not null;

	// Tells a camera's post-processing that its last layer reads objects' motion, so Borealis resolves it.
	public static void LastLayerReadsMotion( CameraComponent camera )
	{
		try
		{
			if ( Property( EngineHooks.CameraPostProcess )?.GetValue( camera ) is { } layers )
				Method( EngineHooks.LastLayerReadsMotion )?.Invoke( layers, null );
		}
		catch ( TargetInvocationException )
		{
		}
	}

	// Maps.

	// Whether a loaded SceneMap can be handed to a MapInstance.
	public static bool CanGiveMapToInstance => Field( EngineHooks.MapInstanceLoadedMap ) is not null;

	// Hands a loaded map to a MapInstance as its own; false without the hook.
	public static bool GiveMapToInstance( MapInstance instance, SceneMap map )
	{
		var field = Field( EngineHooks.MapInstanceLoadedMap );
		if ( field is null )
			return false;

		field.SetValue( instance, map );
		return true;
	}

	// A map's visibility cluster count as the engine read it, "no" when it read none, "?" when it can't be asked.
	public static string ClusterCount( SceneMap map )
	{
		var visibility = Property( EngineHooks.SceneMapVisibility );
		var clusters = Property( EngineHooks.VisibilityClusterCount );
		if ( visibility is null )
			return "?";

		try
		{
			// Four of its clusters are the engine's own (everywhere, outside, sky, sun).
			return visibility.GetValue( map ) is { } read && clusters?.GetValue( read ) is int count ? (count - 4).ToString() : "no";
		}
		catch ( TargetInvocationException )
		{
			return "?";
		}
	}
}
