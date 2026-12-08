using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Drawing: particle systems and light volumes in batches, one per effect (with its particles' collision and death effects) joined by effects that lie together, each batch one transparent object that draws its systems far to near, one draw per run of a material; sprites are built on the CPU (the prt3's runtime sprite rectangle times the particle's size, stretched by its aspect ratio, turned by its rotation, on its billboard's axes) and drawn by halo3_particle.shader.
sealed partial class Halo3ParticleWorld
{
	// A sprite to draw, as of the last frame (view independent).
	struct DrawItem
	{
		// s&box units.
		public Vector3 Position;

		// Which way it's going (world space) and the location's frame, for the billboards that use them.
		public Vector3 Direction;
		public Rotation Frame;

		// Radians.
		public float Rotation;

		// The particle's size (s&box units) and its aspect ratio (width over height).
		public float Size;
		public float Aspect;

		// Linear HDR colour and alpha.
		public Vector4 Color;
		public float BlackPoint;
		public float PaletteRow;

		public Vector4 Sprite;
		public Vector4 Next;
		public float Blend;
		public byte Mirror;
	}

	const byte MirrorU = 0x1;
	const byte MirrorV = 0x2;

	// A particle system's or light volume's look, LOD and near fade, and the bounds it's sorted and culled by.
	sealed class RenderSystem
	{
		public Halo3ParticleDefinition Particle;
		public bool LightVolume;
		public float NearFadeRange;
		public float NearFadeCutoff;

		// Its system's LOD distances, applied per view when drawing; null for light volumes.
		public EffectParticleSystem System;

		// The effect group it's batched with.
		public object Group;

		// When it was made: systems at the same distance draw the older first, as s&box orders objects.
		public int Order;

		// Its sprites' bounds over this window and the last (s&box units): bounds following the live particles swapped places with Valhalla's waterfall sheet frame to frame, and keeping every place ever reached left a spread system never culled.
		public BBox? Window;
		public BBox? LastWindow;
		public float WindowStart;

		// How far its sprites last reached past their centres (s&box units), for culling before working them out; -1 until known.
		public float Reach = -1;
	}

	// Seconds of bounds one window gathers.
	const float BoundsWindow = 2;

	// One system's sprites in a frame: a run of the frame's items, and its bounds.
	struct SystemDraw
	{
		public RenderSystem Render;
		public int Start;
		public int Count;
		public BBox Bounds;
	}

	// A batch: a run of the frame's members (indices into its systems with sprites) and the union of their bounds.
	struct BatchDraw
	{
		public int First;
		public int Count;
		public BBox Bounds;
	}

	// A frame's drawing: every system's sprites in one list, and the batches the batch objects draw.
	sealed class DrawFrame
	{
		public DrawItem[] Items = new DrawItem[256];
		public int ItemCount;
		public SystemDraw[] Systems = new SystemDraw[64];
		public int SystemCount;
		public int[] Members = new int[64];
		public BatchDraw[] Batches = new BatchDraw[16];
		public int BatchCount;

		public void Clear()
		{
			Array.Clear( Systems, 0, SystemCount );
			ItemCount = 0;
			SystemCount = 0;
			BatchCount = 0;
		}
	}

	// What the snapshot builds and what the batch objects draw, swapped at the end of each snapshot.
	DrawFrame _building = new();
	DrawFrame _drawing = new();
	readonly object _drawLock = new();

	// A batch object: batch i of the frame is drawn by object i.
	sealed class BatchObject
	{
		public SceneCustomObject Object;
		public bool On;
		public BBox Bounds;
	}

	readonly List<BatchObject> _batches = new();

	// When the batch objects were last all in use: ones past what's needed go after a while unused (a new object's first frame draws on the main thread).
	float _batchesFull;
	const float BatchObjectLife = 10;

	int _renderOrder;

	void ClearRender()
	{
		foreach ( var system in _systems )
			system.Render = null;

		foreach ( var volume in _volumes )
			volume.Render = null;

		foreach ( var batch in _batches )
			batch.Object?.Delete();
		_batches.Clear();

		lock ( _drawLock )
		{
			_building.Clear();
			_drawing.Clear();
		}

		_probe?.Delete();
		_probe = null;
	}

	// The views that drew the scene lately (world units): a system's LOD is the nearest view's.
	readonly List<Vector3> _cameras = new();

	// A view the probe was drawn in (s&box units), with its frustum when the engine gave one.
	struct SeenView
	{
		public Vector3 Position;
		public Vector3 Forward;
		public Frustum Frustum;
		public bool HasFrustum;
		public long Time;
		public int Frame;
	}

	SceneCustomObject _probe;
	readonly object _viewLock = new();
	readonly List<SeenView> _views = new();

	// The views a snapshot culls against; empty when it can't tell, and then nothing is culled.
	readonly List<SeenView> _cullViews = new();

	// Views seen within this long (seconds) count.
	const float ViewLife = 0.5f;
	const int MaxViews = 16;

	static bool _noFrustum;

	// Counts snapshots, so views drawn in one frame are told from the same view a frame on.
	int _viewFrame;

