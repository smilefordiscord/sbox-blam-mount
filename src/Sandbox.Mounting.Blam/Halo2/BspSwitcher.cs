using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

// Shows one structure BSP at a time on multi-BSP Halo 2 campaign maps (mirroring Halo1/OneBspShown): campaign maps duplicate transition rooms in adjacent BSPs, so drawing both causes z-fighting.
// Switches renderers (AggregateRenderer and ModelRenderer) based on BSP switch trigger volumes (scnr +0x130 / +0x108) and cluster bounding boxes while leaving collision (ModelCollider) intact for every BSP.
// Skips cleanly on single-BSP multiplayer maps or when fewer than two BSPs are enabled in the scene.
sealed class BspSwitcher
{
	public const string BspTagPrefix = "bsp_";
	public static string BspTag( int index ) => $"{BspTagPrefix}{index}";

	const double RefreshSeconds = 1.0;

	readonly record struct TriggerBox( System.Numerics.Vector3 Forward, System.Numerics.Vector3 Up, System.Numerics.Vector3 Position, System.Numerics.Vector3 Extents )
	{
		public bool Contains( System.Numerics.Vector3 point )
		{
			var forward = Forward.LengthSquared() > 1e-6f ? System.Numerics.Vector3.Normalize( Forward ) : System.Numerics.Vector3.UnitX;
			var up = Up.LengthSquared() > 1e-6f ? System.Numerics.Vector3.Normalize( Up ) : System.Numerics.Vector3.UnitZ;
			var left = System.Numerics.Vector3.Cross( up, forward );
			left = left.LengthSquared() > 1e-6f ? System.Numerics.Vector3.Normalize( left ) : System.Numerics.Vector3.UnitY;

			var offset = point - Position;
			var f = System.Numerics.Vector3.Dot( offset, forward );
			var l = System.Numerics.Vector3.Dot( offset, left );
			var u = System.Numerics.Vector3.Dot( offset, up );
			return f >= 0 && f <= Extents.X && l >= 0 && l <= Extents.Y && u >= 0 && u <= Extents.Z;
		}
	}

	readonly record struct BspSwitchEntry( int VolumeIndex, TriggerBox Volume, int Source, int Destination );

	string _map;
	bool _loaded;
	bool _singleBsp;
	int _bspCount;

	readonly Dictionary<int, List<(System.Numerics.Vector3 Min, System.Numerics.Vector3 Max, float Volume)>> _clusterBoxes = new();
	readonly List<BspSwitchEntry> _switches = new();
	readonly Dictionary<int, List<Renderer>> _renderers = new();
	readonly HashSet<Renderer> _hidden = new();

	SceneCustomObject _probe;
	Vector3? _view;
	int _shown = -1;
	int _switchedBy = -1;
	readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
	double _nextRefresh;

	public void Update( Scene scene, string map, CameraComponent camera )
	{
		if ( scene is null || !scene.IsValid() || string.IsNullOrEmpty( map ) )
			return;

		if ( !string.Equals( map, _map, StringComparison.OrdinalIgnoreCase ) )
			Load( map );

		if ( _singleBsp || !_loaded )
			return;

		EnsureProbe( scene );

		var now = _clock.Elapsed.TotalSeconds;
		if ( now >= _nextRefresh )
		{
			_nextRefresh = now + RefreshSeconds;
			Refresh( scene );
		}

		// Only active while at least two BSPs have active renderers in the scene.
		var enabled = new List<int>();
		foreach ( var (bsp, list) in _renderers )
		{
			if ( list.Any( r => r.IsValid() && r.GameObject.Active ) )
				enabled.Add( bsp );
		}
		if ( enabled.Count < 2 )
		{
			Show( -1 );
			return;
		}

		var cameraPos = Game.IsPlaying && camera is not null && camera.IsValid() && camera.Enabled ? camera.WorldPosition : _view;
		if ( cameraPos is not { } eye )
			return;

		var halo = new System.Numerics.Vector3( eye.x, eye.y, eye.z ) / Halo2Mount.WorldScale;

		// Keep the currently shown BSP while the camera stays inside one of its clusters; otherwise pick the tightest containing BSP.
		var shown = _shown >= 0 && enabled.Contains( _shown ) && Inside( _shown, halo ) ? _shown : FindBestBsp( enabled, halo );

		// Debounce: once a switch volume triggers, don't trigger again until the camera leaves it (opposite-way volumes can overlap).
		if ( _switchedBy >= 0 && !InSwitchVolume( _switchedBy, halo ) )
			_switchedBy = -1;

		if ( _switchedBy < 0 )
		{
			for ( var i = 0; i < _switches.Count; i++ )
			{
				var sw = _switches[i];
				if ( sw.Source == shown && enabled.Contains( sw.Destination ) && sw.Volume.Contains( halo ) )
				{
					shown = sw.Destination;
					_switchedBy = sw.VolumeIndex;
					break;
				}
			}
		}

		Show( shown );
	}

