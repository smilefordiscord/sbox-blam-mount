using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Halo 3 beams (beam) and contrails (cntl) rendered as ribbon/quad strips through halo3_particle.shader:
// - Beams run along an effect location's forward axis (or from primary to secondary location) while their event is active, supporting AlignedRibbon, Cross and NGon profiles with UV tiling/scrolling and origin/edge fade.
// - Contrails emit aging profile points behind moving effect locations, integrating self-acceleration and rotation and staying alive after the effect ends until their trail finishes fading out.
sealed partial class Halo3ParticleWorld
{
	sealed class CompiledBeam
	{
		public BeamSystem Beam;
		public Material Material;
	}

	sealed class CompiledContrail
	{
		public ContrailSystem Contrail;
		public Material Material;
	}

	sealed class BeamInstance
	{
		public CompiledBeam Definition;
		public EffectInstance Effect;
		public Place Place;
		public Place? SecondaryPlace;
		public Vector3 Offset;
		public Rotation Orientation = Rotation.Identity;
		public float Random, Correlation1, Correlation2;
		public int LastTick;
		public float Age;
	}

	struct ContrailPoint
	{
		public Vector3 Position;
		public Vector3 Previous;
		public Vector3 Velocity;
		public float CumulativeLength;
		public float Age;
		public float InvLifespan;
		public float Rotation;
		public float Random;
		public float C1, C2, C3, C4;
	}

	sealed class ContrailInstance
	{
		public CompiledContrail Definition;
		public EffectInstance Effect;
		public Place Place;
		public Vector3 Offset;
		public Rotation Orientation = Rotation.Identity;
		public float Random, Correlation1, Correlation2;
		public float RandomUOffset, RandomVOffset;
		public int LastTick;
		public float Age;
		public float A = 1, B = 1;
		public Vector3 LastEmitterPos;
		public bool HasLastEmitterPos;
		public float TotalDistance;
		public float Speed;
		public float EmitAccumulator;
		public readonly List<ContrailPoint> Points = new();
	}

	// A fast projectile can have reached its target before the first render. Remember
	// where the tracer started, independently of where the effect root has moved.
	const string TracerOrigin = "halo tracer origin";
	internal static void SeedTracer( GameObject trail, Vector3 muzzle )
	{
		var marker = new GameObject( trail, true, TracerOrigin );
		marker.LocalPosition = muzzle / Units;
	}

	struct RibbonNode
	{
		public Vector3 Position;
		public Vector3 Axis;
		public float Thickness;
		public float Rotation;
		public Vector4 Color;
		public float BlackPoint;
		public float PaletteRow;
		public float U;
	}

	struct RibbonStrip
	{
		public Material Material;
		public BeamProfileShape Shape;
		public int NGonSides;
		public float VTile;
		public float VScroll;
		public float EdgeFadeRange;
		public float EdgeFadeCutoff;
		public int Start;
		public int Count;
		public BBox Bounds;
	}

	sealed class RibbonFrame
	{
		public RibbonNode[] Nodes = new RibbonNode[256];
		public int NodeCount;
		public RibbonStrip[] Strips = new RibbonStrip[32];
		public int StripCount;

		public void Clear()
		{
			Array.Clear( Strips, 0, StripCount );
			NodeCount = 0;
			StripCount = 0;
		}
	}

	const int MaxBeams = 128;
	const int MaxContrails = 128;
	const int MaxBeamProfiles = 64;
	const int MaxContrailPoints = 128;

	static readonly string[] RibbonBlendModes =
	[
		"opaque", "additive", "multiply", "alpha_blend", "double_multiply", "maximum",
		"multiply_add", "add_src_times_dstalpha", "add_src_times_srcalpha", "inv_alpha_blend", "pre_multiplied_alpha"
	];

	static readonly Dictionary<(string Map, string Path), CompiledBeam[]> BeamCache = new();
	static readonly Dictionary<(string Map, string Path), CompiledContrail[]> ContrailCache = new();

	readonly List<BeamInstance> _beams = new();
	readonly Dictionary<(EffectInstance Effect, int Event, int Part, int Place, int Beam), BeamInstance> _beamsByKey = new();
	readonly List<ContrailInstance> _contrails = new();
	readonly Dictionary<(EffectInstance Effect, int Event, int Part, int Place, int Contrail), ContrailInstance> _contrailsByKey = new();
	readonly float[] _beamInputs = new float[12];
	readonly float[] _contrailInputs = new float[16];

	RibbonFrame _ribbonBuilding = new();
	RibbonFrame _ribbonDrawing = new();
	readonly object _ribbonLock = new();
	RenderSlots _ribbonSlots;

	[ThreadStatic] static Vertex[] _ribbonVertices;

	internal static void ClearBeamCache()
	{
		lock ( BeamCache ) BeamCache.Clear();
		lock ( ContrailCache ) ContrailCache.Clear();
	}

	// Steps beams and contrails at Halo's 30 Hz tick (call from Halo3ParticleWorld.OnPreRender inside the tick loop).
	void UpdateBeamsAndContrails( float dt )
	{
		StepContrails( dt );
		PruneBeams();
	}

