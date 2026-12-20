using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.HaloScript;

namespace Sandbox.Mounting.Blam.Gen3;

// The built-ins a Halo 3 level's translated HaloScript calls, on the scene the map was built into: scenery animations, object function variables, hiding and scale act on the placed objects, the rest do nothing (logged once).
// Everything a script can read back (animation time left, function ramps) is counted in script ticks from the animation's tag, never from the renderer or the wall clock, so a fast-forward to any tick gives what playing every tick would have.
// Objects the scripts animate are skinned from the start (ScenarioObjectsBuilder), and their effect sites (LevelEffects, tagged with their model node and scaling function) follow their nodes and go on and off with the functions the script sets (Present, every frame).
sealed class Gen3ScriptHost : IHaloScriptHost
{
	const float TickSeconds = 1 / 30f;

	// An animation playing on an object, in frames of its tag (Halo animates at 30 frames a second, a frame a tick at speed 1).
	sealed class Playing
	{
		public string Name;
		public int Frames;
		public float Progress;
		public float Speed = 1;
		public bool Loop;
	}

	// A placed object the scripts name, with its effect sites and optional device state.
	sealed class ScriptObject
	{
		public string Name;
		public GameObject Object;
		public SkinnedModelRenderer Renderer;
		public GameObject Effects;
		public ObjectFunctionSet Functions;
		public readonly ObjectFunctionInterpolation Interpolation = new();
		public Playing Playing;
		public bool IsDevice;
		public bool DeviceDriven;
		public float DevicePosition;
		public float DeviceTarget;
		public float DeviceRate = 1;
		public float DevicePower = 1;
		public readonly Dictionary<string, (float From, float To, float Start, float Length)> Variables = new( StringComparer.OrdinalIgnoreCase );
		public readonly List<(GameObject Go, int Node, Transform Offset)> Followers = new();
		public readonly List<(GameObject Site, string Function)> Gated = new();
		public bool Bound;
		public bool Hidden;
	}

	const int MaxEffectsPerTick = 16;
	const int MaxSoundsPerTick = 16;

	readonly CacheFile _cache;
	readonly Scene _scene;
	readonly Dictionary<string, HsObject> _objects = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<(string Kind, string Name), HsName> _names = new();
	readonly List<ScriptObject> _placed = new();
	readonly Dictionary<(string Graph, string Animation), int> _frames = new();
	readonly HashSet<string> _logged = new();
	readonly Dictionary<string, PrefabFile> _effectPrefabs = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, SoundEvent> _soundEvents = new( StringComparer.OrdinalIgnoreCase );
	readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlayerController, HsObject> _playerObjects = new();
	Dictionary<string, ScenarioPlacement> _placements;
	Dictionary<string, ScenarioTriggerVolume> _triggerVolumes;
	Dictionary<string, ScenarioCutsceneFlag> _cutsceneFlags;
	int _tick;
	long _tickStamp;
	int _tickEffects;
	int _tickSounds;

	public Gen3ScriptHost( CacheFile cache, Scene scene )
	{
		_cache = cache;
		_scene = scene;
	}

	float Seconds => _tick * TickSeconds;

	void LogOnce( string key, string message )
	{
		if ( _logged.Add( key ) )
			Gen3Mount.Of( _cache )?.Logger.Info( $"{_cache.Name}: {message}" );
	}

	// Binds the objects the scripts animate; false while one isn't ready to be measured yet.
	public bool BindAnimated( IEnumerable<string> names )
	{
		var all = true;
		foreach ( var name in names )
		{
			if ( Object( name ).Native is ScriptObject obj && !obj.Bound )
			{
				Bind( obj );
				all &= obj.Bound;
			}
		}
		return all;
	}

	// Each frame: animations at the script's time, sites on their nodes, on while what scales them is above 0.
	public void Present()
	{
		// How far into the current tick this frame is, so animations move smoothly between ticks.
		var fraction = Math.Clamp( (float)System.Diagnostics.Stopwatch.GetElapsedTime( _tickStamp ).TotalSeconds / TickSeconds, 0, 1 );
		foreach ( var obj in _placed )
		{
			if ( !obj.Bound )
				Bind( obj );
			ShowAnimation( obj, fraction );
			Keep( obj );
		}
	}

