using Blam.Gen3;
using Blam.Gen3.Tags;
using HaloShared;
using HaloWeapons;

namespace Sandbox.Mounting.Blam.Gen3;

// Per-scene runtime driver for Gen3 cylinder/pill/cone sound scenery and placed-object attached looping sounds, using LoopingSoundPlayer with no static listener state.
sealed class Gen3LevelAudio : IDisposable
{
	// Hysteresis margin in Halo world units so emitters do not toggle rapidly right on their max-distance boundary.
	const float RangeHysteresisWu = 2f;

	sealed class VolumeEmitter
	{
		public SoundVolumeShape Volume;
		public SoundDistances OverrideDistances;
		public string LoopingSoundPath;
		public float MaxDistance;
		public SoundCone[] TrackCones;
		public bool HasDistinctTrackCones;
		public GameObject Marker;
		public LoopingSoundPlayer Player;
		public float[] TrackGains;
	}

	sealed class ObjectEmitter
	{
		public GameObject Target;
		public SkinnedModelRenderer Skinned;
		public ModelPhysics Physics;
		public string LoopingSoundPath;
		public string AttachmentName;
		public Vector3 LocalOffset;
		public float Scale;
		public float MaxDistance;
		public LoopingSoundPlayer Player;
		public bool Stopped;
	}

	readonly CacheFile _cache;
	readonly Scene _scene;
	readonly ZoneSetScene _zoneSet;
	readonly List<VolumeEmitter> _volumes = [];
	readonly List<ObjectEmitter> _objects = [];
	bool _initialized;
	bool _disposed;

	public Gen3LevelAudio( CacheFile cache, Scene scene, ZoneSetScene zoneSet )
	{
		_cache = cache;
		_scene = scene;
		_zoneSet = zoneSet;
	}

	public void Update( Scene scene )
	{
		if ( _disposed || Application.IsHeadless || scene is null || !scene.IsValid() || _cache is null || _cache.File.IsDisposed )
			return;

		if ( scene != Game.ActiveScene )
		{
			SilenceAll();
			return;
		}

		if ( !_initialized )
			Initialize();

		if ( _volumes.Count == 0 && _objects.Count == 0 )
			return;

		var listenerInches = Sound.Listener.Position;
		var listenerWu = new System.Numerics.Vector3( listenerInches.x, listenerInches.y, listenerInches.z ) / Halo3Mount.WorldScale;
		var ident = _cache.Game.Ident;

		UpdateVolumes( scene, ident, listenerWu );
		UpdateObjects( scene, ident, listenerInches );
	}

	void Initialize()
	{
		_initialized = true;
		var mount = Gen3Mount.Of( _cache );
		if ( mount?.Sounds.Banks is null || _cache.Scenario is not { Address: not 0 } scenarioTag )
			return;

		var scenarioBsps = new ScenarioStructureBsps( _cache );
		var bspMask = scenarioBsps.BspMaskFor( _zoneSet );
		var bspIndices = BspIndicesOf( bspMask );

		BuildVolumeEmitters( mount, scenarioTag, bspIndices );
		BuildObjectEmitters( mount, bspMask );
	}