	// An object every view draws, so the runtime knows where the views are (the editor's included).
	void MakeCameraProbe()
	{
		_probe = new SceneCustomObject( Scene.SceneWorld ) { RenderOverride = _ => SeeView() };
		_probe.Flags.IsOpaque = false;
		_probe.Flags.IsTranslucent = true;
		_probe.Flags.CastShadows = false;
		_probe.Bounds = new BBox( new Vector3( -1e7f ), new Vector3( 1e7f ) );
	}

	void SeeView()
	{
		var seen = new SeenView
		{
			Position = Graphics.CameraPosition,
			Forward = Graphics.CameraRotation.Forward,
			Time = System.Diagnostics.Stopwatch.GetTimestamp(),
			Frame = _viewFrame,
		};

		if ( !_noFrustum )
		{
			try
			{
				seen.Frustum = Graphics.Frustum;
				var f = seen.Frustum;
				seen.HasFrustum = f.LeftPlane.Normal.LengthSquared > 0.25f && f.RightPlane.Normal.LengthSquared > 0.25f && f.TopPlane.Normal.LengthSquared > 0.25f
					&& f.BottomPlane.Normal.LengthSquared > 0.25f && f.FarPlane.Normal.LengthSquared > 0.25f;

				// Only a frustum the view's own line of sight is inside is trusted.
				var ahead = seen.Position + seen.Forward * 16;
				seen.HasFrustum &= f.LeftPlane.GetDistance( ahead ) > 0 && f.RightPlane.GetDistance( ahead ) > 0 && f.TopPlane.GetDistance( ahead ) > 0 && f.BottomPlane.GetDistance( ahead ) > 0;
			}
			catch
			{
				_noFrustum = true;
			}
		}

		lock ( _viewLock )
		{
			// The same view a frame on (near where it was, facing about the same way) replaces itself; views drawn in one frame (cube faces, reflections, two cameras) stay apart.
			var oldest = -1;
			for ( var i = 0; i < _views.Count; i++ )
			{
				var view = _views[i];
				if ( view.Frame != seen.Frame && view.Position.DistanceSquared( seen.Position ) < Units * Units && view.Forward.Dot( seen.Forward ) > 0.7f )
				{
					_views[i] = seen;
					return;
				}

				if ( oldest < 0 || view.Time < _views[oldest].Time )
					oldest = i;
			}

			if ( _views.Count < MaxViews )
				_views.Add( seen );
			else
				_views[oldest] = seen;
		}
	}

	void UpdateCameras()
	{
		_cameras.Clear();
		_cullViews.Clear();
		lock ( _viewLock )
		{
			_viewFrame++;
			// Views seen within ViewLife of the newest (an editor that only redraws now and then keeps its last view, rather than falling back to the scene's camera somewhere else).
			long newest = 0;
			foreach ( var view in _views )
				newest = Math.Max( newest, view.Time );
			var oldest = newest - (long)(ViewLife * System.Diagnostics.Stopwatch.Frequency);
			for ( var i = _views.Count - 1; i >= 0; i-- )
			{
				if ( _views[i].Time < oldest )
					_views.RemoveAt( i );
			}

			foreach ( var view in _views )
			{
				_cameras.Add( view.Position / Units );
				_cullViews.Add( view );
			}
		}

		if ( _cameras.Count == 0 && Scene.Camera is { } camera )
			_cameras.Add( camera.WorldPosition / Units );
	}

	// What every system draws this frame, between its particles' last two ticks.
	void Snapshot( float fraction )
	{
		var frame = _building;
		frame.Clear();
		var count = 0;
		foreach ( var system in _systems )
		{
			SnapshotSystem( system, fraction, frame );
			count += system.Count;
		}

		SnapshotLightVolumes( frame );
		SnapshotLights();
		Batch( frame );

		lock ( _drawLock )
			(_building, _drawing) = (_drawing, _building);

		PlaceBatches( frame );
		ParticleCount = count;
	}

	void SnapshotSystem( SystemInstance system, float fraction, DrawFrame frame )
	{
		var definition = system.Definition;
		var particle = definition.Particle;
		var render = system.Render ??= NewRender( particle, definition.System, system.Group );

		// A local system's particles go where their places are this frame, not as of the last tick.
		if ( definition.Local )
		{
			foreach ( var location in system.Locations )
			{
				if ( location.Valid && location.Place.Valid )
					(location.Position, location.Rotation) = location.Place.Frame;
			}
		}

		// Distortion goes to the scene camera's post-processing, which the views don't cover.
		var start = frame.ItemCount;
		BBox? now = null;
		if ( system.Count > 0 && (particle.Distortion is not null || Seen( system, render, fraction )) )
			now = SnapshotParticles( system, render, fraction, frame );

		if ( Envelope( render, now ) is { } bounds )
			AddDraw( frame, render, start, frame.ItemCount - start, bounds );
	}