	// Builds view-independent ribbon strips for the current frame and places their transparent draw slots.
	void SnapshotBeamsAndContrails( float fraction )
	{
		var frame = _ribbonBuilding;
		frame.Clear();

		for ( var i = 0; i < _beams.Count; i++ )
		{
			var beam = _beams[i];
			if ( beam.LastTick >= _ticks - 1 && beam.Place.Valid && !beam.Effect.Done && !beam.Effect.Dormant )
				SnapshotBeam( beam, frame );
		}

		for ( var i = 0; i < _contrails.Count; i++ )
		{
			var contrail = _contrails[i];
			if ( contrail.Points.Count >= 2 )
				SnapshotContrail( contrail, fraction, frame );
		}

		lock ( _ribbonLock )
			(_ribbonBuilding, _ribbonDrawing) = (_ribbonDrawing, _ribbonBuilding);

		_ribbonSlots ??= new RenderSlots( RenderRibbon );
		_ribbonSlots.Place( Scene.SceneWorld, frame.StripCount, i => frame.Strips[i].Bounds, _now );
	}

	// Releases draw slots and clears active beams and contrails (call from Halo3ParticleWorld.OnDisabled).
	void ClearBeamsAndContrails()
	{
		_ribbonSlots?.Clear();
		lock ( _ribbonLock )
		{
			_ribbonBuilding.Clear();
			_ribbonDrawing.Clear();
		}
		_beams.Clear();
		_beamsByKey.Clear();
		_contrails.Clear();
		_contrailsByKey.Clear();
	}

	// Touch the parts while their event actually emits. A 1/60 s event may already
	// have restarted by the time we step the contrail points at 30 Hz.
	void ShowRibbons( EffectInstance effect, EventRun run, float age )
	{
		var ev = effect.Definition.Events[run.Event].Event;
		if ( ev is null || ev.Disabled ) return;
		for ( var pi = 0; pi < ev.Parts.Count; pi++ )
		{
			var part = ev.Parts[pi];
			if ( !EffectTag.VisibleInCamera( part.CameraMode, effect.Definition.FirstPerson ) || part.Type is null || part.Type.Address == 0 )
				continue;

			if ( BeamTag.IsBeam( part.Type ) )
				TouchBeamPart( effect, run.Event, pi, part, age );
			else if ( ContrailTag.IsContrail( part.Type ) )
				TouchContrailPart( effect, run.Event, pi, part, age );
		}
	}

	void TouchBeamPart( EffectInstance effect, int eventIndex, int partIndex, EffectPart part, float age )
	{
		var compiled = GetBeams( part.Type );
		if ( compiled is not { Length: > 0 } )
			return;

		var loc = part.Location >= 0 && part.Location < effect.Locations.Length ? part.Location : 0;
		var places = effect.Locations[loc];
		List<Place> secondaryPlaces = part.SecondaryLocation >= 0 && part.SecondaryLocation != part.Location && part.SecondaryLocation < effect.Locations.Length
			? effect.Locations[part.SecondaryLocation]
			: null;

		var offset = new Vector3( part.RelativeOffset.X, part.RelativeOffset.Y, part.RelativeOffset.Z );
		var orientation = Rotation.From( -part.RelativeOrientation.Y.RadianToDegree(), part.RelativeOrientation.X.RadianToDegree(), 0 );

		for ( var p = 0; p < places.Count; p++ )
		{
			Place? secondary = secondaryPlaces is { Count: > 0 } ? secondaryPlaces[Math.Min( p, secondaryPlaces.Count - 1 )] : null;
			for ( var b = 0; b < compiled.Length; b++ )
			{
				var key = (effect, eventIndex, partIndex, p, b);
				if ( !_beamsByKey.TryGetValue( key, out var instance ) )
				{
					if ( _beams.Count >= MaxBeams )
						continue;
					instance = new BeamInstance
					{
						Definition = compiled[b],
						Effect = effect,
						Random = _random.Next(),
						Correlation1 = _random.Next(),
						Correlation2 = _random.Next(),
					};
					_beamsByKey[key] = instance;
					_beams.Add( instance );
				}

				instance.Place = places[p];
				instance.SecondaryPlace = secondary;
				instance.Offset = offset;
				instance.Orientation = orientation;
				instance.LastTick = _ticks;
				instance.Age = age;
			}
		}
	}

	void TouchContrailPart( EffectInstance effect, int eventIndex, int partIndex, EffectPart part, float age )
	{
		var compiled = GetContrails( part.Type );
		if ( compiled is not { Length: > 0 } )
			return;

		var loc = part.Location >= 0 && part.Location < effect.Locations.Length ? part.Location : 0;
		var places = effect.Locations[loc];
		var offset = new Vector3( part.RelativeOffset.X, part.RelativeOffset.Y, part.RelativeOffset.Z );
		var orientation = Rotation.From( -part.RelativeOrientation.Y.RadianToDegree(), part.RelativeOrientation.X.RadianToDegree(), 0 );

		for ( var p = 0; p < places.Count; p++ )
		{
			for ( var c = 0; c < compiled.Length; c++ )
			{
				var key = (effect, eventIndex, partIndex, p, c);
				if ( !_contrailsByKey.TryGetValue( key, out var instance ) )
				{
					if ( _contrails.Count >= MaxContrails )
						continue;
					var sys = compiled[c].Contrail;
					instance = new ContrailInstance
					{
						Definition = compiled[c],
						Effect = effect,
						Random = _random.Next(),
						Correlation1 = _random.Next(),
						Correlation2 = _random.Next(),
						RandomUOffset = sys.RandomUOffset ? _random.Next() : 0,
						RandomVOffset = sys.RandomVOffset ? _random.Next() : 0,
					};
					if ( effect.Root.IsValid() && EffectControls.Find( effect.Root, TracerOrigin ) is { } marker )
					{
						instance.LastEmitterPos = marker.LocalPosition;
						instance.HasLastEmitterPos = true;
					}
					_contrailsByKey[key] = instance;
					_contrails.Add( instance );
				}

				instance.Place = places[p];
				instance.Offset = offset;
				instance.Orientation = orientation;
				instance.LastTick = _ticks;
				instance.Age = age;
				instance.A = effect.A;
				instance.B = effect.B;

				// For instantaneous hitscan trails (Beam Rifle, Sniper Rifle, Carbine) whose endpoint is already
				// downrange on frame 0, emit the [muzzle -> hit] span immediately so it renders on frame 0 and
				// cannot be dropped by a tick-clock race before StepContrails runs.
				if ( instance.Points.Count == 0 && instance.HasLastEmitterPos )
				{
					var (curOrigin, curRot) = instance.Place.Frame;
					curOrigin += curRot * instance.Offset;
					if ( (curOrigin - instance.LastEmitterPos).LengthSquared > 1e-4f )
						EmitContrailSpan( instance, curOrigin, Tick );
				}
			}
		}
	}