	public void Reset()
	{
		Show( -1, force: true );
		_probe?.Delete();
		_probe = null;
		_view = null;
		_map = null;
		_loaded = false;
		_singleBsp = false;
		_bspCount = 0;
		_switchedBy = -1;
		_clusterBoxes.Clear();
		_switches.Clear();
		_renderers.Clear();
		_nextRefresh = 0;
	}

	void Load( string map )
	{
		Reset();
		_map = map;

		try
		{
			if ( MccMount.Find<Halo2Mount>( "halo2" )?.GetMap( map ) is not { } cache || cache.Scenario is null )
				return;

			var scenario = new ScenarioTag( cache.Scenario );
			_bspCount = scenario.StructureBsps.Count;
			if ( _bspCount < 2 )
			{
				_singleBsp = true;
				_loaded = true;
				return;
			}

			foreach ( var reference in scenario.StructureBsps )
			{
				if ( reference.Bsp is null )
					continue;
				var sbsp = new StructureBspTag( reference.Bsp );
				var boxes = new List<(System.Numerics.Vector3 Min, System.Numerics.Vector3 Max, float Volume)>();
				foreach ( var (min, max) in sbsp.ClusterBoxes )
				{
					if ( min.X > max.X || min.Y > max.Y || min.Z > max.Z )
						continue;
					var size = max - min;
					boxes.Add( (min, max, size.X * size.Y * size.Z) );
				}
				_clusterBoxes[reference.Index] = boxes;
			}

			// Halo 2 scnr: trigger volumes at +0x108 (0x44 each) and BSP switch trigger volumes at +0x130 (0xE each).
			var data = cache.TagData;
			var addr = cache.Scenario.Address;
			var volumes = new List<TriggerBox>();
			foreach ( var e in data.Elements( addr + 0x108, 0x44 ) )
				volumes.Add( new TriggerBox( data.Vec3( e + 0xC ), data.Vec3( e + 0x18 ), data.Vec3( e + 0x24 ), data.Vec3( e + 0x30 ) ) );

			foreach ( var e in data.Elements( addr + 0x130, 0xE ) )
			{
				var volumeIndex = data.I16( e );
				var source = data.I16( e + 2 );
				var destination = data.I16( e + 4 );
				if ( volumeIndex >= 0 && volumeIndex < volumes.Count && source >= 0 && destination >= 0 )
					_switches.Add( new BspSwitchEntry( volumeIndex, volumes[volumeIndex], source, destination ) );
			}

			_loaded = true;
		}
		catch ( Exception e )
		{
			MccMount.Find<Halo2Mount>( "halo2" )?.Logger.Warning( e, $"Halo 2 BSP switcher couldn't read {map}: {e.Message}" );
			_singleBsp = true;
			_loaded = true;
		}
	}