	void BuildVolumeEmitters( Gen3Mount mount, TagEntry scenarioTag, HashSet<int> bspIndices )
	{
		try
		{
			var placements = SoundPlacements.ReadSoundScenery( scenarioTag )
				.Where( p => p.IsPlaced && p.InAnyBsp( bspIndices ) && p.Volume().HasVolumeOrCone )
				.ToList();
			if ( placements.Count == 0 )
				return;

			var markersByTag = new Dictionary<string, List<GameObject>>( StringComparer.OrdinalIgnoreCase );
			foreach ( var go in _scene.FindAllWithTag( "sound_scenery" ) )
			{
				if ( !go.IsValid() )
					continue;
				foreach ( var tag in go.Tags )
				{
					if ( !tag.StartsWith( LevelSounds.SoundSceneryTagPrefix, StringComparison.OrdinalIgnoreCase ) )
						continue;
					if ( !markersByTag.TryGetValue( tag, out var list ) )
						markersByTag[tag] = list = [];
					list.Add( go );
				}
			}

			foreach ( var placement in placements )
			{
				var markerList = markersByTag.GetValueOrDefault( LevelSounds.SoundSceneryTag( placement.Index ) );
				var markerIndex = 0;
				foreach ( var attachment in placement.Sounds )
				{
					var asset = mount.Sounds.GetPlayable( attachment.LoopingSound.Path );
					if ( asset is null )
						continue;

					LoopingSoundPlayer.Preload( Gen3SoundPlayer.Events, asset );
					var trackCones = new SoundCone[asset.LoopTags.Length];
					var distinct = false;
					for ( var t = 0; t < asset.LoopTags.Length; t++ )
					{
						var cone = mount.Sounds.GetMeta( asset.LoopTags[t] )?.Playback.Cone() ?? SoundCone.None;
						trackCones[t] = cone == default ? SoundCone.None : cone;
						if ( t > 0 && trackCones[t] != trackCones[0] )
							distinct = true;
					}

					var marker = markerList is not null && markerIndex < markerList.Count ? markerList[markerIndex++] : null;
					_volumes.Add( new VolumeEmitter
					{
						Volume = placement.Volume(),
						OverrideDistances = placement.OverrideDistances,
						LoopingSoundPath = attachment.LoopingSound.Path,
						MaxDistance = asset.MaxDistance( placement.OverrideDistances ),
						TrackCones = trackCones,
						HasDistinctTrackCones = distinct,
						Marker = marker,
						TrackGains = distinct ? new float[trackCones.Length] : null,
					} );
				}
			}
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{_cache.Name}: couldn't initialize sound scenery volumes: {e.Message}" );
		}
	}

	void BuildObjectEmitters( Gen3Mount mount, uint bspMask )
	{
		try
		{
			var plan = ScenarioObjectsBuilder.Plan( _cache, (ushort)bspMask, _zoneSet );
			var objectsByTag = new Dictionary<string, GameObject>( StringComparer.OrdinalIgnoreCase );
			foreach ( var root in _scene.Children.Where( c => c.IsValid() && c.Name is "objects" or "multiplayer" ) )
			{
				foreach ( var go in root.Children )
				{
					if ( !go.IsValid() )
						continue;
					foreach ( var tag in go.Tags )
					{
						if ( tag.StartsWith( LevelSounds.ObjectSoundTagPrefix, StringComparison.OrdinalIgnoreCase ) )
							objectsByTag.TryAdd( tag, go );
					}
				}
			}

			var modelCache = new Dictionary<TagEntry, RenderModelTag>();
			var attachmentCache = new Dictionary<TagEntry, IReadOnlyList<(ObjectSoundAttachment Attachment, float Scale)>>();

			foreach ( var planned in plan.Objects )
			{
				var placement = planned.Placement;
				if ( planned.Marker || placement.Sky >= 0 || !LevelSounds.ObjectSoundKinds.Contains( placement.Kind ) )
					continue;

				if ( !attachmentCache.TryGetValue( placement.Object, out var activeSounds ) )
					attachmentCache[placement.Object] = activeSounds = SoundPlacements.GetActiveObjectLoopingSounds( placement.Object );
				if ( activeSounds.Count == 0 )
					continue;

				var target = objectsByTag.GetValueOrDefault( LevelSounds.ObjectSoundTag( placement.Kind, placement.Index ) )
					?? FindPlacedObjectFallback( placement );
				if ( !target.IsValid() )
					continue;

				if ( !modelCache.TryGetValue( placement.Object, out var renderModel ) )
					modelCache[placement.Object] = renderModel = AttachedObjects.RenderModelOf( placement.Object );

				var skinned = target.Components.Get<SkinnedModelRenderer>();
				var physics = target.Components.Get<ModelPhysics>();
				foreach ( var (attachment, scale) in activeSounds )
				{
					var asset = mount.Sounds.GetPlayable( attachment.LoopingSound.Path );
					if ( asset is null )
						continue;

					LoopingSoundPlayer.Preload( Gen3SoundPlayer.Events, asset );
					var maxDistance = asset.MaxDistance();
					foreach ( var (attachmentName, localOffset) in ResolveMarkers( renderModel, attachment.Marker ) )
					{
						_objects.Add( new ObjectEmitter
						{
							Target = target,
							Skinned = skinned,
							Physics = physics,
							LoopingSoundPath = attachment.LoopingSound.Path,
							AttachmentName = attachmentName,
							LocalOffset = localOffset,
							Scale = scale,
							MaxDistance = maxDistance,
						} );
					}
				}
			}
		}
		catch ( Exception e )
		{
			mount.Logger.Warning( e, $"{_cache.Name}: couldn't initialize placed-object looping sounds: {e.Message}" );
		}
	}

