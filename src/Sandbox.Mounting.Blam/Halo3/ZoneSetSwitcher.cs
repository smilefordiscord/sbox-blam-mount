using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Shows only the active zone set's structure BSPs on multi-BSP Halo 3 campaign maps, switching seamlessly as the camera crosses zone-set switch trigger volumes (scnr +0x270 / +0x258) or moves between BSP cluster bounds.
// Renderers (AggregateRenderer and ModelRenderer) under bsp_<index>-tagged roots are toggled while collision (ModelCollider) stays active for every BSP.
// No-op on single-BSP multiplayer maps or when fewer than two BSPs are enabled in the scene.
sealed class ZoneSetSwitcher : IDisposable
{
	public const string BspTagPrefix = "bsp_";
	public static string BspTag( int index ) => $"{BspTagPrefix}{index}";

	const double RefreshSeconds = 1.0;

	readonly bool _active;
	readonly int _bspCount;
	readonly ClusterAtmospherics _atmospherics;
	readonly ZoneSetSwitchEvaluator _evaluator;
	readonly Dictionary<int, List<Renderer>> _renderers = new();
	readonly HashSet<Renderer> _hidden = new();
	readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

	double _nextRefresh;
	uint _shownMask;

	public int ActiveZoneSetIndex => _evaluator?.ActiveZoneSetIndex ?? -1;
	public uint ActiveBspMask => _shownMask;

	public ZoneSetSwitcher( CacheFile cache, ClusterAtmospherics atmospherics )
	{
		_atmospherics = atmospherics;
		if ( cache is null || cache.Scenario is null )
			return;

		var scenarioBsps = new ScenarioStructureBsps( cache );
		_bspCount = scenarioBsps.Bsps.Count;
		if ( _bspCount < 2 || scenarioBsps.ZoneSets.Count < 2 )
			return;

		var volumes = ScenarioTriggerVolume.Read( cache.Scenario );
		var switches = ZoneSetSwitchVolume.Read( cache.Scenario, volumes );
		_evaluator = new ZoneSetSwitchEvaluator( scenarioBsps.ZoneSets, switches, ContainingBspsMask );
		_active = true;
	}

	public void Update( Scene scene, Vector3 eye )
	{
		if ( !_active || scene is null || !scene.IsValid() )
			return;

		var now = _clock.Elapsed.TotalSeconds;
		if ( now >= _nextRefresh )
		{
			_nextRefresh = now + RefreshSeconds;
			Refresh( scene );
		}

		uint availableMask = 0;
		foreach ( var (bsp, list) in _renderers )
		{
			if ( bsp >= 0 && bsp < 32 && list.Any( r => r.IsValid() && r.GameObject.Active ) )
				availableMask |= 1u << bsp;
		}

		// Fewer than two active BSPs: leave everything visible (single-BSP map or externally managed BSPs).
		if ( availableMask == 0 || (availableMask & (availableMask - 1)) == 0 )
		{
			ApplyMask( 0 );
			return;
		}

		var halo = new System.Numerics.Vector3( eye.x, eye.y, eye.z ) / Halo3Mount.WorldScale;
		var mask = _evaluator.Evaluate( halo, availableMask );
		ApplyMask( mask );
	}

	public void Dispose()
	{
		ApplyMask( 0, force: true );
		_renderers.Clear();
		_evaluator?.Reset();
	}

	uint ContainingBspsMask( System.Numerics.Vector3 halo )
	{
		if ( _atmospherics is null )
			return 0;

		uint mask = 0;
		var clusters = _atmospherics.Clusters;
		for ( var i = 0; i < clusters.Count; i++ )
		{
			var c = clusters[i];
			if ( c.Bsp >= 0 && c.Bsp < 32 && c.Contains( halo ) )
				mask |= 1u << c.Bsp;
		}
		return mask;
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

		ApplyMask( _shownMask, force: true );
	}

	void ApplyMask( uint mask, bool force = false )
	{
		if ( mask == _shownMask && !force )
			return;
		_shownMask = mask;

		if ( mask == 0 )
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
		foreach ( var (bsp, renderers) in _renderers )
		{
			if ( ZoneSetSwitchEvaluator.IsBspShown( mask, bsp ) )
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
}