	void EmitContrailSpan( ContrailInstance instance, Vector3 origin, float dt )
	{
		var sys = instance.Definition.Contrail;
		var v = _contrailInputs;
		Array.Clear( v );
		v[(int)ContrailInput.GameTime] = _gameTime;
		v[(int)ContrailInput.ContrailAge] = instance.Age;
		v[(int)ContrailInput.ContrailRandom] = instance.Random;
		v[(int)ContrailInput.ContrailCorrelation1] = instance.Correlation1;
		v[(int)ContrailInput.ContrailCorrelation2] = instance.Correlation2;
		v[(int)ContrailInput.ContrailLod] = 1;
		v[(int)ContrailInput.EffectAScale] = instance.A;
		v[(int)ContrailInput.EffectBScale] = instance.B;

		var prev = instance.HasLastEmitterPos ? instance.LastEmitterPos : origin;
		var delta = origin - prev;
		var dist = delta.Length;
		instance.Speed = dt > 0 ? dist / dt : 0;
		instance.LastEmitterPos = origin;
		instance.HasLastEmitterPos = true;

		// Skip stacking coincident zero-length points once a hitscan trail has already emitted its span.
		if ( instance.Points.Count >= 2 && dist < 1e-4f )
			return;

		v[(int)ContrailInput.ProfileAge] = 0;
		v[(int)ContrailInput.ContrailSpeed] = instance.Speed;

		var rate = MathF.Max( sys.EmissionRate.Evaluate( v, 30f ), 0 );
		var lifespan = MathF.Max( sys.ProfileLifespan.Evaluate( v, 0.5f ), Tick );

		instance.EmitAccumulator += rate * dt;
		var due = (int)MathF.Floor( instance.EmitAccumulator );
		instance.EmitAccumulator -= due;
		var spawn = Math.Min( due, 8 );

		if ( spawn == 0 && instance.Points.Count == 0 && rate > 0 )
			spawn = 1;

		var baseDist = instance.TotalDistance;
		var anchor = instance.Points.Count == 0 && dist > 1e-4f && spawn > 0;

		void AddPoint( Vector3 pos, float cumDist )
		{
			var rand = _random.Next();
			v[(int)ContrailInput.ProfileRandom] = rand;
			var initRot = sys.ProfileRotation.Evaluate( v, 0 ) * MathF.PI * 2;
			instance.Points.Insert( 0, new ContrailPoint
			{
				Position = pos,
				Previous = pos,
				Velocity = Vector3.Zero,
				CumulativeLength = cumDist,
				Age = 0,
				InvLifespan = 1f / lifespan,
				Rotation = initRot,
				Random = rand,
				C1 = _random.Next(),
				C2 = _random.Next(),
				C3 = _random.Next(),
				C4 = _random.Next(),
			} );
		}

		// Collect fractions along [prev -> origin], inserting explicit origin-fade split profiles at
		// OriginFadeCutoff and OriginFadeCutoff + OriginFadeRange (matching Halo 3 contrails.cpp:908-920)
		// so sparse trails (Beam Rifle, Sniper Rifle) fade in cleanly right past the muzzle.
		var fracs = new List<float>( spawn + 4 );
		if ( anchor ) fracs.Add( 0f );
		for ( var s = 0; s < spawn; s++ )
			fracs.Add( (s + 1) / (float)spawn );

		if ( sys.OriginFade && dist > 1e-4f )
		{
			var endDist = baseDist + dist;
			var c0 = sys.OriginFadeCutoff;
			var c1 = sys.OriginFadeCutoff + MathF.Max( sys.OriginFadeRange, 0 );
			if ( c0 > baseDist && c0 < endDist ) fracs.Add( (c0 - baseDist) / dist );
			if ( c1 > baseDist && c1 < endDist && c1 > c0 + 1e-4f ) fracs.Add( (c1 - baseDist) / dist );
			fracs.Sort();
		}

		var lastFrac = -1f;
		foreach ( var frac in fracs )
		{
			if ( frac - lastFrac < 1e-4f ) continue;
			lastFrac = frac;
			AddPoint( prev + delta * frac, baseDist + dist * frac );
		}

		instance.TotalDistance = baseDist + dist;
		if ( instance.Points.Count > MaxContrailPoints )
			instance.Points.RemoveRange( MaxContrailPoints, instance.Points.Count - MaxContrailPoints );
	}

