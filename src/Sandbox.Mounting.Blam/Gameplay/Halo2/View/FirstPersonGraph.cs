using Halo2.Data;
using System;

namespace Halo2.Combat;

// A weapon's first person animation graph from the mount's mount://halo2/anims/<weapon>_fp.json.
// Weapon states play labels; a label names the head of a chain of variants, each with a cumulative weight.
public sealed class FirstPersonGraph {
	sealed class IndexFile {
		public string ShieldMaterial { get; set; }
		public string OvershieldMaterial { get; set; }
		public List<Animation> Animations { get; set; } = new();
		public List<LabelEntry> Labels { get; set; } = new();
		public List<BlendScreen> BlendScreens { get; set; } = new();
		public List<NodeEntry> Nodes { get; set; } = new();
	}

	sealed class NodeEntry {
		public string Name { get; set; }
		public int Parent { get; set; } = -1;
		public string[] Flags { get; set; } = Array.Empty<string>();

		public bool Has( string flag ) => Flags?.Contains( flag ) ?? false;
	}

	sealed class LabelEntry {
		public string WeaponClass { get; set; }
		public string Label { get; set; }
		public string Animation { get; set; }
	}

	public sealed class Animation : AnimationEntry {
		public string Type { get; set; }
		public int LoopFrame { get; set; }
		public string NextAnimation { get; set; }
		public float Weight { get; set; }
		public int BlendScreen { get; set; } = -1;
		public string Resource { get; set; }
		public string[] PlaybackFlags { get; set; } = Array.Empty<string>();

		// A state playing this fades the first person overlays out.
		public bool DisablesOverlays => PlaybackFlags?.Contains( "disable weapon aim/first person" ) ?? false;
	}

	// An aiming grid: its frames step through these angles in radians, a row per pitch and a column per yaw.
	public sealed class BlendScreen {
		public float RightYawPerFrame { get; set; }
		public float LeftYawPerFrame { get; set; }
		public int RightFrames { get; set; }
		public int LeftFrames { get; set; }
		public float DownPitchPerFrame { get; set; }
		public float UpPitchPerFrame { get; set; }
		public int DownFrames { get; set; }
		public int UpFrames { get; set; }
	}

	public string ShieldMaterial { get; private init; }
	public string OvershieldMaterial { get; private init; }

	// The weapon model's root node and the hand it moves to when the weapon is the left hand's, or null.
	// Halo 2 takes the root's parent hand and moves it to the first node flagged as the other hand.
	public (string Gun, string Hand)? OtherHandGun { get; private set; }

	// The nodes flagged as left arm members, which the hands take from the left hand's state while dual wielding.
	public HashSet<string> LeftArmNodes { get; } = new();

	readonly Dictionary<string, Animation> _animations = new();
	readonly Dictionary<string, string> _labels = new();
	readonly Dictionary<string, string> _dualLabels = new();
	readonly List<BlendScreen> _screens = new();
	readonly Dictionary<string, AnimationClip> _clips = new();

	static readonly Dictionary<string, FirstPersonGraph> Cache = new();
	static int _cacheGeneration;

	// The graph next to the mount's "<weapon tag>_fp.vmdl", or null if the mount has none.
	public static FirstPersonGraph For( string weaponPath ) {
		var stem = Combat.HaloEffects.WithoutExtension( weaponPath );
		if ( stem is null ) return null;
		if ( _cacheGeneration != Data.HaloDataStore.Generation ) {
			_cacheGeneration = Data.HaloDataStore.Generation;
			Cache.Clear();
		}
		if ( Cache.TryGetValue( stem, out var cached ) ) return cached;

		var file = Data.HaloDataStore.ReadMount( $"anims/{stem}_fp.json" ) is { Length: > 0 } json ? Json.Deserialize<IndexFile>( json ) : null;
		var graph = file is null ? null : new FirstPersonGraph {
			ShieldMaterial = file.ShieldMaterial,
			OvershieldMaterial = file.OvershieldMaterial,
		};
		if ( graph is not null ) {
			foreach ( var a in file.Animations ) graph._animations.TryAdd( a.Name, a );
			// Single wielded weapons use class "any", dual wielded ones "dual".
			foreach ( var l in file.Labels.Where( x => x.WeaponClass == "any" ) ) graph._labels.TryAdd( l.Label, l.Animation );
			foreach ( var l in file.Labels.Where( x => x.WeaponClass == "dual" ) ) graph._dualLabels.TryAdd( l.Label, l.Animation );
			graph._screens.AddRange( file.BlendScreens );
			graph.OtherHandGun = OtherHand( file.Nodes );
			foreach ( var n in file.Nodes.Where( x => x.Has( "left arm member" ) ) ) graph.LeftArmNodes.Add( n.Name );
		}

		Cache[stem] = graph;
		return graph;
	}