	// Objects.

	public HsObject Object( string name )
	{
		if ( string.IsNullOrEmpty( name ) || name == "none" )
			return HsObject.None;
		if ( _objects.TryGetValue( name, out var known ) )
			return known;
		var obj = new HsObject( name ) { Native = Find( name ) };
		if ( obj.Native is ScriptObject placed )
			_placed.Add( placed );
		_objects[name] = obj;
		return obj;
	}

	public HsName Name( string kind, string name )
	{
		if ( !_names.TryGetValue( (kind, name), out var known ) )
			_names[(kind, name)] = known = new HsName( kind, name );
		return known;
	}

	static ScriptObject Of( HsObject obj ) => obj?.Native as ScriptObject;

	// The scene object of a placed object ("<file> (<name>)" under the objects roots), with its effects; null when it isn't placed.
	ScriptObject Find( string name )
	{
		var suffix = $" ({name})";
		GameObject found = null;
		foreach ( var root in _scene.Children.Where( c => c.Name is "objects" or "multiplayer" ) )
		{
			found = root.Children.FirstOrDefault( c => c.Name.EndsWith( suffix, StringComparison.OrdinalIgnoreCase ) );
			if ( found is not null )
				break;
		}
		if ( found is null )
			return null;

		var effects = _scene.Children.FirstOrDefault( c => c.Name == "effects" )?.Children.FirstOrDefault( c => c.Name == found.Name );
		_placements ??= new ScenarioTag( _cache.Scenario ).Placements.Where( p => !string.IsNullOrEmpty( p.Name ) && p.Object is not null )
			.GroupBy( p => p.Name, StringComparer.OrdinalIgnoreCase ).ToDictionary( g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase );
		var placement = _placements.GetValueOrDefault( name );
		var objectTag = placement?.Object;
		var isDevice = placement is { IsDevice: true };
		var initialPosition = isDevice ? Math.Clamp( placement.DevicePosition, 0, 1 ) : 0f;
		var machine = isDevice ? MachineTag.Read( objectTag ) : null;
		var rate = machine is { PositionRate: > 0 } ? machine.PositionRate : 1f;

		return new ScriptObject
		{
			Name = name,
			Object = found,
			Renderer = found.GetComponent<SkinnedModelRenderer>(),
			Effects = effects,
			Functions = new ObjectFunctionSet( objectTag ),
			IsDevice = isDevice,
			DevicePosition = initialPosition,
			DeviceTarget = initialPosition,
			DeviceRate = rate,
		};
	}

	// Measures the object's effect sites and locations against its nodes in the rest pose, and notes the sites its functions turn on and off.
	static void Bind( ScriptObject obj )
	{
		if ( obj.Effects is null || !obj.Effects.Tags.Has( LevelEffects.ScriptedTag ) )
		{
			obj.Bound = true;
			return;
		}

		var renderer = obj.Renderer;
		if ( renderer is null || !renderer.IsValid() || renderer.Model is null || !renderer.SceneModel.IsValid() )
			return;

		var bones = renderer.Model.Bones;
		var followers = new List<(GameObject, int, Transform)>();
		var gated = new List<(GameObject, string)>();
		foreach ( var site in obj.Effects.Children )
		{
			foreach ( var go in new[] { site }.Concat( site.Children ) )
			{
				if ( Node( go ) is not int node || node >= bones.AllBones.Count )
					continue;
				if ( !renderer.TryGetBoneTransform( bones.AllBones[node], out var bone ) )
					return;
				followers.Add( (go, node, bone.ToLocal( go.WorldTransform )) );
			}

			foreach ( var tag in site.Tags.TryGetAll() )
			{
				if ( tag.StartsWith( LevelEffects.FunctionTagPrefix, StringComparison.OrdinalIgnoreCase ) )
					gated.Add( (site, tag[LevelEffects.FunctionTagPrefix.Length..]) );
			}
		}

		obj.Followers.AddRange( followers );
		obj.Gated.AddRange( gated );
		obj.Bound = true;
	}