	void EnsureProbe( Scene scene )
	{
		if ( _probe is not null && _probe.IsValid() )
			return;
		_probe = new SceneCustomObject( scene.SceneWorld ) { RenderOverride = _ => _view = Graphics.CameraPosition };
		_probe.Flags.IsOpaque = false;
		_probe.Flags.IsTranslucent = true;
		_probe.Flags.CastShadows = false;
		_probe.Bounds = new BBox( new Vector3( -1e7f ), new Vector3( 1e7f ) );
	}

	void Refresh( Scene scene )
	{
		_renderers.Clear();
		const FindMode mode = FindMode.InSelf | FindMode.InDescendants | FindMode.Enabled | FindMode.Disabled;
		for ( var b = 0; b < _bspCount; b++ )
		{
			List<Renderer> list = null;
			foreach ( var go in scene.FindAllWithTag( BspTag( b ) ) )
			{
				if ( !go.IsValid() )
					continue;
				foreach ( var renderer in go.Components.GetAll<Renderer>( mode ) )
				{
					if ( !renderer.IsValid() )
						continue;
					list ??= _renderers[b] = new List<Renderer>();
					list.Add( renderer );
				}
			}
		}

		// Re-apply to hide any renderers newly discovered since the last refresh.
		Show( _shown, force: true );
	}

	void Show( int bsp, bool force = false )
	{
		if ( bsp == _shown && !force )
			return;
		_shown = bsp;

		// Restore every renderer we previously hid that belongs to the shown BSP (or all when bsp < 0).
		if ( bsp < 0 )
		{
			foreach ( var renderer in _hidden )
			{
				if ( renderer.IsValid() )
					renderer.Enabled = true;
			}
			_hidden.Clear();
			return;
		}

		var keepHidden = new HashSet<Renderer>();
		foreach ( var (index, renderers) in _renderers )
		{
			if ( index == bsp )
				continue;
			foreach ( var renderer in renderers )
			{
				if ( !renderer.IsValid() )
					continue;
				if ( renderer.Enabled || _hidden.Contains( renderer ) )
				{
					if ( renderer.Enabled )
						renderer.Enabled = false;
					keepHidden.Add( renderer );
				}
			}
		}

		foreach ( var renderer in _hidden )
		{
			if ( !keepHidden.Contains( renderer ) && renderer.IsValid() )
				renderer.Enabled = true;
		}

		_hidden.Clear();
		foreach ( var renderer in keepHidden )
			_hidden.Add( renderer );
	}

	bool Inside( int bsp, System.Numerics.Vector3 halo )
	{
		if ( !_clusterBoxes.TryGetValue( bsp, out var boxes ) )
			return false;
		for ( var i = 0; i < boxes.Count; i++ )
		{
			var (min, max, _) = boxes[i];
			if ( halo.X >= min.X && halo.X <= max.X && halo.Y >= min.Y && halo.Y <= max.Y && halo.Z >= min.Z && halo.Z <= max.Z )
				return true;
		}
		return false;
	}

	int FindBestBsp( List<int> enabled, System.Numerics.Vector3 halo )
	{
		var best = -1;
		var bestVolume = float.MaxValue;
		for ( var i = 0; i < enabled.Count; i++ )
		{
			var bsp = enabled[i];
			if ( !_clusterBoxes.TryGetValue( bsp, out var boxes ) )
				continue;
			for ( var c = 0; c < boxes.Count; c++ )
			{
				var (min, max, volume) = boxes[c];
				if ( halo.X >= min.X && halo.X <= max.X && halo.Y >= min.Y && halo.Y <= max.Y && halo.Z >= min.Z && halo.Z <= max.Z && volume < bestVolume )
				{
					bestVolume = volume;
					best = bsp;
				}
			}
		}
		return best;
	}

	bool InSwitchVolume( int volumeIndex, System.Numerics.Vector3 halo )
	{
		for ( var i = 0; i < _switches.Count; i++ )
		{
			if ( _switches[i].VolumeIndex == volumeIndex && _switches[i].Volume.Contains( halo ) )
				return true;
		}
		return false;
	}
}