	// The system's sprites into the frame; the bounds of what it drew, or null if nothing.
	BBox? SnapshotParticles( SystemInstance system, RenderSystem render, float fraction, DrawFrame frame )
	{
		var definition = system.Definition;
		var particle = definition.Particle;
		var tag = particle.Tag;
		var frames = particle.Frames;

		// The farthest the sprite rectangle reaches from the particle, in sizes.
		var r = particle.SpriteRect;
		var extent = MathF.Max( MathF.Max( MathF.Abs( r.x ), MathF.Abs( r.x + r.z ) ), MathF.Max( MathF.Abs( r.y ), MathF.Abs( r.y + r.w ) ) ) * 1.5f;
		var mins = new Vector3( float.MaxValue );
		var maxs = new Vector3( float.MinValue );
		var reach = 0f;

		EnsureItems( frame, frame.ItemCount + system.Count );
		var items = frame.Items;
		var start = frame.ItemCount;
		var n = start;

		// The system's inputs change only with the location.
		SystemLocation inputsFor = null;
		for ( var i = 0; i < system.Count; i++ )
		{
			ref var p = ref system.Particles[i];
			var location = system.Locations[p.Location];
			if ( location != inputsFor )
			{
				SystemInputs( system, location );
				inputsFor = location;
			}

			var emitter = definition.Emitters[p.Emitter].Emitter;
			// As of between the last two ticks, like its position.
			var age = Math.Clamp( p.Age - (1 - fraction) * Tick * p.InvLifespan, 0, 1 );
			var turns = p.PreviousRotation + (p.Rotation - p.PreviousRotation) * fraction;
			ParticleInputs( p, age, turns );

			var size = MathF.Max( Evaluate( emitter.ParticleSize, 0.1f ), 0 ) * MathF.Max( Evaluate( emitter.Scale, 1 ), 0 );
			if ( size <= 0 )
				continue;

			var color = EvaluateColor( emitter.Tint ) * EvaluateColor( tag.Color ) * MathF.Max( Evaluate( tag.Intensity, 1 ), 0 );
			var alpha = Math.Clamp( Evaluate( emitter.Alpha, 1 ) * Evaluate( tag.Alpha, 1 ), 0, 1 );
			if ( alpha <= 0 )
				continue;

			// The emitter's rotation (turns) added to the particle's own spin; a quarter more for bitmaps authored upright.
			var rotation = (Evaluate( emitter.Rotation, 0 ) + turns) * MathF.PI * 2;
			if ( tag.AuthoredVertically )
				rotation += MathF.PI / 2;

			// The frame from the frame index (0-1 over the frames), blended into the next.
			var frameCount = frames.Length;
			var frameIndex = Math.Clamp( Evaluate( tag.FrameIndex, 0 ), 0, 1 ) * (tag.OneShotAnimation ? frameCount - 1 : frameCount);
			var whole = Math.Clamp( (int)MathF.Floor( frameIndex ), 0, frameCount - 1 );
			var blend = particle.FrameBlend ? frameIndex - MathF.Floor( frameIndex ) : 0;

			var position = p.Previous + (p.Position - p.Previous) * fraction;
			var direction = p.Velocity;
			if ( definition.Local )
			{
				position = location.Position + location.Rotation * position;
				direction = location.Rotation * direction;
			}

			var aspect = MathF.Max( Evaluate( tag.AspectRatio, 1 ), 0.01f );
			items[n++] = new DrawItem
			{
				Position = position * Units,
				Direction = direction,
				Frame = location.Rotation,
				Rotation = rotation,
				Size = size * Units,
				Aspect = aspect,
				Color = new Vector4( color.x, color.y, color.z, alpha ),
				BlackPoint = Math.Clamp( Evaluate( emitter.AlphaBlackPoint, 0 ), 0, 1 ),
				PaletteRow = Math.Clamp( Evaluate( tag.PaletteAnimation, 0 ), 0, 1 ),
				Sprite = frames[whole],
				Next = frames[(whole + 1) % frameCount],
				Blend = blend,
				Mirror = (byte)((tag.RandomUMirror && ((int)(p.Random * 4) & 1) != 0 ? MirrorU : 0) | (tag.RandomVMirror && ((int)(p.Random * 4) & 2) != 0 ? MirrorV : 0)),
			};

			mins = mins.ComponentMin( position * Units );
			maxs = maxs.ComponentMax( position * Units );
			reach = MathF.Max( reach, size * Units * extent * MathF.Max( aspect, 1 ) );
		}

		frame.ItemCount = n;
		if ( n == start )
			return null;

		render.Reach = reach;
		return new BBox( mins - reach, maxs + reach );
	}

	// Room for a view to have moved since the views were seen: a share of the distance to it (about 14 degrees of turn) and a world unit; LOD distances get half a world unit; reach may grow by half.
	const float ViewSlack = 0.25f;
	const float ViewPadding = Units;
	const float LodSlack = 0.5f;
	const float ReachGrowth = 1.5f;

	// Whether a view may see the system's particles this frame: by the LOD at their centres, and by the frustum with the reach they had last frame. Last frame's views, so with room for them to have moved.
	bool Seen( SystemInstance system, RenderSystem render, float fraction )
	{
		if ( _cullViews.Count == 0 )
			return true;

		var local = system.Definition.Local;
		var mins = new Vector3( float.MaxValue );
		var maxs = new Vector3( float.MinValue );
		for ( var i = 0; i < system.Count; i++ )
		{
			ref var p = ref system.Particles[i];
			var position = p.Previous + (p.Position - p.Previous) * fraction;
			if ( local )
			{
				var location = system.Locations[p.Location];
				position = location.Position + location.Rotation * position;
			}

			mins = mins.ComponentMin( position );
			maxs = maxs.ComponentMax( position );
		}

		var centres = new BBox( mins * Units, maxs * Units );
		var lod = render.System;
		var lodCulls = lod is { LodAlwaysOne: false, LodOut: > 0 };
		var centre = centres.Center;
		var radius = (centres.Maxs - centres.Mins).Length * 0.5f + render.Reach * ReachGrowth;
		foreach ( var view in _cullViews )
		{
			// Halo draws nothing nearer than the in distance or past the out distance.
			if ( lodCulls )
			{
				var near = DistanceTo( centres, view.Position ) / Units;
				var far = FarthestTo( centres, view.Position ) / Units;
				if ( near >= lod.LodOut + LodSlack || far <= lod.LodIn - LodSlack )
					continue;
			}

			if ( render.Reach < 0 || !view.HasFrustum || InView( view, centre, radius ) )
				return true;
		}

		return false;
	}