	static int? Node( GameObject go )
	{
		foreach ( var tag in go.Tags.TryGetAll() )
		{
			if ( tag.StartsWith( LevelEffects.NodeTagPrefix, StringComparison.OrdinalIgnoreCase ) && int.TryParse( tag[LevelEffects.NodeTagPrefix.Length..], out var node ) )
				return node;
		}
		return null;
	}

	float? VariableValue( ScriptObject obj, string name )
	{
		if ( !obj.Variables.TryGetValue( name, out var v ) )
			return null;
		var t = v.Length > 0 ? Math.Clamp( (Seconds - v.Start) / v.Length, 0, 1 ) : 1;
		return v.From + (v.To - v.From) * t;
	}

	void Keep( ScriptObject obj )
	{
		if ( !obj.Bound )
			return;

		if ( obj.Renderer.IsValid() && obj.Followers.Count > 0 )
		{
			var bones = obj.Renderer.Model.Bones;
			foreach ( var (go, node, offset) in obj.Followers )
			{
				if ( go.IsValid() && obj.Renderer.TryGetBoneTransform( bones.AllBones[node], out var bone ) )
					go.WorldTransform = bone.ToWorld( offset );
			}
		}

		foreach ( var (site, function) in obj.Gated )
		{
			if ( !site.IsValid() )
				continue;
			obj.Interpolation.Time = Seconds;
			var on = !obj.Hidden && obj.Functions.Value( function, v => VariableValue( obj, v ), obj.Interpolation ) > 0;
			if ( site.Enabled != on )
				site.Enabled = on;
		}
	}

	// The renderer shows the animation (or scripted device position) at the script's time; it doesn't advance it itself.
	void ShowAnimation( ScriptObject obj, float fraction )
	{
		if ( obj.Renderer is not { } renderer || !renderer.IsValid() || renderer.Model is not { } model )
			return;

		if ( obj.Playing is { } playing )
		{
			if ( renderer.Sequence.Name != playing.Name )
			{
				if ( !Enumerable.Range( 0, model.AnimationCount ).Any( i => model.GetAnimationName( i ) == playing.Name ) )
				{
					LogOnce( "anim " + obj.Name + playing.Name, $"{obj.Name} has no animation {playing.Name}" );
					return;
				}
				renderer.Sequence.Looping = playing.Loop;
				renderer.Sequence.Name = playing.Name;
			}

			renderer.PlaybackRate = 0;
			var frame = playing.Progress + playing.Speed * fraction;
			frame = playing.Loop ? frame % playing.Frames : MathF.Min( frame, playing.Frames );
			try
			{
				renderer.Sequence.Time = frame / 30f;
			}
			catch ( Exception )
			{
			}
			return;
		}

		if ( !obj.DeviceDriven )
			return;

		var pos = Math.Clamp( obj.DevicePosition, 0, 1 );
		if ( renderer.Sequence.Name != Gen3ModelAnimations.DevicePosition )
		{
			if ( Enumerable.Range( 0, model.AnimationCount ).Any( i => model.GetAnimationName( i ) == Gen3ModelAnimations.DevicePosition ) )
			{
				renderer.Sequence.Looping = false;
				renderer.Sequence.Name = Gen3ModelAnimations.DevicePosition;
			}
			else
			{
				var pose = pos >= 0.5f ? Gen3ModelAnimations.DeviceOpen : Gen3ModelAnimations.DeviceClosed;
				if ( Enumerable.Range( 0, model.AnimationCount ).Any( i => model.GetAnimationName( i ) == pose ) )
				{
					renderer.Sequence.Looping = true;
					renderer.Sequence.Name = pose;
				}
				return;
			}
		}

		renderer.PlaybackRate = 0;
		var duration = renderer.Sequence.Duration;
		if ( duration > 0 )
		{
			try
			{
				renderer.Sequence.Time = pos * duration;
			}
			catch ( Exception )
			{
			}
		}
	}