	GameObject FindPlacedObjectFallback( ScenarioPlacement placement )
	{
		var expectedName = ScenarioObjectsBuilder.Name( placement );
		var expectedPos = (Vector3)placement.Position * Halo3Mount.WorldScale;
		GameObject best = null;
		var bestDistSq = 16f * 16f;
		foreach ( var root in _scene.Children.Where( c => c.IsValid() && c.Name is "objects" or "multiplayer" ) )
		{
			foreach ( var go in root.Children )
			{
				if ( !go.IsValid() || !string.Equals( go.Name, expectedName, StringComparison.OrdinalIgnoreCase ) )
					continue;
				var distSq = go.WorldPosition.DistanceSquared( expectedPos );
				if ( distSq < bestDistSq )
				{
					bestDistSq = distSq;
					best = go;
				}
			}
		}
		return best;
	}

	// Returns every attachment name and default-pose local offset (inches) for a marker on the render model, or the object origin when unnamed or absent.
	static List<(string AttachmentName, Vector3 LocalOffset)> ResolveMarkers( RenderModelTag model, string markerName )
	{
		var result = new List<(string, Vector3)>();
		if ( model is not null && !string.IsNullOrEmpty( markerName ) )
		{
			var pose = model.DefaultPose();
			var count = 0;
			var seen = new HashSet<(int, System.Numerics.Vector3)>();
			foreach ( var marker in model.Markers )
			{
				if ( !string.Equals( marker.Name, markerName, StringComparison.OrdinalIgnoreCase ) )
					continue;
				var index = count++;
				if ( !seen.Add( (marker.Node, marker.Translation) ) )
					continue;

				var position = marker.Translation;
				if ( marker.Node >= 0 && marker.Node < pose.Length )
				{
					var (nodePos, nodeRot) = pose[marker.Node];
					position = nodePos + System.Numerics.Vector3.Transform( marker.Translation, nodeRot );
				}
				var name = index == 0 ? marker.Name : $"{marker.Name}_{index}";
				result.Add( (name, (Vector3)position * Halo3Mount.WorldScale) );
			}
		}

		if ( result.Count == 0 )
			result.Add( (null, Vector3.Zero) );
		return result;
	}

	void UpdateVolumes( Scene scene, string ident, System.Numerics.Vector3 listenerWu )
	{
		for ( var i = 0; i < _volumes.Count; i++ )
		{
			var emitter = _volumes[i];
			var (closest, distance, audible) = emitter.Volume.ClosestPointTo( listenerWu );
			var inRange = audible && (emitter.MaxDistance <= 0f || distance <= emitter.MaxDistance + RangeHysteresisWu);
			if ( !inRange )
			{
				if ( emitter.Player is not null )
				{
					emitter.Player.Release( fade: true, playEnd: false );
					emitter.Player = null;
				}
				continue;
			}

			var worldPos = (Vector3)closest * Halo3Mount.WorldScale;
			if ( emitter.Marker.IsValid() )
				emitter.Marker.WorldPosition = worldPos;

			if ( emitter.Player is null )
			{
				emitter.Player = Gen3SoundPlayer.CreateLoop( ident, emitter.LoopingSoundPath, emitter,
					applyMakeup: false, overrideDistances: emitter.OverrideDistances, scene: scene );
				if ( emitter.Player is null )
					continue;
			}

			var defaultCone = emitter.TrackCones.Length > 0 ? emitter.TrackCones[0] : SoundCone.None;
			var coneGain = emitter.Volume.ConeGainAt( closest, listenerWu, defaultCone );
			emitter.Player.Position = worldPos;
			emitter.Player.Scale = 1f;
			emitter.Player.GainScale = coneGain;
			if ( emitter.HasDistinctTrackCones && emitter.TrackGains is not null )
			{
				for ( var t = 0; t < emitter.TrackCones.Length; t++ )
					emitter.TrackGains[t] = emitter.Volume.ConeGainAt( closest, listenerWu, emitter.TrackCones[t] );
				emitter.Player.TrackGainScales = emitter.TrackGains;
			}
			emitter.Player.Active = true;
		}
	}