	void PruneBeams()
	{
		for ( var i = _beams.Count - 1; i >= 0; i-- )
		{
			var instance = _beams[i];
			if ( instance.Effect.Done || !instance.Place.Valid || _ticks - instance.LastTick > 30 )
			{
				_beams.RemoveAt( i );
				foreach ( var key in _beamsByKey.Where( kv => kv.Value == instance ).Select( kv => kv.Key ).ToList() )
					_beamsByKey.Remove( key );
			}
		}
	}

	void StepContrails( float dt )
	{
		var v = _contrailInputs;
		for ( var i = _contrails.Count - 1; i >= 0; i-- )
		{
			var instance = _contrails[i];
			var sys = instance.Definition.Contrail;
			var emitting = instance.LastTick >= _ticks - 1 && instance.Place.Valid && !instance.Effect.Done && !instance.Effect.Dormant;

			// Advance existing trail points.
			Array.Clear( v );
			v[(int)ContrailInput.GameTime] = _gameTime;
			v[(int)ContrailInput.ContrailAge] = instance.Age;
			v[(int)ContrailInput.ContrailRandom] = instance.Random;
			v[(int)ContrailInput.ContrailCorrelation1] = instance.Correlation1;
			v[(int)ContrailInput.ContrailCorrelation2] = instance.Correlation2;
			v[(int)ContrailInput.ContrailSpeed] = instance.Speed;
			v[(int)ContrailInput.ContrailLod] = 1;
			v[(int)ContrailInput.EffectAScale] = instance.A;
			v[(int)ContrailInput.EffectBScale] = instance.B;

			for ( var p = instance.Points.Count - 1; p >= 0; p-- )
			{
				var pt = instance.Points[p];
				pt.Previous = pt.Position;
				pt.Age += dt * pt.InvLifespan;
				if ( pt.Age >= 1 )
				{
					instance.Points.RemoveAt( p );
					continue;
				}

				v[(int)ContrailInput.ProfileAge] = pt.Age;
				v[(int)ContrailInput.ProfileRandom] = pt.Random;
				v[(int)ContrailInput.ProfileCorrelation1] = pt.C1;
				v[(int)ContrailInput.ProfileCorrelation2] = pt.C2;
				v[(int)ContrailInput.ProfileCorrelation3] = pt.C3;
				v[(int)ContrailInput.ProfileCorrelation4] = pt.C4;

				if ( !sys.ProfileSelfAcceleration.IsEmpty )
				{
					var accelT = Math.Clamp( sys.ProfileSelfAcceleration.Evaluate( v, 0 ), 0, 1 );
					var accel = System.Numerics.Vector3.Lerp( sys.SelfAccelerationStart, sys.SelfAccelerationEnd, accelT );
					pt.Velocity += new Vector3( accel.X, accel.Y, accel.Z ) * dt;
				}

				pt.Position += pt.Velocity * dt;
				pt.Rotation += sys.ProfileRotationRate.Evaluate( v, 0 ) * dt * MathF.PI * 2;
				instance.Points[p] = pt;
			}

			// Emit new trail points at the emitter's current position.
			if ( emitting )
			{
				var (origin, rotation) = instance.Place.Frame;
				origin += rotation * instance.Offset;
				EmitContrailSpan( instance, origin, dt );
			}
			else if ( instance.Points.Count == 0 && (instance.Effect.Done || _ticks - instance.LastTick > 30) )
			{
				_contrails.RemoveAt( i );
				foreach ( var key in _contrailsByKey.Where( kv => kv.Value == instance ).Select( kv => kv.Key ).ToList() )
					_contrailsByKey.Remove( key );
			}
		}
	}