	// Whether a sphere is inside a view's frustum, the sides and far plane pushed out by the slack.
	static bool InView( in SeenView view, Vector3 centre, float radius )
	{
		var margin = -(radius + ViewSlack * centre.Distance( view.Position ) + ViewPadding);
		var f = view.Frustum;
		return f.LeftPlane.GetDistance( centre ) >= margin && f.RightPlane.GetDistance( centre ) >= margin && f.TopPlane.GetDistance( centre ) >= margin
			&& f.BottomPlane.GetDistance( centre ) >= margin && f.FarPlane.GetDistance( centre ) >= margin;
	}

	// The distance from a point to a box, 0 inside: what s&box sorts translucent objects by.
	static float DistanceTo( in BBox box, Vector3 point ) => (point.ComponentMax( box.Mins ).ComponentMin( box.Maxs ) - point).Length;

	static float FarthestTo( in BBox box, Vector3 point )
	{
		var a = point - box.Mins;
		var b = point - box.Maxs;
		return new Vector3( MathF.Max( MathF.Abs( a.x ), MathF.Abs( b.x ) ), MathF.Max( MathF.Abs( a.y ), MathF.Abs( b.y ) ), MathF.Max( MathF.Abs( a.z ), MathF.Abs( b.z ) ) ).Length;
	}

	// Ages a system's windows and adds this frame's bounds; its bounds over the last window or two, or null if it drew nothing in them.
	BBox? Envelope( RenderSystem render, BBox? now )
	{
		if ( _now - render.WindowStart >= BoundsWindow )
		{
			render.LastWindow = render.Window;
			render.Window = null;
			render.WindowStart = _now;
		}

		if ( now is { } box )
			render.Window = render.Window is { } window ? window.AddBBox( box ) : box;

		return render.Window is { } current ? (render.LastWindow is { } last ? current.AddBBox( last ) : current) : render.LastWindow;
	}

	static void EnsureItems( DrawFrame frame, int count )
	{
		if ( frame.Items.Length < count )
			Array.Resize( ref frame.Items, Math.Max( count, frame.Items.Length * 2 ) );
	}

	static void AddDraw( DrawFrame frame, RenderSystem render, int start, int count, BBox bounds )
	{
		if ( frame.SystemCount == frame.Systems.Length )
			Array.Resize( ref frame.Systems, frame.SystemCount * 2 );
		frame.Systems[frame.SystemCount++] = new SystemDraw { Render = render, Start = start, Count = count, Bounds = bounds };
	}

	RenderSystem NewRender( Halo3ParticleDefinition particle, EffectParticleSystem system, object group ) => new()
	{
		Particle = particle,
		System = system,
		Group = group,
		NearFadeRange = (system?.NearFadeRange ?? 0) * Units,
		NearFadeCutoff = (system?.NearFadeCutoff ?? 0) * Units,
		Order = _renderOrder++,
		WindowStart = _now,
	};

	// Effect groups share a batch when one lies within the other's bounds give or take this (s&box units) on every side, so the smaller sorts as the larger does.
	const float BatchSlack = Units * 2;

	// Switches for measuring: batches by each system's own bounds as before effect groups, or every system in one batch.
#if DEBUG
	[ConVar( "halo3_particles_by_system", Help = "Batches Halo 3 particle systems by their own bounds (half a world unit of slack) rather than by effect, as before effect batching." )]
#endif
	public static bool BatchBySystem { get; set; }

#if DEBUG
	[ConVar( "halo3_particles_single_pass", Help = "Draws every Halo 3 particle system from one transparent object, far to near, after the rest of the transparents." )]
#endif
	public static bool SinglePass { get; set; }

	// Bounds that hold any view, so the single batch sorts last.
	static readonly BBox Everywhere = new( new Vector3( -1e7f ), new Vector3( 1e7f ) );

	readonly Dictionary<object, int> _groupIndex = new();
	BBox[] _groupUnion = new BBox[16];
	int[] _groupCluster = new int[16];
	BBox[] _clusterUnion = new BBox[16];
	Vector3[] _clusterInnerMins = new Vector3[16];
	Vector3[] _clusterInnerMaxs = new Vector3[16];
	int[] _clusterSize = new int[16];
	int[] _groupOf = new int[64];