	int Frames( string graph, string animation )
	{
		if ( string.IsNullOrEmpty( graph ) || string.IsNullOrEmpty( animation ) )
			return 0;
		if ( !_frames.TryGetValue( (graph, animation), out var frames ) )
		{
			try
			{
				frames = AnimationGraphTag.FrameCount( _cache, graph, animation );
			}
			catch ( Exception e )
			{
				LogOnce( "graph " + graph, $"couldn't read {graph}: {e.Message}" );
			}
			_frames[(graph, animation)] = frames;
		}
		return frames;
	}

	void StartAnimation( HsObject target, string graph, string animation, bool loop )
	{
		if ( Of( target ) is not { } obj )
			return;
		var frames = Frames( graph, animation );
		if ( frames <= 0 )
		{
			LogOnce( "frames " + graph + animation, $"{graph} has no animation {animation}" );
			obj.Playing = null;
			return;
		}
		obj.Playing = new Playing { Name = animation, Frames = frames, Loop = loop };
	}

	// The scheduler.

	public void BeginTick( int tick )
	{
		_tick = tick;
		_tickStamp = System.Diagnostics.Stopwatch.GetTimestamp();
		_tickEffects = 0;
		_tickSounds = 0;
		foreach ( var obj in _placed )
		{
			if ( obj.Playing is { } playing )
			{
				playing.Progress += playing.Speed;
				playing.Progress = playing.Loop ? playing.Progress % playing.Frames : MathF.Min( playing.Progress, playing.Frames );
			}

			if ( obj.DeviceDriven && obj.DevicePower > 0 && obj.DevicePosition != obj.DeviceTarget )
			{
				var step = obj.DeviceRate * TickSeconds;
				var delta = obj.DeviceTarget - obj.DevicePosition;
				obj.DevicePosition = MathF.Abs( delta ) <= step ? obj.DeviceTarget : obj.DevicePosition + MathF.Sign( delta ) * step;
			}
		}
	}

	public void ThreadWoken( string thread )
	{
	}

	public void ThreadFailed( string thread, Exception e ) => Gen3Mount.Of( _cache )?.Logger.Warning( e, $"{_cache.Name}: script {thread} stopped: {e.Message}" );

	public void Call( string function, params object[] args )
	{
		if ( TryCallDevice( function, args, out _ ) )
			return;
		LogOnce( function, $"script function {function} does nothing here" );
	}

	public T Call<T>( string function, params object[] args )
	{
		if ( TryCallDevice( function, args, out var value ) )
			return ConvertResult<T>( value );
		LogOnce( function, $"script function {function} does nothing here" );
		return typeof( T ) == typeof( HsObject ) ? (T)(object)HsObject.None : typeof( T ) == typeof( HsObjectList ) ? (T)(object)HsObjectList.Empty : default;
	}

	bool TryCallDevice( string function, object[] args, out float result )
	{
		result = 0;
		if ( string.IsNullOrEmpty( function ) )
			return false;

		switch ( function.ToLowerInvariant() )
		{
			case "device_set_position":
				SetDevicePosition( AsObject( args, 0 ), AsFloat( args, 1 ), immediate: false );
				return true;
			case "device_set_position_immediate":
				SetDevicePosition( AsObject( args, 0 ), AsFloat( args, 1 ), immediate: true );
				return true;
			case "device_get_position":
				result = GetDevicePosition( AsObject( args, 0 ) );
				return true;
			case "device_set_power":
				SetDevicePower( AsObject( args, 0 ), AsFloat( args, 1 ) );
				return true;
			case "device_get_power":
				result = GetDevicePower( AsObject( args, 0 ) );
				return true;
			default:
				return false;
		}
	}

	void SetDevicePosition( HsObject device, float position, bool immediate )
	{
		if ( Of( device ) is not { } obj )
			return;
		var clamped = Math.Clamp( position, 0, 1 );
		obj.IsDevice = true;
		obj.DeviceDriven = true;
		obj.DeviceTarget = clamped;
		if ( immediate )
			obj.DevicePosition = clamped;
	}