	void SnapshotBeam( BeamInstance instance, RibbonFrame frame )
	{
		var beam = instance.Definition.Beam;
		var material = instance.Definition.Material;
		if ( material is null || !material.IsValid() )
			return;

		var v = _beamInputs;
		Array.Clear( v );
		v[(int)BeamInput.GameTime] = _gameTime;
		v[(int)BeamInput.BeamAge] = instance.Age;
		v[(int)BeamInput.BeamRandom] = instance.Random;
		v[(int)BeamInput.BeamCorrelation1] = instance.Correlation1;
		v[(int)BeamInput.BeamCorrelation2] = instance.Correlation2;
		v[(int)BeamInput.BeamLod] = 1;
		v[(int)BeamInput.EffectAScale] = instance.Effect.A;
		v[(int)BeamInput.EffectBScale] = instance.Effect.B;

		var (origin, rotation) = instance.Place.Frame;
		origin += rotation * instance.Offset;
		rotation *= instance.Orientation;

		Vector3 axis;
		float length;
		if ( instance.SecondaryPlace is { Valid: true } target && (target.Frame.Position - origin).LengthSquared > 1e-6f )
		{
			var span = target.Frame.Position - origin;
			length = span.Length;
			axis = span / length;
			rotation = Rotation.LookAt( axis, MathF.Abs( axis.z ) < 0.99f ? Vector3.Up : Vector3.Forward );
		}
		else
		{
			axis = rotation.Forward;
			length = MathF.Max( beam.Length.Evaluate( v, 1f ), 0 );
		}

		if ( length <= 1e-4f )
			return;

		v[(int)BeamInput.BeamLength] = length;
		var offset = beam.Offset.Evaluate( v, 0 );
		var density = MathF.Max( beam.ProfileDensity.Evaluate( v, 2f ), 0.1f );
		var maxProfiles = beam.MaxProfileCount > 1 ? Math.Min( beam.MaxProfileCount, MaxBeamProfiles ) : MaxBeamProfiles;
		var count = Math.Clamp( (int)MathF.Ceiling( length * density ) + 1, 2, maxProfiles );
		var spacing = length / (count - 1);

		var uTile = beam.UvTiling.X != 0 ? beam.UvTiling.X : 1f / length;
		var uScroll = _gameTime * beam.UvScrolling.X;
		var vTile = beam.UvTiling.Y != 0 ? beam.UvTiling.Y : 1f;
		var vScroll = _gameTime * beam.UvScrolling.Y;

		EnsureNodes( frame, frame.NodeCount + count );
		var start = frame.NodeCount;
		var n = start;
		var mins = new Vector3( float.MaxValue );
		var maxs = new Vector3( float.MinValue );
		var maxThick = 0f;

		for ( var i = 0; i < count; i++ )
		{
			var dist = i * spacing;
			var t = i / (float)(count - 1);
			v[(int)BeamInput.ProfilePosition] = t;
			v[(int)BeamInput.ProfileUncappedPosition] = dist;

			var thickness = MathF.Max( beam.ProfileThickness.Evaluate( v, 0.1f ), 0 );
			var color = beam.ProfileColor.EvaluateColor( v );
			var intensity = MathF.Max( beam.ProfileIntensity.Evaluate( v, 1f ), 0 );
			var alpha = Math.Clamp( beam.ProfileAlpha.Evaluate( v, 1f ), 0, 1 );
			alpha *= OriginFade( dist, beam.OriginFadeCutoff, beam.OriginFadeRange );

			var worldPos = origin + axis * (offset + dist);
			if ( !beam.ProfileOffset.IsEmpty )
			{
				var offT = Math.Clamp( beam.ProfileOffset.Evaluate( v, 0 ), 0, 1 );
				var localOff = System.Numerics.Vector2.Lerp( beam.ProfileOffsetStart, beam.ProfileOffsetEnd, offT );
				worldPos += rotation.Right * localOff.X + rotation.Up * localOff.Y;
			}

			var posSbox = worldPos * Units;
			var thickSbox = thickness * Units;
			frame.Nodes[n++] = new RibbonNode
			{
				Position = posSbox,
				Axis = axis,
				Thickness = thickSbox,
				Rotation = beam.ProfileRotation.Evaluate( v, 0 ) * MathF.PI * 2,
				Color = new Vector4( color.X * intensity, color.Y * intensity, color.Z * intensity, alpha ),
				BlackPoint = Math.Clamp( beam.ProfileBlackPoint.Evaluate( v, 0 ), 0, 1 ),
				PaletteRow = Math.Clamp( beam.ProfilePalette.Evaluate( v, 0 ), 0, 1 ),
				U = dist * uTile + uScroll,
			};

			mins = mins.ComponentMin( posSbox );
			maxs = maxs.ComponentMax( posSbox );
			maxThick = MathF.Max( maxThick, thickSbox );
		}

		frame.NodeCount = n;
		if ( n - start < 2 || maxThick <= 0 )
			return;

		var pad = MathF.Max( maxThick, Units * 0.25f );
		AddStrip( frame, new RibbonStrip
		{
			Material = material,
			Shape = beam.ProfileShape,
			NGonSides = beam.NGonSides,
			VTile = vTile,
			VScroll = vScroll,
			EdgeFadeRange = beam.EdgeFadeRange,
			EdgeFadeCutoff = beam.EdgeFadeCutoff,
			Start = start,
			Count = n - start,
			Bounds = new BBox( mins - pad, maxs + pad ),
		} );
	}