	// Groups the frame's systems with sprites into batches: by effect group, each group joining the first cluster (in the order they were made) whose bounds it fits with.
	void Batch( DrawFrame frame )
	{
		if ( _groupOf.Length < frame.SystemCount )
			Array.Resize( ref _groupOf, Math.Max( frame.SystemCount, _groupOf.Length * 2 ) );

		var bySystem = BatchBySystem;
		var single = SinglePass;
		var slack = bySystem ? Units * 0.5f : BatchSlack;
		_groupIndex.Clear();
		var groups = 0;
		for ( var i = 0; i < frame.SystemCount; i++ )
		{
			_groupOf[i] = -1;
			ref var system = ref frame.Systems[i];
			if ( system.Count == 0 || system.Render.Particle.Material is null )
				continue;

			var key = single ? this : bySystem ? system.Render : system.Render.Group ?? system.Render;
			if ( !_groupIndex.TryGetValue( key, out var g ) )
			{
				if ( groups == _groupUnion.Length )
				{
					Array.Resize( ref _groupUnion, groups * 2 );
					Array.Resize( ref _groupCluster, groups * 2 );
				}

				g = groups++;
				_groupIndex[key] = g;
				_groupUnion[g] = system.Bounds;
			}
			else
			{
				_groupUnion[g] = _groupUnion[g].AddBBox( system.Bounds );
			}

			_groupOf[i] = g;
		}

		var clusters = 0;
		for ( var g = 0; g < groups; g++ )
		{
			var bounds = _groupUnion[g];
			var chosen = -1;
			for ( var c = 0; c < clusters; c++ )
			{
				var cluster = _clusterUnion[c];
				var union = cluster.AddBBox( bounds );
				var innerMins = _clusterInnerMins[c].ComponentMax( bounds.Mins );
				var innerMaxs = _clusterInnerMaxs[c].ComponentMin( bounds.Maxs );
				var fits = bySystem
					? Within( innerMins - union.Mins, slack ) && Within( union.Maxs - innerMaxs, slack )
					: Within( cluster.Mins - union.Mins, slack ) && Within( union.Maxs - cluster.Maxs, slack ) || Within( bounds.Mins - union.Mins, slack ) && Within( union.Maxs - bounds.Maxs, slack );
				if ( !fits )
					continue;

				_clusterUnion[c] = union;
				_clusterInnerMins[c] = innerMins;
				_clusterInnerMaxs[c] = innerMaxs;
				chosen = c;
				break;
			}

			if ( chosen < 0 )
			{
				if ( clusters == _clusterUnion.Length )
				{
					Array.Resize( ref _clusterUnion, clusters * 2 );
					Array.Resize( ref _clusterInnerMins, clusters * 2 );
					Array.Resize( ref _clusterInnerMaxs, clusters * 2 );
					Array.Resize( ref _clusterSize, clusters * 2 );
				}

				chosen = clusters++;
				_clusterUnion[chosen] = bounds;
				_clusterInnerMins[chosen] = bounds.Mins;
				_clusterInnerMaxs[chosen] = bounds.Maxs;
				_clusterSize[chosen] = 0;
			}

			_groupCluster[g] = chosen;
		}

		if ( frame.Batches.Length < clusters )
			Array.Resize( ref frame.Batches, Math.Max( clusters, frame.Batches.Length * 2 ) );
		if ( frame.Members.Length < frame.SystemCount )
			Array.Resize( ref frame.Members, Math.Max( frame.SystemCount, frame.Members.Length * 2 ) );

		for ( var i = 0; i < frame.SystemCount; i++ )
		{
			if ( _groupOf[i] >= 0 )
				_clusterSize[_groupCluster[_groupOf[i]]]++;
		}

		var first = 0;
		for ( var c = 0; c < clusters; c++ )
		{
			frame.Batches[c] = new BatchDraw { First = first, Bounds = single ? Everywhere : _clusterUnion[c] };
			first += _clusterSize[c];
		}

		for ( var i = 0; i < frame.SystemCount; i++ )
		{
			if ( _groupOf[i] < 0 )
				continue;

			ref var batch = ref frame.Batches[_groupCluster[_groupOf[i]]];
			frame.Members[batch.First + batch.Count++] = i;
		}

		frame.BatchCount = clusters;
	}

	static bool Within( Vector3 gap, float slack ) => gap.x <= slack && gap.y <= slack && gap.z <= slack;

	// Puts the batch objects where this frame's batches are; the rest are off.
	void PlaceBatches( DrawFrame frame )
	{
		for ( var i = 0; i < frame.BatchCount; i++ )
		{
			if ( i == _batches.Count )
				_batches.Add( new BatchObject() );

			var batch = _batches[i];
			if ( batch.Object is null || !batch.Object.IsValid() )
			{
				batch.Object = NewBatchObject( i );
				batch.On = false;
			}

			ref var draw = ref frame.Batches[i];
			if ( !batch.On || batch.Bounds.Mins != draw.Bounds.Mins || batch.Bounds.Maxs != draw.Bounds.Maxs )
			{
				batch.Bounds = draw.Bounds;
				batch.Object.Bounds = draw.Bounds;
			}

			if ( !batch.On )
			{
				batch.On = true;
				batch.Object.RenderingEnabled = true;
			}
		}

		for ( var i = frame.BatchCount; i < _batches.Count; i++ )
		{
			var batch = _batches[i];
			if ( batch.On && batch.Object.IsValid() )
				batch.Object.RenderingEnabled = false;
			batch.On = false;
		}

		if ( frame.BatchCount >= _batches.Count )
		{
			_batchesFull = _now;
		}
		else if ( _now - _batchesFull > BatchObjectLife )
		{
			for ( var i = _batches.Count - 1; i >= frame.BatchCount; i-- )
			{
				_batches[i].Object?.Delete();
				_batches.RemoveAt( i );
			}

			_batchesFull = _now;
		}
	}

