using System.Collections.Concurrent;
using System.Linq.Expressions;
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

	// The folder the engine loaded a mount from (mounts/<folder>/), or null.
	public static BaseFileSystem MountFolder( BaseGameMount mount )
	{
		try { return Property( EngineHooks.MountProjectFileSystem )?.GetValue( mount ) as BaseFileSystem; }
		catch ( Exception ) { return null; }
	}

	// Adds a file system to an aggregate one such as FileSystem.Mounted (once, however often it's asked); false without the hook.
	public static bool MountFileSystem( BaseFileSystem aggregate, BaseFileSystem files )
	{
		var method = Method( EngineHooks.FileSystemMount );
		if ( method is null || aggregate is null || files is null )
			return false;

		try
		{
			method.Invoke( aggregate, [files] );
			return true;
		}
		catch ( TargetInvocationException )
		{
			return false;
		}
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

	sealed record OpusCalls( Func<int, int, IntPtr> Open, Func<IntPtr, IntPtr, int, IntPtr, int, int> Decode, Action<IntPtr> Close );

	static readonly Lazy<OpusCalls> Opus = new( BindOpus );

	// Opens a 48 kHz Opus stream on s&box's native libopus (NativeEngine.OpusDecoder, behind SoundFile.FromOpusPackets), safe off the main thread; null without the hooks.
	public static Func<int, global::Blam.Audio.IOpusStream> OpenOpus => Opus.Value is { } calls ? channels => new OpusStream( calls, channels ) : null;

	static OpusCalls BindOpus()
	{
		var open = Method( EngineHooks.OpusOpen );
		var decode = Method( EngineHooks.OpusDecode );
		var close = Method( EngineHooks.OpusClose );
		var pointer = Field( EngineHooks.OpusPointer );
		if ( open is null || decode is null || close is null || pointer is null )
			return null;

		try
		{
			// The decoder is a struct around its native pointer, so each call rebuilds it from the pointer.
			var self = Expression.Parameter( typeof( IntPtr ) );
			var decoder = Expression.MemberInit( Expression.New( open.ReturnType ), Expression.Bind( pointer, self ) );
			var rate = Expression.Parameter( typeof( int ) );
			var channels = Expression.Parameter( typeof( int ) );
			var packet = Expression.Parameter( typeof( IntPtr ) );
			var bytes = Expression.Parameter( typeof( int ) );
			var pcm = Expression.Parameter( typeof( IntPtr ) );
			var frames = Expression.Parameter( typeof( int ) );
			return new OpusCalls(
				Expression.Lambda<Func<int, int, IntPtr>>( Expression.Field( Expression.Call( open, rate, channels ), pointer ), rate, channels ).Compile(),
				Expression.Lambda<Func<IntPtr, IntPtr, int, IntPtr, int, int>>( Expression.Call( decoder, decode, packet, bytes, pcm, frames ), self, packet, bytes, pcm, frames ).Compile(),
				Expression.Lambda<Action<IntPtr>>( Expression.Call( decoder, close ), self ).Compile() );
		}
		catch ( Exception e ) when ( e is ArgumentException or InvalidOperationException )
		{
			return null;
		}
	}

	// One native decoder with pinned packet and PCM buffers for the calls.
	sealed class OpusStream : global::Blam.Audio.IOpusStream
	{
		const int MaxFrames = 5760;

		readonly OpusCalls _calls;
		readonly int _channels;
		readonly byte[] _packet = new byte[short.MaxValue];
		readonly short[] _pcm;
		GCHandle _packetPin, _pcmPin;
		IntPtr _decoder;

		public OpusStream( OpusCalls calls, int channels )
		{
			_calls = calls;
			_channels = channels;
			_pcm = new short[MaxFrames * channels];
			_decoder = calls.Open( 48000, channels );
			if ( _decoder == IntPtr.Zero )
				throw new InvalidOperationException( "s&box couldn't open an Opus decoder" );

			_packetPin = GCHandle.Alloc( _packet, GCHandleType.Pinned );
			_pcmPin = GCHandle.Alloc( _pcm, GCHandleType.Pinned );
		}

		public int Decode( ReadOnlySpan<byte> packet, Span<short> pcm )
		{
			ObjectDisposedException.ThrowIf( _decoder == IntPtr.Zero, this );
			if ( packet.Length > _packet.Length )
				throw new InvalidDataException( $"Opus packet of {packet.Length} bytes" );

			packet.CopyTo( _packet );
			var frames = _calls.Decode( _decoder, _packetPin.AddrOfPinnedObject(), packet.Length, _pcmPin.AddrOfPinnedObject(), Math.Min( MaxFrames, pcm.Length / _channels ) );
			if ( frames < 0 )
				throw new InvalidDataException( $"libopus error {frames}" );

			_pcm.AsSpan( 0, frames * _channels ).CopyTo( pcm );
			return frames;
		}

		public void Dispose()
		{
			if ( _decoder == IntPtr.Zero )
				return;

			_calls.Close( _decoder );
			_decoder = IntPtr.Zero;
			_packetPin.Free();
			_pcmPin.Free();
		}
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

	static readonly Lazy<Func<SceneObject, bool>> DropEmptyAttributesCall = new( BindDropEmptyAttributes );

	static Func<SceneObject, bool> BindDropEmptyAttributes()
	{
		var attributesField = Field( EngineHooks.SceneObjectAttributes );
		var isEmpty = Property( EngineHooks.RenderAttributesIsEmpty );
		var notifyChanged = Method( EngineHooks.SceneObjectNotifyChanged );
		var change = EnumValue( EngineHooks.AttributesChange );
		if ( attributesField is null || isEmpty is null || notifyChanged is null || change is null )
			return null;

		try
		{
			var so = Expression.Parameter( typeof( SceneObject ), "so" );
			var attrs = Expression.Variable( attributesField.FieldType, "attrs" );
			var ret = Expression.Label( typeof( bool ) );
			var body = Expression.Block(
				[attrs],
				Expression.IfThen(
					Expression.Equal( so, Expression.Constant( null, typeof( SceneObject ) ) ),
					Expression.Return( ret, Expression.Constant( false ) ) ),
				Expression.Assign( attrs, Expression.Field( so, attributesField ) ),
				Expression.IfThen(
					Expression.OrElse(
						Expression.Equal( attrs, Expression.Constant( null, attributesField.FieldType ) ),
						Expression.Not( Expression.Property( attrs, isEmpty ) ) ),
					Expression.Return( ret, Expression.Constant( false ) ) ),
				Expression.Assign( Expression.Field( so, attributesField ), Expression.Constant( null, attributesField.FieldType ) ),
				Expression.Call( so, notifyChanged, Expression.Constant( change, change.GetType() ) ),
				Expression.Label( ret, Expression.Constant( true ) ) );
			return Expression.Lambda<Func<SceneObject, bool>>( body, so ).Compile();
		}
		catch ( Exception e ) when ( e is ArgumentException or InvalidOperationException )
		{
			return null;
		}
	}

	// Whether DropEmptyAttributes can do anything.
	public static bool CanDropEmptyAttributes => DropEmptyAttributesCall.Value is not null;

	// Drops a scene object's attribute set while nothing is set in it, telling the renderer; false when it kept it.
	public static bool DropEmptyAttributes( SceneObject sceneObject )
	{
		if ( DropEmptyAttributesCall.Value is not { } drop )
			return false;

		try
		{
			return drop( sceneObject );
		}
		catch ( Exception )
		{
			return false;
		}
	}

	// Cameras.

	static readonly Lazy<Action<CameraComponent>> LastLayerReadsMotionCall = new( BindLastLayerReadsMotion );

	static Action<CameraComponent> BindLastLayerReadsMotion()
	{
		var postProcess = Property( EngineHooks.CameraPostProcess );
		var readsMotion = Method( EngineHooks.LastLayerReadsMotion );
		if ( postProcess is null || readsMotion is null )
			return null;

		try
		{
			var camera = Expression.Parameter( typeof( CameraComponent ), "camera" );
			var layers = Expression.Variable( postProcess.PropertyType, "layers" );
			Expression invoke = postProcess.PropertyType.IsValueType
				? Expression.Call( layers, readsMotion )
				: Expression.IfThen(
					Expression.NotEqual( layers, Expression.Constant( null, postProcess.PropertyType ) ),
					Expression.Call( layers, readsMotion ) );
			var body = Expression.IfThen(
				Expression.NotEqual( camera, Expression.Constant( null, typeof( CameraComponent ) ) ),
				Expression.Block(
					[layers],
					Expression.Assign( layers, Expression.Property( camera, postProcess ) ),
					invoke ) );
			return Expression.Lambda<Action<CameraComponent>>( body, camera ).Compile();
		}
		catch ( Exception e ) when ( e is ArgumentException or InvalidOperationException )
		{
			return null;
		}
	}

	// Whether a camera's post-processing can be told it reads objects' motion.
	public static bool CanReadMotion => LastLayerReadsMotionCall.Value is not null;

	// Tells a camera's post-processing that its last layer reads objects' motion, so Borealis resolves it.
	public static void LastLayerReadsMotion( CameraComponent camera )
	{
		if ( LastLayerReadsMotionCall.Value is not { } call )
			return;

		try
		{
			call( camera );
		}
		catch ( Exception )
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