	static (string, string)? OtherHand( List<NodeEntry> nodes ) {
		var gun = nodes.FirstOrDefault( x => x.Has( "secondary model" ) && x.Has( "local root" ) );
		if ( gun is null || gun.Parent < 0 || gun.Parent >= nodes.Count ) return null;
		var parent = nodes[gun.Parent];
		var other = parent.Has( "right hand" ) ? "left hand" : parent.Has( "left hand" ) ? "right hand" : null;
		var hand = other is null ? null : nodes.FirstOrDefault( x => x.Has( other ) );
		return hand is null ? null : (gun.Name, hand.Name);
	}

	// The label's chain head; dual wielded, the "dual" class's, else the single wielded one.
	public Animation Head( string label, bool dual = false ) {
		if ( label is null ) return null;
		if ( dual && _dualLabels.TryGetValue( label, out var dualName ) ) return Find( dualName );
		return _labels.TryGetValue( label, out var name ) ? Find( name ) : null;
	}

	// What a first person state plays for a label: its head, or "idle" when no class has the label, as Halo 2 sets them.
	public Animation Play( string label, bool dual ) => Head( label, dual ) ?? Head( "idle", dual );

	// Every sound its animations play, for preloading.
	public IEnumerable<string> Sounds => _animations.Values.SelectMany( x => x.SoundEvents ).Select( x => x.Sound );

	Animation Find( string name ) => name is not null && _animations.TryGetValue( name, out var a ) ? a : null;

	// Halo rolls once per play when the head's weight is under 1, and takes the first variant whose weight reaches the roll.
	public Animation PickVariant( Animation head ) => PickVariant( head, Find );

	public static Animation PickVariant( Animation head, Func<string, Animation> find ) {
		if ( head is null || head.Weight >= 1 ) return head;
		var roll = Game.Random.Float( 0, 1 );
		for ( var a = head; a is not null; a = find( a.NextAnimation ) )
			if ( a.Weight >= roll ) return a;
		return head;
	}

	public BlendScreen Screen( Animation animation ) => animation is { BlendScreen: >= 0 } a && a.BlendScreen < _screens.Count ? _screens[a.BlendScreen] : null;

	// A label's head animation as frames of node transforms.
	public AnimationClip Clip( string label, bool dual ) => Clip( Head( label, dual ) );

	// An animation's frames of node transforms, or null.
	public AnimationClip Clip( Animation animation ) {
		if ( animation?.Resource is null ) return null;
		if ( _clips.TryGetValue( animation.Name, out var cached ) ) return cached;
		var clip = AnimationClip.Load( animation.Resource );
		_clips[animation.Name] = clip;
		return clip;
	}
}

// One animation's frames from the mount's per-animation JSON, as tracks by node name.
// An overlay lists only what it sets: a missing rotation is identity and a missing position zero.
// A replacement lists only the components it sets, as absolute values.
public sealed class AnimationClip {
	sealed class FileClip {
		public string Type { get; set; }
		public List<FileNode> Nodes { get; set; } = new();
		public List<FileFrame> Frames { get; set; } = new();
		public List<float[]> FrameInfo { get; set; }
		public FilePoseOverlay PoseOverlay { get; set; }
	}

	sealed class FilePoseOverlay {
		public int Type { get; set; }
		public List<float[]> Points { get; set; }
		public List<int> Indices { get; set; }
	}

	// Reach pose-overlay triangulation (extra slot 2) mapping (yaw, pitch) radians to frame weights.
	public sealed class PoseOverlayGrid {
		public int Type { get; init; }
		public (float Yaw, float Pitch)[] Points { get; init; }
		public int[] Indices { get; init; }