	SceneCustomObject NewBatchObject( int index )
	{
		var so = new SceneCustomObject( Scene.SceneWorld ) { RenderOverride = _ => RenderBatch( index ) };
		so.Flags.IsOpaque = false;
		so.Flags.IsTranslucent = true;
		so.Flags.CastShadows = false;
		so.RenderingEnabled = false;
		return so;
	}

	// Drawing a batch, in the extract (main thread) for each view.

	[ThreadStatic] static Vertex[] _vertices;
	[ThreadStatic] static ushort[] _indices;
	[ThreadStatic] static int[] _order;
	[ThreadStatic] static float[] _orderDistance;

	const int MaxQuadsPerDraw = 16384;

	static bool _warnedInvalidMaterial;

	void RenderBatch( int index )
	{
		try
		{
			lock ( _drawLock )
			{
				var frame = _drawing;
				if ( index < frame.BatchCount )
					DrawBatch( frame, frame.Batches[index] );
			}
		}
		catch ( Exception e )
		{
			Halo3Mount.Current?.Logger.Warning( $"Couldn't draw Halo 3 particles: {e.Message}" );
		}
	}

	static void DrawBatch( DrawFrame frame, in BatchDraw batch )
	{
		var camera = Graphics.CameraPosition;
		var rotation = Graphics.CameraRotation;

		// Its systems far to near by the view's distance to their bounds (0 inside), as s&box sorts objects; the older first at the same distance.
		if ( _order is null || _order.Length < batch.Count )
		{
			_order = new int[Math.Max( batch.Count, 64 )];
			_orderDistance = new float[_order.Length];
		}

		var order = _order;
		var distances = _orderDistance;
		var count = 0;
		for ( var m = 0; m < batch.Count; m++ )
		{
			var s = frame.Members[batch.First + m];
			ref var system = ref frame.Systems[s];
			if ( system.Count == 0 )
				continue;

			var distance = DistanceTo( system.Bounds, camera );
			var j = count++;
			while ( j > 0 && (distances[j - 1] < distance || (distances[j - 1] == distance && frame.Systems[order[j - 1]].Render.Order > system.Render.Order)) )
			{
				order[j] = order[j - 1];
				distances[j] = distances[j - 1];
				j--;
			}

			order[j] = s;
			distances[j] = distance;
		}

		var vertices = _vertices ??= new Vertex[MaxQuadsPerDraw * 4];
		var indices = _indices ??= MakeIndices();
		Material material = null;
		var quads = 0;
		for ( var k = 0; k < count; k++ )
		{
			ref var system = ref frame.Systems[order[k]];
			if ( system.Render.Particle.Material is not { } next )
				continue;

			// A material the engine let go of draws nothing: say so once.
			if ( !next.IsValid() )
			{
				if ( !_warnedInvalidMaterial )
				{
					_warnedInvalidMaterial = true;
					Halo3Mount.Current?.Logger.Warning( $"Halo 3 particles: material {next.Name} is no longer valid" );
				}
				continue;
			}

			// Neighbours with one material go in one draw.
			if ( !ReferenceEquals( next, material ) )
			{
				Flush( vertices, indices, ref quads, material );
				material = next;
			}

			AddSprites( frame, system, vertices, indices, ref quads, material, camera, rotation );
		}

		Flush( vertices, indices, ref quads, material );
	}

	static void Flush( Vertex[] vertices, ushort[] indices, ref int quads, Material material )
	{
		if ( quads > 0 && material is not null )
			Graphics.Draw( vertices.AsSpan(), quads * 4, indices.AsSpan(), quads * 6, material );
		quads = 0;
	}

	// A system's sprites as this view sees them, after the quads already built.
	static void AddSprites( DrawFrame frame, in SystemDraw system, Vertex[] vertices, ushort[] indices, ref int quads, Material material, Vector3 camera, Rotation rotation )
	{
		var render = system.Render;
		var billboard = render.Particle.Tag?.BillboardStyle ?? 0;
		var rect = render.Particle.SpriteRect;
		var forward = rotation.Forward;
		var fades = render.NearFadeRange > 0 || render.NearFadeCutoff > 0;
		var end = system.Start + system.Count;
		for ( var i = system.Start; i < end; i++ )
		{
			ref var item = ref frame.Items[i];
			var toItem = item.Position - camera;
			var depth = toItem.Dot( forward );
			if ( depth < 1 )
				continue;

			// Halo culls a system where its LOD (the view's distance between its in and out distances) is 0.
			if ( render.System is { } lodSystem && lodSystem.LodAt( toItem.Length / Units ) <= 0 )
				continue;

			// Near fade: nothing nearer than the cutoff, faded in over the range past it.
			var color = item.Color;
			if ( fades )
			{
				color.w *= Math.Clamp( (depth - render.NearFadeCutoff) / MathF.Max( render.NearFadeRange, 1e-3f ), 0, 1 );
				if ( color.w <= 0 )
					continue;
			}

			if ( quads == MaxQuadsPerDraw )
				Flush( vertices, indices, ref quads, material );

			if ( render.LightVolume )
			{
				AddProfile( vertices, quads * 4, item, color, toItem );
				quads++;
				continue;
			}

			var (x, y, roll) = Axes( billboard, item, toItem, rotation );
			if ( x == Vector3.Zero )
				continue;

			color.w *= EdgeFade( render.Particle.Tag, x, y, toItem );
			if ( color.w <= 0 )
				continue;

			AddQuad( vertices, quads * 4, item, rect, color, x, y, roll );
			quads++;
		}
	}

