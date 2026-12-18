using System.Runtime.CompilerServices;
using Sandbox.Internal;

namespace Sandbox.Mounting.Blam;

// What a scene feature adds to every live scene that wants it: a hidden object with this name, holding the feature's components (Populate adds them, see SceneWatcher.AddHidden).
// Owner is the mount type whose shutdown ends the feature, or null for one the mounts share, which ends with the last mount.
sealed record SceneFeature( string ObjectName, Type Owner, Func<Scene, bool> Wants, Action<GameObject> Populate, string Failure, bool EditorScenes = true, bool PrefabScenes = true )
{
	// A feature holding one component of type T.
	public static SceneFeature Of<T>( string objectName, Type owner, Func<Scene, bool> wants, string failure, bool editorScenes = true, bool prefabScenes = true ) where T : Component, new() =>
		new( objectName, owner, wants, go => SceneWatcher.AddHidden<T>( go ), failure, editorScenes, prefabScenes );
}

// The one watcher behind every scene feature of every mount: twice a second it looks through every live scene (editor scenes too, see EngineInternals.LiveScenes) on the main thread and adds each watched feature's object to the scenes that want it and don't have it yet.
// The timer starts with the first watched feature and stops once no mount needs any.
static class SceneWatcher
{
	static readonly object Lock = new();
	static readonly List<SceneFeature> Features = new();
	static readonly Dictionary<Type, Sandbox.Diagnostics.Logger> Mounted = new();
	static readonly ConditionalWeakTable<Scene, Dictionary<SceneFeature, GameObject>> Attached = new();
	static System.Threading.Timer _timer;
	static int _scanQueued;

	// A mount has started mounting: shared features stay watched until every such mount has shut down.
	public static void Hold( MccMount mount )
	{
		lock ( Lock )
			Mounted[mount.GetType()] = mount.Logger;
	}

	// A mount has shut down: its features stop, and with the last mount the shared ones and the timer too.
	public static void Release( MccMount mount )
	{
		lock ( Lock )
		{
			Mounted.Remove( mount.GetType() );
			Features.RemoveAll( f => f.Owner == mount.GetType() || (f.Owner is null && Mounted.Count == 0) );
			if ( Features.Count > 0 )
				return;

			_timer?.Dispose();
			_timer = null;
		}
	}

	// Starts adding a feature to the scenes that want it, looking at once; safe to call more than once.
	public static void Watch( SceneFeature feature )
	{
		lock ( Lock )
		{
			if ( Features.Contains( feature ) )
				return;

			Features.Add( feature );
			if ( _timer is null )
			{
				_timer = new System.Threading.Timer( _ => QueueScan(), null, 0, 500 );
				return;
			}
		}

		QueueScan();
	}

	static void QueueScan()
	{
		if ( System.Threading.Interlocked.Exchange( ref _scanQueued, 1 ) == 1 )
			return;

		MainThread.Queue( Scan );
	}

	static void Scan()
	{
		_scanQueued = 0;
		SceneFeature[] features;
		lock ( Lock )
			features = Features.ToArray();
		if ( features.Length == 0 )
			return;

		var scenes = EngineInternals.LiveScenes();
		foreach ( var scene in scenes )
		{
			if ( !scene.IsValid() )
				continue;

			var attached = Attached.GetOrCreateValue( scene );
			foreach ( var feature in features )
			{
				if ( (!feature.EditorScenes && scene.IsEditor) || (!feature.PrefabScenes && scene is PrefabScene) )
					continue;
				if ( attached.TryGetValue( feature, out var existing ) && existing.IsValid() && existing.Scene == scene )
					continue;

				try
				{
					if ( !feature.Wants( scene ) )
						continue;

					if ( FindChild( scene, feature.ObjectName ) is { } found )
					{
						attached[feature] = found;
						continue;
					}

					using ( scene.Push() )
					{
						var go = new GameObject( true, feature.ObjectName );
						go.Flags |= GameObjectFlags.Hidden | GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
						attached[feature] = go;
						feature.Populate( go );
					}
				}
				catch ( Exception e )
				{
					LoggerFor( feature ).Warning( e, $"{feature.Failure}: {e.Message}" );
				}
			}
		}
	}

	static GameObject FindChild( Scene scene, string name )
	{
		foreach ( var child in scene.Children )
		{
			if ( child.Name == name )
				return child;
		}
		return null;
	}

	static Sandbox.Diagnostics.Logger LoggerFor( SceneFeature feature )
	{
		lock ( Lock )
		{
			if ( feature.Owner is not null && Mounted.TryGetValue( feature.Owner, out var owner ) )
				return owner;

			return Mounted.Values.FirstOrDefault() ?? GlobalGameNamespace.Log;
		}
	}

	// Adds a hidden, unsaved, unnetworked component to an object: the type library is the game's, which doesn't know mount types, so a new component looks its type up there for required components and warns, unless its object is being deserialized.
	public static T AddHidden<T>( GameObject go ) where T : Component, new()
	{
		var deserializing = (go.Flags & GameObjectFlags.Deserializing) != 0;
		go.Flags |= GameObjectFlags.Deserializing;
		T component;
		try
		{
			component = go.Components.Create<T>( false );
		}
		finally
		{
			if ( !deserializing )
				go.Flags &= ~GameObjectFlags.Deserializing;
		}

		component.Flags |= ComponentFlags.Hidden | ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
		component.Enabled = true;
		return component;
	}
}