		// Finds up to three frames and barycentric weights for (yaw, pitch), clamping to the nearest edge outside the mesh.
		public int Sample( float yaw, float pitch, out int f0, out int f1, out int f2, out float w0, out float w1, out float w2 ) {
			f0 = f1 = f2 = 0;
			w0 = 1f;
			w1 = w2 = 0f;
			if ( Points is not { Length: > 0 } || Indices is not { Length: > 0 } ) return 0;

			if ( Type == 2 ) {
				while ( yaw > MathF.PI ) yaw -= MathF.PI * 2f;
				while ( yaw < -MathF.PI ) yaw += MathF.PI * 2f;
			}

			if ( Type == 0 ) {
				var bestDistSq = float.MaxValue;
				for ( var i = 0; i + 1 < Indices.Length; i += 2 ) {
					var a = Indices[i];
					var b = Indices[i + 1];
					if ( a < 0 || a >= Points.Length || b < 0 || b >= Points.Length ) continue;
					var (ax, ay) = Points[a];
					var (bx, by) = Points[b];
					var dx = bx - ax;
					var dy = by - ay;
					var lenSq = dx * dx + dy * dy;
					var t = lenSq > 1e-8f ? Math.Clamp( ((yaw - ax) * dx + (pitch - ay) * dy) / lenSq, 0f, 1f ) : 0f;
					var px = ax + dx * t - yaw;
					var py = ay + dy * t - pitch;
					var dSq = px * px + py * py;
					if ( dSq < bestDistSq ) {
						bestDistSq = dSq;
						f0 = a; f1 = b;
						w0 = 1f - t; w1 = t;
					}
				}
				return bestDistSq < float.MaxValue ? 2 : 0;
			}

			var bestEdgeDistSq = float.MaxValue;
			int eb0 = 0, eb1 = 0;
			float ew0 = 1f, ew1 = 0f;

			for ( var i = 0; i + 2 < Indices.Length; i += 3 ) {
				var i0 = Indices[i];
				var i1 = Indices[i + 1];
				var i2 = Indices[i + 2];
				if ( i0 < 0 || i0 >= Points.Length || i1 < 0 || i1 >= Points.Length || i2 < 0 || i2 >= Points.Length ) continue;

				var (x0, y0) = Points[i0];
				var (x1, y1) = Points[i1];
				var (x2, y2) = Points[i2];
				var v0x = x1 - x0; var v0y = y1 - y0;
				var v1x = x2 - x0; var v1y = y2 - y0;
				var denom = v0x * v1y - v1x * v0y;
				if ( MathF.Abs( denom ) > 1e-8f ) {
					var vx = yaw - x0; var vy = pitch - y0;
					var b1 = (vx * v1y - v1x * vy) / denom;
					var b2 = (v0x * vy - vx * v0y) / denom;
					var b0 = 1f - b1 - b2;
					if ( b0 >= -1e-4f && b1 >= -1e-4f && b2 >= -1e-4f ) {
						b0 = MathF.Max( 0f, b0 );
						b1 = MathF.Max( 0f, b1 );
						b2 = MathF.Max( 0f, b2 );
						var inv = 1f / MathF.Max( 1e-6f, b0 + b1 + b2 );
						f0 = i0; f1 = i1; f2 = i2;
						w0 = b0 * inv; w1 = b1 * inv; w2 = b2 * inv;
						return 3;
					}
				}

				CheckEdge( yaw, pitch, i0, x0, y0, i1, x1, y1, ref bestEdgeDistSq, ref eb0, ref eb1, ref ew0, ref ew1 );
				CheckEdge( yaw, pitch, i1, x1, y1, i2, x2, y2, ref bestEdgeDistSq, ref eb0, ref eb1, ref ew0, ref ew1 );
				CheckEdge( yaw, pitch, i2, x2, y2, i0, x0, y0, ref bestEdgeDistSq, ref eb0, ref eb1, ref ew0, ref ew1 );
			}

			if ( bestEdgeDistSq < float.MaxValue ) {
				f0 = eb0; f1 = eb1; f2 = 0;
				w0 = ew0; w1 = ew1; w2 = 0f;
				return 2;
			}
			return 0;
		}

		static void CheckEdge( float x, float y, int a, float ax, float ay, int b, float bx, float by,
			ref float bestDistSq, ref int ba, ref int bb, ref float wa, ref float wb ) {
			var dx = bx - ax;
			var dy = by - ay;
			var lenSq = dx * dx + dy * dy;
			var t = lenSq > 1e-8f ? Math.Clamp( ((x - ax) * dx + (y - ay) * dy) / lenSq, 0f, 1f ) : 0f;
			var px = ax + dx * t - x;
			var py = ay + dy * t - y;
			var dSq = px * px + py * py;
			if ( dSq < bestDistSq ) {
				bestDistSq = dSq;
				ba = a; bb = b;
				wa = 1f - t; wb = t;
			}
		}
	}

	sealed class FileNode {
		public string Name { get; set; }
	}

	sealed class FileFrame {
		public List<FileKey> Nodes { get; set; } = new();
	}

	sealed class FileKey {
		public int Node { get; set; }
		public float[] Rotation { get; set; }
		public float[] Position { get; set; }
		public float? Scale { get; set; }
	}

	// A replacement leaves the components it doesn't set null.
	public sealed class Track {
		public Rotation[] Rotation;
		public Vector3[] Position;
		public float[] Scale;
	}