	// "Fade when viewed edge-on" (appearance 0x80), as MCC's particle VS: gone within the cutoff (degrees) of edge-on, faded in over the range (degrees) past it.
	static float EdgeFade( ParticleTag tag, Vector3 x, Vector3 y, Vector3 toItem )
	{
		if ( tag is null || !tag.FadesEdgeOn )
			return 1;

		var normal = x.Cross( y );
		var length = normal.Length * toItem.Length;
		if ( length < 1e-12f )
			return 1;

		var fromEdge = MathF.Asin( Math.Clamp( MathF.Abs( normal.Dot( toItem ) ) / length, 0, 1 ) ) * (180f / MathF.PI);
		if ( tag.AngleFadeRange <= 0 )
			return fromEdge > tag.AngleFadeCutoff ? 1 : 0;
		return Math.Clamp( (fromEdge - tag.AngleFadeCutoff) / tag.AngleFadeRange, 0, 1 );
	}

	// A billboard's axes (right, up) and whether the particle's rotation turns it in that plane.
	static (Vector3 X, Vector3 Y, bool Roll) Axes( int billboard, in DrawItem item, Vector3 toItem, Rotation camera )
	{
		switch ( billboard )
		{
			case 1:
			{
				// Camera facing: toward the camera's position, upright by the camera's up.
				var forward = toItem.Normal;
				var right = forward.Cross( camera.Up );
				if ( right.LengthSquared < 1e-8f )
					return (camera.Right, camera.Up, true);
				right = right.Normal;
				return (right, right.Cross( forward ), true);
			}

			case 2:
			{
				// Parallel to its direction: u along it, turned about it to face the viewer.
				if ( item.Direction.LengthSquared < 1e-12f )
					return (camera.Right, camera.Up, true);
				var axis = item.Direction.Normal;
				var side = toItem.Cross( axis );
				return side.LengthSquared < 1e-12f ? (Vector3.Zero, Vector3.Zero, false) : (axis, side.Normal, false);
			}

			case 3:
			{
				// Perpendicular to its direction: flat across it.
				if ( item.Direction.LengthSquared < 1e-12f )
					return (camera.Right, camera.Up, true);
				var axis = item.Direction.Normal;
				var reference = axis.z * axis.z > 0.99f ? Vector3.Left : Vector3.Up;
				var x = axis.Cross( reference ).Normal;
				return (x, x.Cross( axis ), true);
			}

			case 4:
			case 6:
			{
				// Vertical: upright (the world's up, or the location's), turned about it to face the viewer.
				var up = billboard == 6 ? item.Frame.Up : Vector3.Up;
				var side = up.Cross( toItem );
				return side.LengthSquared < 1e-12f ? (camera.Right, camera.Up, true) : (-side.Normal, up, false);
			}

			case 5:
			case 8:
				// Horizontal: flat on the world's horizontal plane.
				return (Vector3.Forward, Vector3.Left, true);

			case 7:
				// Local horizontal: flat in the location's forward-left plane.
				return (item.Frame.Forward, item.Frame.Left, true);

			case 9:
			{
				// Velocity horizontal: flat, u along its horizontal direction.
				var flat = item.Direction.WithZ( 0 );
				if ( flat.LengthSquared < 1e-12f )
					return (Vector3.Forward, Vector3.Left, true);
				var x = flat.Normal;
				return (x, Vector3.Up.Cross( x ), false);
			}

			default:
				// Screen facing: the view's own axes.
				return (camera.Right, camera.Up, true);
		}
	}

	// A sprite's quad: the runtime sprite rectangle (x, y, width, height, y up) times its size, x stretched by the aspect ratio, rolled, on axes x and y.
	static void AddQuad( Vertex[] vertices, int at, in DrawItem item, Vector4 rect, Vector4 color, Vector3 x, Vector3 y, bool roll )
	{
		var (sine, cosine) = roll && item.Rotation != 0 ? MathF.SinCos( item.Rotation ) : (0f, 1f);
		var mirrorU = (item.Mirror & MirrorU) != 0;
		var mirrorV = (item.Mirror & MirrorV) != 0;

		for ( var c = 0; c < 4; c++ )
		{
			float u = c is 1 or 2 ? 1 : 0;
			float v = c >= 2 ? 1 : 0;
			var su = mirrorU ? 1 - u : u;
			var sv = mirrorV ? 1 - v : v;

			// Halo's sprite rectangle has y up, the texture v down.
			var cx = (rect.x + u * rect.z) * item.Aspect;
			var cy = rect.y + (1 - v) * rect.w;
			var rx = cx * cosine - cy * sine;
			var ry = cy * cosine + cx * sine;

			ref var corner = ref vertices[at + c];
			corner.Position = item.Position + (x * rx + y * ry) * item.Size;
			corner.Color = Color32.White;
			corner.TexCoord0 = new Vector4( item.Sprite.x + su * item.Sprite.z, item.Sprite.y + sv * item.Sprite.w, item.Next.x + su * item.Next.z, item.Next.y + sv * item.Next.w );
			corner.TexCoord1 = color;
			corner.Normal = new Vector3( su, sv, item.Blend );
			corner.Tangent = new Vector4( item.BlackPoint, item.PaletteRow, 0, 0 );
		}
	}