	static float GetDevicePosition( HsObject device ) => Of( device ) is { } obj ? obj.DevicePosition : 0;

	void SetDevicePower( HsObject device, float power )
	{
		if ( Of( device ) is not { } obj )
			return;
		obj.IsDevice = true;
		obj.DevicePower = Math.Clamp( power, 0, 1 );
	}

	static float GetDevicePower( HsObject device ) => Of( device ) is { } obj ? obj.DevicePower : 0;

	HsObject AsObject( object[] args, int index )
	{
		if ( args is null || index < 0 || index >= args.Length )
			return HsObject.None;
		return args[index] switch
		{
			HsObject obj => obj,
			HsObjectList list => list,
			string name => Object( name ),
			_ => HsObject.None,
		};
	}

	static float AsFloat( object[] args, int index )
	{
		if ( args is null || index < 0 || index >= args.Length || args[index] is null )
			return 0;
		return args[index] switch
		{
			float f => f,
			double d => (float)d,
			int i => i,
			short s => s,
			bool b => b ? 1f : 0f,
			IConvertible c => c.ToSingle( System.Globalization.CultureInfo.InvariantCulture ),
			_ => 0,
		};
	}

	static T ConvertResult<T>( float value )
	{
		if ( typeof( T ) == typeof( float ) )
			return (T)(object)value;
		if ( typeof( T ) == typeof( double ) )
			return (T)(object)(double)value;
		if ( typeof( T ) == typeof( int ) )
			return (T)(object)(int)MathF.Round( value );
		if ( typeof( T ) == typeof( short ) )
			return (T)(object)(short)MathF.Round( value );
		if ( typeof( T ) == typeof( bool ) )
			return (T)(object)(value != 0);
		return default;
	}

	public T GetGlobal<T>( string name ) => default;

	public void SetGlobal( string name, object value )
	{
	}

	// Built-ins.

	public void Print( string text )
	{
	}

	public void SceneryAnimationStart( HsObject scenery, string animationGraph, string animation ) => StartAnimation( scenery, animationGraph, animation, false );

	public void SceneryAnimationStartLoop( HsObject scenery, string animationGraph, string animation ) => StartAnimation( scenery, animationGraph, animation, true );

	// Frames left at normal speed, 0 once it's played out.
	public int SceneryGetAnimationTime( HsObject scenery ) => Of( scenery )?.Playing is { } playing ? (int)MathF.Max( MathF.Ceiling( playing.Frames - playing.Progress ), 0 ) : 0;

	public void ObjectSetCustomAnimationSpeed( HsObject obj, float speed )
	{
		if ( Of( obj )?.Playing is { } playing )
			playing.Speed = MathF.Max( speed, 0 );
	}

	public void ObjectSetFunctionVariable( HsObject obj, string variable, float value, float seconds )
	{
		if ( Of( obj ) is not { } target || string.IsNullOrEmpty( variable ) )
			return;
		var current = VariableValue( target, variable ) ?? 0;
		target.Variables[variable] = (current, value, Seconds, MathF.Max( seconds, 0 ));
	}

	public void ObjectClearFunctionVariable( HsObject obj, string variable )
	{
		if ( Of( obj ) is { } target && !string.IsNullOrEmpty( variable ) )
			target.Variables.Remove( variable );
	}

	public void ObjectHide( HsObject obj, bool hidden )
	{
		if ( Of( obj ) is not { } target )
			return;
		target.Hidden = hidden;
		if ( target.Object.IsValid() )
			target.Object.Enabled = !hidden;
		if ( target.Effects.IsValid() )
			target.Effects.Enabled = !hidden;
	}

	public void ObjectSetScale( HsObject obj, float scale, int ticks )
	{
		if ( Of( obj ) is not { } target || scale <= 0 )
			return;
		if ( target.Object.IsValid() )
			target.Object.WorldScale = scale;
		if ( target.Effects.IsValid() )
			target.Effects.WorldScale = scale;
	}