	void SnapshotContrail( ContrailInstance instance, float fraction, RibbonFrame frame )
	{
		var sys = instance.Definition.Contrail;
		var material = instance.Definition.Material;
		if ( material is null || !material.IsValid() )
			return;

		var count = instance.Points.Count;
		if ( count < 2 )
			return;

		var v = _contrailInputs;
		Array.Clear( v );
		v[(int)ContrailInput.GameTime] = _gameTime;
		v[(int)ContrailInput.ContrailAge] = instance.Age;
		v[(int)ContrailInput.ContrailRandom] = instance.Random;
		v[(int)ContrailInput.ContrailCorrelation1] = instance.Correlation1;
		v[(int)ContrailInput.ContrailCorrelation2] = instance.Correlation2;
		v[(int)ContrailInput.ContrailSpeed] = instance.Speed;
		v[(int)ContrailInput.ContrailLod] = 1;
		v[(int)ContrailInput.EffectAScale] = instance.A;
		v[(int)ContrailInput.EffectBScale] = instance.B;

		var uTile = sys.UvTiling.X != 0 ? sys.UvTiling.X : 1f;
		var uScroll = _gameTime * sys.UvScrolling.X + instance.RandomUOffset;
		var vTile = sys.UvTiling.Y != 0 ? sys.UvTiling.Y : 1f;
		var vScroll = _gameTime * sys.UvScrolling.Y + instance.RandomVOffset;

		EnsureNodes( frame, frame.NodeCount + count );
		var start = frame.NodeCount;
		var n = start;
		var mins = new Vector3( float.MaxValue );
		var maxs = new Vector3( float.MinValue );
		var maxThick = 0f;
		var cumulative = 0f;
		Vector3 prevWorld = default;

		for ( var i = 0; i < count; i++ )
		{
			var pt = instance.Points[i];
			var worldPos = pt.Previous + (pt.Position - pt.Previous) * fraction;
			if ( i > 0 )
				cumulative += (worldPos - prevWorld).Length;
			prevWorld = worldPos;

			var age = Math.Clamp( pt.Age - (1 - fraction) * Tick * pt.InvLifespan, 0, 1 );
			v[(int)ContrailInput.ProfileAge] = age;
			v[(int)ContrailInput.ProfileRandom] = pt.Random;
			v[(int)ContrailInput.ProfileCorrelation1] = pt.C1;
			v[(int)ContrailInput.ProfileCorrelation2] = pt.C2;
			v[(int)ContrailInput.ProfileCorrelation3] = pt.C3;
			v[(int)ContrailInput.ProfileCorrelation4] = pt.C4;

			var size = MathF.Max( sys.ProfileSize.Evaluate( v, 0.1f ), 0 );
			var color = sys.ProfileColor.EvaluateColor( v );
			var intensity = MathF.Max( sys.ProfileIntensity.Evaluate( v, 1f ), 0 );
			var alpha = Math.Clamp( sys.ProfileAlpha.Evaluate( v, 1f ) * sys.ProfileSecondaryAlpha.Evaluate( v, 1f ), 0, 1 );
			if ( sys.OpacityFromScaleA )
				alpha *= Math.Clamp( instance.A, 0, 1 );
			if ( sys.OriginFade )
				alpha *= OriginFade( pt.CumulativeLength, sys.OriginFadeCutoff, sys.OriginFadeRange );

			var posSbox = worldPos * Units;
			var thickSbox = size * Units;
			frame.Nodes[n++] = new RibbonNode
			{
				Position = posSbox,
				Axis = Vector3.Forward,
				Thickness = thickSbox,
				Rotation = pt.Rotation,
				Color = new Vector4( color.X * intensity, color.Y * intensity, color.Z * intensity, alpha ),
				BlackPoint = Math.Clamp( sys.ProfileBlackPoint.Evaluate( v, 0 ), 0, 1 ),
				PaletteRow = Math.Clamp( sys.ProfilePalette.Evaluate( v, 0 ), 0, 1 ),
				U = pt.CumulativeLength * uTile + uScroll,
			};

			mins = mins.ComponentMin( posSbox );
			maxs = maxs.ComponentMax( posSbox );
			maxThick = MathF.Max( maxThick, thickSbox );
		}

		frame.NodeCount = n;
		if ( n - start < 2 || maxThick <= 0 )
			return;

		var pad = MathF.Max( maxThick, Units * 0.25f );
		AddStrip( frame, new RibbonStrip
		{
			Material = material,
			Shape = sys.ProfileShape,
			NGonSides = sys.NGonSides,
			VTile = vTile,
			VScroll = vScroll,
			EdgeFadeRange = sys.EdgeFade ? sys.EdgeFadeRange : 0f,
			EdgeFadeCutoff = sys.EdgeFade ? sys.EdgeFadeCutoff : 0f,
			Start = start,
			Count = n - start,
			Bounds = new BBox( mins - pad, maxs + pad ),
		} );
	}

	static float OriginFade( float distance, float cutoff, float range )
	{
		if ( cutoff <= 0 && range <= 0 )
			return 1;
		if ( distance <= cutoff )
			return 0;
		return range > 0 ? Math.Clamp( (distance - cutoff) / range, 0, 1 ) : 1;
	}

	static void EnsureNodes( RibbonFrame frame, int count )
	{
		if ( frame.Nodes.Length < count )
			Array.Resize( ref frame.Nodes, Math.Max( count, frame.Nodes.Length * 2 ) );
	}

	static void AddStrip( RibbonFrame frame, in RibbonStrip strip )
	{
		if ( frame.StripCount == frame.Strips.Length )
			Array.Resize( ref frame.Strips, frame.StripCount * 2 );
		frame.Strips[frame.StripCount++] = strip;
	}

	void RenderRibbon( int index )
	{
		try
		{
			lock ( _ribbonLock )
			{
				var frame = _ribbonDrawing;
				if ( index < frame.StripCount )
					DrawStrip( frame, frame.Strips[index] );
			}
		}
		catch ( Exception e )
		{
			MccMount.Find<Halo3Mount>( "halo3" )?.Logger.Warning( $"Couldn't draw Halo 3 beam/contrail: {e.Message}" );
		}
	}