	// The distortion systems' quads for the scene camera's post-processing (Halo3Distortion), as AddSprites builds sprites.
	void WriteDistortion()
	{
		if ( Halo3Distortion.For( Scene ) is not { } target )
			return;

		var quads = 0;
		if ( Scene.Camera is { } view && view.IsValid() )
		{
			var camera = view.WorldPosition;
			var rotation = view.WorldRotation;
			var vertices = target.Begin();
			lock ( _drawLock )
			{
				var frame = _drawing;
				for ( var s = 0; s < frame.SystemCount; s++ )
				{
					ref var system = ref frame.Systems[s];
					var render = system.Render;
					if ( render.Particle.Distortion is not { } look )
						continue;

					var billboard = render.Particle.Tag?.BillboardStyle ?? 0;
					var rect = render.Particle.SpriteRect;
					var end = system.Start + system.Count;
					for ( var i = system.Start; i < end && quads < Halo3Distortion.MaximumQuads; i++ )
					{
						ref var item = ref frame.Items[i];
						var toItem = item.Position - camera;
						var depth = toItem.Dot( rotation.Forward );
						if ( depth < 1 )
							continue;
						if ( render.System is { } lodSystem && lodSystem.LodAt( toItem.Length / Units ) <= 0 )
							continue;

						var alpha = item.Color.w;
						if ( render.NearFadeRange > 0 || render.NearFadeCutoff > 0 )
							alpha *= Math.Clamp( (depth - render.NearFadeCutoff) / MathF.Max( render.NearFadeRange, 1e-3f ), 0, 1 );
						if ( alpha <= 0 )
							continue;

						var (x, y, roll) = Axes( billboard, item, toItem, rotation );
						if ( x == Vector3.Zero )
							continue;

						alpha *= EdgeFade( render.Particle.Tag, x, y, toItem );
						if ( alpha <= 0 )
							continue;

						AddDistortionQuad( vertices, quads * 6, item, rect, alpha, x, y, roll, look );
						quads++;
					}
				}
			}
		}

		target.End( quads );
	}

	// A distortion sprite as two triangles: the quad AddQuad makes, with the texture's u and up axes (rolled and mirrored as the sprite is) for the offset.
	static void AddDistortionQuad( Vertex[] vertices, int at, in DrawItem item, Vector4 rect, float alpha, Vector3 x, Vector3 y, bool roll, Halo3DistortionLook look )
	{
		var (sine, cosine) = roll && item.Rotation != 0 ? MathF.SinCos( item.Rotation ) : (0f, 1f);
		var mirrorU = (item.Mirror & MirrorU) != 0;
		var mirrorV = (item.Mirror & MirrorV) != 0;
		var axisU = (x * cosine + y * sine) * (mirrorU ? -1 : 1);
		var axisUp = (y * cosine - x * sine) * (mirrorV ? -1 : 1);

		Span<Vertex> corners = stackalloc Vertex[4];
		for ( var c = 0; c < 4; c++ )
		{
			float u = c is 1 or 2 ? 1 : 0;
			float v = c >= 2 ? 1 : 0;
			var su = mirrorU ? 1 - u : u;
			var sv = mirrorV ? 1 - v : v;
			var cx = (rect.x + u * rect.z) * item.Aspect;
			var cy = rect.y + (1 - v) * rect.w;
			var rx = cx * cosine - cy * sine;
			var ry = cy * cosine + cx * sine;

			corners[c] = new Vertex
			{
				Position = item.Position + (x * rx + y * ry) * item.Size,
				Normal = axisU,
				Tangent = new Vector4( axisUp, alpha ),
				TexCoord0 = new Vector4( item.Sprite.x + su * item.Sprite.z, item.Sprite.y + sv * item.Sprite.w, look.Texture, look.Expensive ? 1 : 0 ),
				TexCoord1 = new Vector4( look.DepthFadeRange, look.Scale, Units, 0 ),
				Color = Color32.White,
			};
		}

		vertices[at] = corners[0];
		vertices[at + 1] = corners[1];
		vertices[at + 2] = corners[2];
		vertices[at + 3] = corners[0];
		vertices[at + 4] = corners[2];
		vertices[at + 5] = corners[3];
	}

	static ushort[] MakeIndices()
	{
		var indices = new ushort[MaxQuadsPerDraw * 6];
		for ( var i = 0; i < MaxQuadsPerDraw; i++ )
		{
			var v = (ushort)(i * 4);
			indices[i * 6] = v;
			indices[i * 6 + 1] = (ushort)(v + 1);
			indices[i * 6 + 2] = (ushort)(v + 2);
			indices[i * 6 + 3] = v;
			indices[i * 6 + 4] = (ushort)(v + 2);
			indices[i * 6 + 5] = (ushort)(v + 3);
		}

		return indices;
	}
}
