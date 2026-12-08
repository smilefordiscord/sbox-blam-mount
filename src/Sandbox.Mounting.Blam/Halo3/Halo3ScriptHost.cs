using Blam.Halo3;
using Blam.Halo3.Tags;
using Blam.HaloScript;

namespace Sandbox.Mounting.Blam.Halo3;

// The built-ins a Halo 3 level's translated HaloScript calls, on the scene the map was built into: scenery animations, object function variables, hiding and scale act on the placed objects, the rest do nothing (logged once).
// Everything a script can read back (animation time left, function ramps) is counted in script ticks from the animation's tag, never from the renderer or the wall clock, so a fast-forward to any tick gives what playing every tick would have.
// Objects the scripts animate are skinned from the start (ScenarioObjectsBuilder), and their effect sites (LevelEffects, tagged with their model node and scaling function) follow their nodes and go on and off with the functions the script sets (Present, every frame).
sealed class Halo3ScriptHost : IHaloScriptHost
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

	// A placed object the scripts name, with its effect sites.
	sealed class ScriptObject
	{
		public string Name;
		public GameObject Object;
		public SkinnedModelRenderer Renderer;
		public GameObject Effects;
		public ObjectFunctionSet Functions;
		public Playing Playing;
		public readonly Dictionary<string, (float From, float To, float Start, float Length)> Variables = new( StringComparer.OrdinalIgnoreCase );
		public readonly List<(GameObject Go, int Node, Transform Offset)> Followers = new();
		public readonly List<(GameObject Site, string Function)> Gated = new();
		public bool Bound;
		public bool Hidden;
	}

	readonly CacheFile _cache;
	readonly Scene _scene;
	readonly Dictionary<string, HsObject> _objects = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<(string Kind, string Name), HsName> _names = new();
	readonly List<ScriptObject> _placed = new();
	readonly Dictionary<(string Graph, string Animation), int> _frames = new();
	readonly HashSet<string> _logged = new();
	Dictionary<string, TagEntry> _placements;
	int _tick;
	long _tickStamp;

	public Halo3ScriptHost( CacheFile cache, Scene scene )
	{
		_cache = cache;
		_scene = scene;
	}

	float Seconds => _tick * TickSeconds;

	void LogOnce( string key, string message )
	{
		if ( _logged.Add( key ) )
			Halo3Mount.Current?.Logger.Info( $"{_cache.Name}: {message}" );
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
			.GroupBy( p => p.Name, StringComparer.OrdinalIgnoreCase ).ToDictionary( g => g.Key, g => g.First().Object, StringComparer.OrdinalIgnoreCase );
		return new ScriptObject
		{
			Name = name,
			Object = found,
			Renderer = found.GetComponent<SkinnedModelRenderer>(),
			Effects = effects,
			Functions = new ObjectFunctionSet( _placements.GetValueOrDefault( name ) ),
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
			var on = !obj.Hidden && obj.Functions.Value( function, v => VariableValue( obj, v ) ) > 0;
			if ( site.Enabled != on )
				site.Enabled = on;
		}
	}

	// The renderer shows the animation at the script's time; it doesn't advance it itself.
	void ShowAnimation( ScriptObject obj, float fraction )
	{
		if ( obj.Playing is not { } playing || obj.Renderer is not { } renderer || !renderer.IsValid() || renderer.Model is not { } model )
			return;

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
		foreach ( var obj in _placed )
		{
			if ( obj.Playing is not { } playing )
				continue;
			playing.Progress += playing.Speed;
			playing.Progress = playing.Loop ? playing.Progress % playing.Frames : MathF.Min( playing.Progress, playing.Frames );
		}
	}

	public void ThreadWoken( string thread )
	{
	}

	public void ThreadFailed( string thread, Exception e ) => Halo3Mount.Current?.Logger.Warning( e, $"{_cache.Name}: script {thread} stopped: {e.Message}" );

	public void Call( string function, params object[] args ) => LogOnce( function, $"script function {function} does nothing here" );

	public T Call<T>( string function, params object[] args )
	{
		Call( function, args );
		return typeof( T ) == typeof( HsObject ) ? (T)(object)HsObject.None : typeof( T ) == typeof( HsObjectList ) ? (T)(object)HsObjectList.Empty : default;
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

	// Nothing to show for these here.
	public void ObjectCinematicVisibility( HsObject obj, bool visible )
	{
	}

	public void EffectNew( string effect, HsName flag )
	{
	}

	public void SoundImpulseStart( string sound, HsObject source, float scale )
	{
	}

	// No trigger volumes or players in a mounted scene.
	public bool VolumeTestPlayers( HsName volume ) => false;

	public bool VolumeTestObject( HsName volume, HsObject obj ) => false;

	public bool VolumeTestObjects( HsName volume, HsObjectList objects ) => false;

	public HsObjectList Players() => HsObjectList.Empty;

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