	public void ObjectCinematicVisibility( HsObject obj, bool visible )
	{
	}

	public void EffectNew( string effect, HsName flag )
	{
		if ( string.IsNullOrEmpty( effect ) || ResolveCutsceneFlag( flag ) is not { } csFlag || !_scene.IsValid() )
			return;
		if ( ++_tickEffects > MaxEffectsPerTick )
			return;

		var position = (Vector3)csFlag.Position * Halo3Mount.WorldScale;
		var rotation = Rotation.LookAt( (Vector3)csFlag.Forward, (Vector3)csFlag.Up );
		var transform = new Transform( position, rotation );

		if ( Gen3Mount.Of( _cache ) is not { } mount )
			return;
		var prefabPath = mount.EffectPrefabPath( effect, looping: false );
		if ( !_effectPrefabs.TryGetValue( prefabPath, out var prefab ) )
			_effectPrefabs[prefabPath] = prefab = PrefabFile.Load( prefabPath );

		using ( _scene.Push() )
		{
			if ( prefab is not null )
			{
				var spawned = GameObject.Clone( prefab, transform, parent: null, startEnabled: true, name: System.IO.Path.GetFileName( effect ) );
				if ( spawned.IsValid() )
					spawned.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				return;
			}

			var tag = _cache.FindTag( effect.Replace( '/', '\\' ), "effe" );
			if ( !EffectTag.IsEffect( tag ) )
				return;

			var go = new GameObject( true, System.IO.Path.GetFileName( tag.Path ) );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.WorldTransform = transform;
			var length = Gen3Effects.Build( new EffectTag( tag ), go, looping: false, mapName: _cache.Name );
			if ( go.Components.Get<TemporaryEffect>( FindMode.EverythingInSelf ) is { } temp )
				temp.DestroyAfterSeconds = length + 0.1f;
		}
	}

	public void SoundImpulseStart( string sound, HsObject source, float scale )
	{
		if ( string.IsNullOrEmpty( sound ) || !_scene.IsValid() )
			return;
		if ( ++_tickSounds > MaxSoundsPerTick )
			return;

		if ( Gen3Mount.Of( _cache ) is not { } mount )
			return;
		var eventPath = mount.SoundPath( sound );
		if ( !_soundEvents.TryGetValue( eventPath, out var soundEvent ) )
			_soundEvents[eventPath] = soundEvent = GameResource.Load<SoundEvent>( eventPath );
		if ( soundEvent is null )
			return;

		SoundHandle handle;
		if ( Of( source ) is { } placed && placed.Object.IsValid() )
		{
			handle = Sandbox.Sound.Play( soundEvent, placed.Object.WorldPosition );
			if ( handle is not null && handle.IsValid )
			{
				handle.Parent = placed.Object;
				handle.FollowParent = true;
			}
		}
		else if ( source?.Native is PlayerController player && player.IsValid() )
		{
			handle = Sandbox.Sound.Play( soundEvent, player.WorldPosition );
			if ( handle is not null && handle.IsValid )
			{
				handle.Parent = player.GameObject;
				handle.FollowParent = true;
			}
		}
		else
		{
			handle = Sandbox.Sound.Play( soundEvent );
			if ( handle is not null && handle.IsValid )
			{
				handle.SpacialBlend = 0f;
				handle.DistanceAttenuation = false;
				handle.OcclusionEnabled = false;
			}
		}

		if ( handle is not null && handle.IsValid && scale > 0 && scale != 1 )
			handle.Volume *= Math.Clamp( scale, 0, 2 );
	}

	public bool VolumeTestPlayers( HsName volume )
	{
		if ( ResolveTriggerVolume( volume ) is not { } tv || !_scene.IsValid() )
			return false;

		foreach ( var player in _scene.GetAllComponents<PlayerController>() )
		{
			if ( !player.IsValid() || !player.Active )
				continue;

			var feet = ToHalo( player.WorldPosition );
			if ( tv.Contains( feet ) || tv.Contains( ToHalo( player.WorldPosition + Vector3.Up * 32f ) ) )
				return true;
		}
		return false;
	}