	void UpdateObjects( Scene scene, string ident, Vector3 listenerInches )
	{
		for ( var i = _objects.Count - 1; i >= 0; i-- )
		{
			var emitter = _objects[i];
			if ( emitter.Stopped )
			{
				_objects.RemoveAt( i );
				continue;
			}

			if ( !emitter.Target.IsValid() )
			{
				emitter.Player?.Release( fade: false, playEnd: false );
				emitter.Player = null;
				emitter.Stopped = true;
				_objects.RemoveAt( i );
				continue;
			}

			if ( IsObjectDestroyed( emitter.Target ) )
			{
				emitter.Player?.Release( fade: true, playEnd: true );
				emitter.Player = null;
				emitter.Stopped = true;
				_objects.RemoveAt( i );
				continue;
			}

			if ( !emitter.Target.Active )
			{
				if ( emitter.Player is not null )
				{
					emitter.Player.Release( fade: true, playEnd: false );
					emitter.Player = null;
				}
				continue;
			}

			var worldPos = ResolveWorldPosition( emitter );
			var distWu = listenerInches.Distance( worldPos ) / Halo3Mount.WorldScale;
			var inRange = emitter.MaxDistance <= 0f || distWu <= emitter.MaxDistance + RangeHysteresisWu;
			if ( !inRange )
			{
				if ( emitter.Player is not null )
				{
					emitter.Player.Release( fade: true, playEnd: false );
					emitter.Player = null;
				}
				continue;
			}

			if ( emitter.Player is null )
			{
				emitter.Player = Gen3SoundPlayer.CreateLoop( ident, emitter.LoopingSoundPath, emitter, applyMakeup: false, scene: scene );
				if ( emitter.Player is null )
					continue;
			}

			emitter.Player.Position = worldPos;
			emitter.Player.Scale = emitter.Scale;
			emitter.Player.Active = true;
		}
	}

	static bool IsObjectDestroyed( GameObject go ) =>
		go.Components.Get<HaloDestructibleProp>() is { IsDestroyed: true }
		|| go.Components.Get<HaloExplosiveBarrel>() is { IsDestroyed: true };

	static Vector3 ResolveWorldPosition( ObjectEmitter emitter )
	{
		if ( emitter.AttachmentName is not null && emitter.Skinned.IsValid()
			&& (emitter.Skinned.GetAttachment( emitter.AttachmentName ) ?? emitter.Skinned.GetAttachment( emitter.AttachmentName + "_marker" )) is { } attached )
			return attached.Position;

		if ( emitter.Physics.IsValid() )
		{
			foreach ( var body in emitter.Physics.Bodies )
			{
				if ( body.Component.IsValid() )
					return body.Component.WorldTransform.PointToWorld( emitter.LocalOffset );
			}
		}

		return emitter.Target.WorldTransform.PointToWorld( emitter.LocalOffset );
	}

	void SilenceAll()
	{
		for ( var i = 0; i < _volumes.Count; i++ )
		{
			if ( _volumes[i].Player is { } player )
			{
				player.Release( fade: false, playEnd: false );
				_volumes[i].Player = null;
			}
		}
		for ( var i = 0; i < _objects.Count; i++ )
		{
			if ( _objects[i].Player is { } player )
			{
				player.Release( fade: false, playEnd: false );
				_objects[i].Player = null;
			}
		}
	}

	static HashSet<int> BspIndicesOf( uint bspMask )
	{
		if ( bspMask == 0 )
			return null;
		var indices = new HashSet<int>();
		for ( var b = 0; b < 32; b++ )
		{
			if ( (bspMask & 1u << b) != 0 )
				indices.Add( b );
		}
		return indices;
	}

	public void Dispose()
	{
		if ( _disposed )
			return;
		_disposed = true;
		SilenceAll();
		_volumes.Clear();
		_objects.Clear();
	}
}