	static void DrawStrip( RibbonFrame frame, in RibbonStrip strip )
	{
		var material = strip.Material;
		if ( material is null || !material.IsValid() || strip.Count < 2 )
			return;

		var camera = Graphics.CameraPosition;
		var vertices = _ribbonVertices ??= new Vertex[MaxQuadsPerDraw * 4];
		var indices = QuadIndices.Shared;
		var quads = 0;

		var end = strip.Start + strip.Count - 1;
		var v0 = strip.VScroll;
		var v1 = strip.VTile + strip.VScroll;

		for ( var i = strip.Start; i < end; i++ )
		{
			ref var a = ref frame.Nodes[i];
			ref var b = ref frame.Nodes[i + 1];
			var seg = b.Position - a.Position;
			if ( seg.LengthSquared < 1e-6f )
				continue;

			var dir = seg.Normal;
			var halfA = a.Thickness * 0.5f;
			var halfB = b.Thickness * 0.5f;
			if ( halfA <= 0 && halfB <= 0 )
				continue;

			if ( strip.Shape == BeamProfileShape.Cross )
			{
				var basis = BasisPerpendicular( dir, a.Rotation );
				EmitRibbonQuad( vertices, indices, ref quads, material, a, b, basis.Right * halfA, basis.Right * halfB, v0, v1, 1f );
				EmitRibbonQuad( vertices, indices, ref quads, material, a, b, basis.Up * halfA, basis.Up * halfB, v0, v1, 1f );
			}
			else if ( strip.Shape == BeamProfileShape.NGon )
			{
				var sides = Math.Clamp( strip.NGonSides, 3, 12 );
				var basis = BasisPerpendicular( dir, a.Rotation );
				var step = MathF.PI * 2 / sides;
				for ( var s = 0; s < sides; s++ )
				{
					var (s0, c0) = MathF.SinCos( s * step );
					var (s1, c1) = MathF.SinCos( (s + 1) * step );
					var r0 = basis.Right * c0 + basis.Up * s0;
					var r1 = basis.Right * c1 + basis.Up * s1;
					var sv0 = v0 + (v1 - v0) * (s / (float)sides);
					var sv1 = v0 + (v1 - v0) * ((s + 1) / (float)sides);
					EmitArbitraryQuad( vertices, indices, ref quads, material,
						a.Position + r0 * halfA, b.Position + r0 * halfB, b.Position + r1 * halfB, a.Position + r1 * halfA,
						a, b, sv0, sv1 );
				}
			}
			else
			{
				// AlignedRibbon: camera-facing ribbon strip along the segment.
				var toMid = (a.Position + b.Position) * 0.5f - camera;
				var side = dir.Cross( toMid );
				if ( side.LengthSquared < 1e-6f )
					side = dir.Cross( MathF.Abs( dir.z ) < 0.99f ? Vector3.Up : Vector3.Forward );
				side = side.Normal;

				var edgeAlpha = RibbonEdgeFade( dir, toMid, strip.EdgeFadeCutoff, strip.EdgeFadeRange );
				if ( edgeAlpha <= 0 )
					continue;

				EmitRibbonQuad( vertices, indices, ref quads, material, a, b, side * halfA, side * halfB, v0, v1, edgeAlpha );
			}
		}

		Flush( vertices, indices, ref quads, material );
	}

	static (Vector3 Right, Vector3 Up) BasisPerpendicular( Vector3 dir, float roll )
	{
		var reference = MathF.Abs( dir.z ) < 0.99f ? Vector3.Up : Vector3.Forward;
		var r = dir.Cross( reference ).Normal;
		var u = r.Cross( dir ).Normal;
		if ( roll != 0 )
		{
			var (s, c) = MathF.SinCos( roll );
			return (r * c + u * s, u * c - r * s);
		}
		return (r, u);
	}

	static float RibbonEdgeFade( Vector3 dir, Vector3 toMid, float cutoffDeg, float rangeDeg )
	{
		if ( cutoffDeg <= 0 && rangeDeg <= 0 )
			return 1;
		var len = toMid.Length;
		if ( len < 1e-6f )
			return 1;
		var sinAngle = Math.Clamp( dir.Cross( toMid / len ).Length, 0, 1 );
		var deg = MathF.Asin( sinAngle ) * (180f / MathF.PI);
		if ( deg <= cutoffDeg )
			return 0;
		return rangeDeg > 0 ? Math.Clamp( (deg - cutoffDeg) / rangeDeg, 0, 1 ) : 1;
	}

	static void EmitRibbonQuad( Vertex[] vertices, ushort[] indices, ref int quads, Material material,
		in RibbonNode a, in RibbonNode b, Vector3 offsetA, Vector3 offsetB, float v0, float v1, float alphaScale )
	{
		var colorA = a.Color;
		var colorB = b.Color;
		colorA.w *= alphaScale;
		colorB.w *= alphaScale;
		if ( colorA.w <= 0 && colorB.w <= 0 )
			return;

		EmitArbitraryQuad( vertices, indices, ref quads, material,
			a.Position - offsetA, b.Position - offsetB, b.Position + offsetB, a.Position + offsetA,
			a with { Color = colorA }, b with { Color = colorB }, v0, v1 );
	}

	static void EmitArbitraryQuad( Vertex[] vertices, ushort[] indices, ref int quads, Material material,
		Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, in RibbonNode a, in RibbonNode b, float v0, float v1 )
	{
		if ( quads == MaxQuadsPerDraw )
			Flush( vertices, indices, ref quads, material );

		var at = quads * 4;
		vertices[at] = RibbonVertex( p0, a.U, v0, 0, 0, a );
		vertices[at + 1] = RibbonVertex( p1, b.U, v0, 1, 0, b );
		vertices[at + 2] = RibbonVertex( p2, b.U, v1, 1, 1, b );
		vertices[at + 3] = RibbonVertex( p3, a.U, v1, 0, 1, a );
		quads++;
	}

	static Vertex RibbonVertex( Vector3 pos, float u, float v, float bu, float bv, in RibbonNode node ) => new()
	{
		Position = pos,
		Color = Color32.White,
		TexCoord0 = new Vector4( u, v, u, v ),
		TexCoord1 = node.Color,
		Normal = new Vector3( bu, bv, 0 ),
		Tangent = new Vector4( node.BlackPoint, node.PaletteRow, 0, 0 ),
	};