	public bool VolumeTestObject( HsName volume, HsObject obj )
	{
		if ( ResolveTriggerVolume( volume ) is not { } tv || PositionOf( obj ) is not { } pos )
			return false;
		return tv.Contains( pos );
	}

	public bool VolumeTestObjects( HsName volume, HsObjectList objects )
	{
		if ( ResolveTriggerVolume( volume ) is not { } tv || objects is null || objects.Items.Count == 0 )
			return false;

		for ( var i = 0; i < objects.Items.Count; i++ )
		{
			if ( PositionOf( objects.Items[i] ) is { } pos && tv.Contains( pos ) )
				return true;
		}
		return false;
	}

	public HsObjectList Players()
	{
		if ( !_scene.IsValid() )
			return HsObjectList.Empty;

		List<HsObject> list = null;
		foreach ( var player in _scene.GetAllComponents<PlayerController>() )
		{
			if ( !player.IsValid() || !player.Active )
				continue;
			var hs = _playerObjects.GetValue( player, p => new HsObject( p.GameObject?.Name ?? "player" ) { Native = p } );
			list ??= new List<HsObject>();
			list.Add( hs );
		}
		return list is { Count: > 0 } ? new HsObjectList( list ) : HsObjectList.Empty;
	}

	ScenarioTriggerVolume ResolveTriggerVolume( HsName volume )
	{
		if ( volume is null || string.IsNullOrEmpty( volume.Name ) )
			return null;
		if ( volume.Native is ScenarioTriggerVolume cached )
			return cached;

		_triggerVolumes ??= ScenarioTriggerVolume.Read( _cache.Scenario )
			.Where( v => !string.IsNullOrEmpty( v.Name ) )
			.GroupBy( v => v.Name, StringComparer.OrdinalIgnoreCase )
			.ToDictionary( g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase );
		if ( _triggerVolumes.TryGetValue( volume.Name, out var found ) )
		{
			volume.Native = found;
			return found;
		}
		return null;
	}

	ScenarioCutsceneFlag ResolveCutsceneFlag( HsName flag )
	{
		if ( flag is null || string.IsNullOrEmpty( flag.Name ) )
			return null;
		if ( flag.Native is ScenarioCutsceneFlag cached )
			return cached;

		_cutsceneFlags ??= ScenarioCutsceneFlag.Read( _cache.Scenario )
			.Where( f => !string.IsNullOrEmpty( f.Name ) )
			.GroupBy( f => f.Name, StringComparer.OrdinalIgnoreCase )
			.ToDictionary( g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase );
		if ( _cutsceneFlags.TryGetValue( flag.Name, out var found ) )
		{
			flag.Native = found;
			return found;
		}
		return null;
	}

	static System.Numerics.Vector3? PositionOf( HsObject obj )
	{
		if ( obj is null || obj == HsObject.None )
			return null;
		if ( obj.Native is ScriptObject placed && placed.Object.IsValid() )
			return ToHalo( placed.Object.WorldPosition );
		if ( obj.Native is PlayerController player && player.IsValid() )
			return ToHalo( player.WorldPosition );
		if ( obj.Native is GameObject go && go.IsValid() )
			return ToHalo( go.WorldPosition );
		return null;
	}

	static System.Numerics.Vector3 ToHalo( Vector3 position ) =>
		new System.Numerics.Vector3( position.x, position.y, position.z ) / Halo3Mount.WorldScale;

	public HsObject Unit( HsObject obj ) => obj ?? HsObject.None;

	public HsObject ListGet( HsObjectList list, int index ) => list is not null && index >= 0 && index < list.Items.Count ? list.Items[index] : HsObject.None;

	public int ListCount( HsObjectList list ) => list?.Items.Count ?? 0;

	public void VehicleAutoTurret( HsObject vehicle, HsName volume, float value1, float value2, float value3 )
	{
	}

	public void AddRecyclingVolume( HsName volume, int maxCount, int seconds )
	{
	}
}