	public int FrameCount { get; private init; }
	public bool Replacement { get; private init; }
	public bool Overlay { get; private init; }

	// The root motion of each frame: movement in the object's axes and turn in radians, left positive; empty without.
	public (Vector3 Move, float Yaw)[] Motion { get; private init; } = Array.Empty<(Vector3, float)>();
	public PoseOverlayGrid PoseOverlay { get; private init; }
	public Dictionary<string, Track> Tracks { get; } = new( StringComparer.OrdinalIgnoreCase );

	// resource is the mount path the graph's index gives.
	public static AnimationClip Load( string resource, string mountIdent = null, Func<string, string> readMount = null ) {
		var ident = mountIdent ?? Data.HaloMountCheck.Ident;
		var prefix = $"mount://{ident}/";
		var path = resource.StartsWith( prefix ) ? resource[prefix.Length..] : resource;
		var json = (readMount ?? Data.HaloDataStore.ReadMount)( path );
		if ( string.IsNullOrEmpty( json ) ) return null;

		var file = Json.Deserialize<FileClip>( json );
		if ( file is null || file.Frames.Count == 0 ) return null;

		PoseOverlayGrid poseOverlay = null;
		if ( file.PoseOverlay is { Points.Count: > 0, Indices.Count: > 0 } po ) {
			var pts = new (float Yaw, float Pitch)[po.Points.Count];
			for ( var i = 0; i < pts.Length; i++ )
				pts[i] = po.Points[i] is { Length: >= 2 } p ? (p[0], p[1]) : default;
			poseOverlay = new PoseOverlayGrid { Type = po.Type, Points = pts, Indices = po.Indices.ToArray() };
		}

		var frames = file.Frames.Count;
		var clip = new AnimationClip {
			FrameCount = frames,
			Replacement = file.Type == "replacement",
			Overlay = file.Type == "overlay",
			Motion = file.FrameInfo?.Select( x => x is { Length: 4 } m ? (new Vector3( m[0], m[1], m[2] ), m[3]) : default ).ToArray() ?? Array.Empty<(Vector3, float)>(),
			PoseOverlay = poseOverlay,
		};
		for ( var f = 0; f < frames; f++ ) {
			foreach ( var k in file.Frames[f].Nodes ) {
				if ( k.Node < 0 || k.Node >= file.Nodes.Count ) continue;
				var name = file.Nodes[k.Node].Name;
				if ( !clip.Tracks.TryGetValue( name, out var track ) ) {
					track = clip.Replacement ? new Track {
						Rotation = k.Rotation is not null ? new Rotation[frames] : null,
						Position = k.Position is not null ? new Vector3[frames] : null,
						Scale = k.Scale is not null ? new float[frames] : null,
					} : new Track { Rotation = new Rotation[frames], Position = new Vector3[frames] };
					if ( !clip.Replacement ) Array.Fill( track.Rotation, Rotation.Identity );
					clip.Tracks[name] = track;
				}
				if ( track.Rotation is not null && k.Rotation is { Length: 4 } r ) track.Rotation[f] = new Rotation( r[0], r[1], r[2], r[3] );
				if ( track.Position is not null && k.Position is { Length: 3 } p ) track.Position[f] = new Vector3( p[0], p[1], p[2] );
				if ( track.Scale is not null && k.Scale is { } s ) track.Scale[f] = s;
			}
		}
		return clip;
	}

	// A replacement's node at a frame blended toward the next: the components it sets replace the pose's.
	public Transform Replace( Transform local, string node, int frame, int next, float t ) {
		if ( !Tracks.TryGetValue( node, out var track ) ) return local;
		frame = Math.Clamp( frame, 0, FrameCount - 1 );
		next = Math.Clamp( next, 0, FrameCount - 1 );
		return new Transform(
			track.Position is { } p ? p[frame].LerpTo( p[next], t ) : local.Position,
			track.Rotation is { } r ? Rotation.Slerp( r[frame], r[next], t ) : local.Rotation,
			track.Scale is { } s ? Vector3.One * MathX.Lerp( s[frame], s[next], t ) : local.Scale );
	}

	// The node's delta at a frame blended toward the next: rotation slerped, position lerped.
	public (Rotation Rotation, Vector3 Position) Delta( string node, int frame, int next, float t ) {
		if ( !Tracks.TryGetValue( node, out var track ) ) return (Rotation.Identity, Vector3.Zero);
		frame = Math.Clamp( frame, 0, FrameCount - 1 );
		next = Math.Clamp( next, 0, FrameCount - 1 );
		return (Rotation.Slerp( track.Rotation[frame], track.Rotation[next], t ), track.Position[frame].LerpTo( track.Position[next], t ));
	}
}