	static CompiledBeam[] GetBeams( TagEntry tag )
	{
		if ( !BeamTag.IsBeam( tag ) || string.IsNullOrEmpty( tag.Path ) )
			return null;

		var key = (tag.Cache.FilePath, tag.Path);
		lock ( BeamCache )
		{
			if ( BeamCache.TryGetValue( key, out var cached ) )
				return cached;
		}

		var list = new List<CompiledBeam>();
		try
		{
			foreach ( var beam in new BeamTag( tag ).Beams )
			{
				var material = CreateRibbonMaterial( $"halo3 beam {tag.Path} {beam.Name}", tag.Cache,
					beam.Option( "blend_mode" ), beam.Option( "albedo" ), beam.Option( "black_point" ), beam.Option( "fog" ),
					beam.BaseMap, beam.BaseMapIndex, beam.Palette, beam.PaletteIndex, beam.AlphaMap, beam.AlphaMapIndex );
				if ( material is not null )
					list.Add( new CompiledBeam { Beam = beam, Material = material } );
			}
		}
		catch ( Exception e )
		{
			MccMount.Find<Halo3Mount>( "halo3" )?.Logger.Warning( e, $"Couldn't read Halo 3 beam {tag.Path}: {e.Message}" );
		}

		var result = list.ToArray();
		lock ( BeamCache )
			BeamCache[key] = result;
		return result;
	}

	static CompiledContrail[] GetContrails( TagEntry tag )
	{
		if ( !ContrailTag.IsContrail( tag ) || string.IsNullOrEmpty( tag.Path ) )
			return null;

		var key = (tag.Cache.FilePath, tag.Path);
		lock ( ContrailCache )
		{
			if ( ContrailCache.TryGetValue( key, out var cached ) )
				return cached;
		}

		var list = new List<CompiledContrail>();
		try
		{
			foreach ( var contrail in new ContrailTag( tag ).Contrails )
			{
				var material = CreateRibbonMaterial( $"halo3 contrail {tag.Path} {contrail.Name}", tag.Cache,
					contrail.Option( "blend_mode" ), contrail.Option( "albedo" ), contrail.Option( "black_point" ), contrail.Option( "fog" ),
					contrail.BaseMap, contrail.BaseMapIndex, contrail.Palette, contrail.PaletteIndex, contrail.AlphaMap, contrail.AlphaMapIndex );
				if ( material is not null )
					list.Add( new CompiledContrail { Contrail = contrail, Material = material } );
			}
		}
		catch ( Exception e )
		{
			MccMount.Find<Halo3Mount>( "halo3" )?.Logger.Warning( e, $"Couldn't read Halo 3 contrail {tag.Path}: {e.Message}" );
		}

		var result = list.ToArray();
		lock ( ContrailCache )
			ContrailCache[key] = result;
		return result;
	}

	static Material CreateRibbonMaterial( string name, CacheFile cache, string blendOption, string albedoOption, string blackPointOption, string fogOption,
		TagEntry baseMap, int baseMapIndex, TagEntry palette, int paletteIndex, TagEntry alphaMap, int alphaMapIndex )
	{
		var blend = Array.IndexOf( RibbonBlendModes, blendOption ?? "additive" );
		var material = Material.Create( name, Halo3ParticleLibrary.ShaderPath, anonymous: true ).AsTranslucent();
		if ( material is null )
			return null;

		material.SetFeature( "F_BLEND_MODE", blend < 0 ? 1 : blend );
		material.Set( "g_flAlbedoMode", (float)RibbonAlbedoMode( albedoOption ) );
		material.Set( "g_flBlackPoint", blackPointOption == "on" ? 1f : 0f );
		material.Set( "g_flExposureStops", Halo3Materials.CameraExposure( cache ) );
		material.Set( "g_flAltExposure", 1f );

		var fog = fogOption == "on";
		material.Set( "g_flFog", fog ? 1f : 0f );
		if ( fog && Halo3Materials.Atmosphere( cache ) is { } atmosphere )
			atmosphere.Apply( material );

		var baseLoaded = baseMap is not null ? Texture.Load( Halo3Mount.TexturePath( baseMap.Path, Math.Max( 0, baseMapIndex ) ) ) : null;
		if ( baseLoaded is not null && !baseLoaded.IsError )
		{
			material.Set( "g_tBaseMap", baseLoaded );
			material.Set( "g_flBaseMapSrgb", ShaderBitmaps.IsSrgb( baseMap, baseMapIndex ) ? 1f : 0f );
		}
		else
		{
			material.Set( "g_tBaseMap", SolidTextures.White );
			material.Set( "g_flBaseMapSrgb", 0f );
		}

		if ( palette is not null )
		{
			var texture = Texture.Load( Halo3Mount.TexturePath( palette.Path, Math.Max( 0, paletteIndex ) ) );
			if ( texture is not null && !texture.IsError )
			{
				material.Set( "g_tPalette", texture );
				material.Set( "g_flPaletteSrgb", ShaderBitmaps.IsSrgb( palette, paletteIndex ) ? 1f : 0f );
			}
		}

		if ( alphaMap is not null )
		{
			var texture = Texture.Load( Halo3Mount.TexturePath( alphaMap.Path, Math.Max( 0, alphaMapIndex ) ) );
			if ( texture is not null && !texture.IsError )
			{
				material.Set( "g_tAlphaMap", texture );
				material.Set( "g_flAlphaMapSrgb", ShaderBitmaps.IsSrgb( alphaMap, alphaMapIndex ) ? 1f : 0f );
			}
		}

		return material;
	}

	static int RibbonAlbedoMode( string option ) => option switch
	{
		"diffuse_plus_billboard_alpha" => 1,
		"palettized" => 2,
		"palettized_plus_billboard_alpha" => 3,
		"diffuse_plus_sprite_alpha" => 4,
		"palettized_plus_sprite_alpha" or "palettized_plus_alpha" => 5,
		_ => 0,
	};
}
