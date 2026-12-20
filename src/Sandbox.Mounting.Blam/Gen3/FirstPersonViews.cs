using Blam.Halo1.Tags;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Halo2.Combat;
using HaloWeapons;
using FirstPersonWeapon = Blam.Gen3.FirstPersonWeapon;

namespace Sandbox.Mounting.Blam.Gen3;

// Actions are small and needed by combat even on dedicated servers. Only the local player's
// view loads the skinned models, animation resources, overlays and materials.
sealed class FirstPersonViews( string ident, SandboxWeapons.Entry[] weapons )
{
	public sealed record ActionVariant( string Name, AnimationTiming Timing, int LoopFrame, bool DisableOverlays,
		FirstPersonWeapon.SoundCue[] Sounds, FirstPersonWeapon.EffectCue[] Effects, float Weight );

	public sealed record ActionClip( string Name, AnimationTiming Timing, int LoopFrame, bool DisableOverlays,
		FirstPersonWeapon.SoundCue[] Sounds, FirstPersonWeapon.EffectCue[] Effects, ActionVariant[] Variants )
	{
		public ActionVariant PickVariant()
		{
			if ( Variants is not { Length: > 1 } ) return Variants is { Length: 1 } ? Variants[0] : null;
			// Halo 3 jmad variant weights are cumulative in [0, 1] (animation_definitions.cpp:515-526).
			if ( Variants[0].Weight >= 1f ) return Variants[0];
			var roll = Game.Random.Float( 0f, 1f );
			for ( var i = 0; i < Variants.Length; i++ )
			{
				if ( roll <= Variants[i].Weight ) return Variants[i];
			}
			return Variants[^1];
		}
	}

	// Pre-decoded per-frame, per-bone overlay deltas (in s&box inches) for one overlay clip.
	public sealed class OverlayClipData
	{
		public int FrameCount { get; }
		public (Rotation Rotation, Vector3 Position)[][] ArmsDeltas { get; }
		public (Rotation Rotation, Vector3 Position)[][] WeaponDeltas { get; }
		public bool[] ArmsActive { get; }
		public bool[] WeaponActive { get; }

		public OverlayClipData( int frameCount, (Rotation, Vector3)[][] arms, (Rotation, Vector3)[][] weapon, bool[] armsActive, bool[] weaponActive )
		{
			FrameCount = frameCount;
			ArmsDeltas = arms;
			WeaponDeltas = weapon;
			ArmsActive = armsActive;
			WeaponActive = weaponActive;
		}

		public (Rotation Rotation, Vector3 Position) Sample( bool arms, int bone, int f0, int f1, float t )
		{
			var active = arms ? ArmsActive : WeaponActive;
			var frames = arms ? ArmsDeltas : WeaponDeltas;
			if ( active is null || frames is null || bone < 0 || bone >= active.Length || !active[bone] || FrameCount <= 0 )
				return (Rotation.Identity, Vector3.Zero);
			f0 = Math.Clamp( f0, 0, FrameCount - 1 );
			f1 = Math.Clamp( f1, 0, FrameCount - 1 );
			var a = frames[f0][bone];
			if ( f0 == f1 || t <= 0.0001f ) return a;
			var b = frames[f1][bone];
			return (Rotation.Slerp( a.Rotation, b.Rotation, t ), a.Position.LerpTo( b.Position, t ));
		}
	}

	public sealed class OverlayBank
	{
		public OverlayClipData Moving;
		public OverlayClipData Overlays;
		public OverlayClipData PitchAndTurn;
		public AimingScreenBounds? PitchAndTurnBounds;
		public OverlayClipData OverchargedJitter;
	}

	public sealed class FunctionOverlayData
	{
		public string Name;
		public string FrameFunction;
		public string SpeedFunction;
		public string WeightFunction;
		public bool IsReplacement;
		public OverlayClipData Overlay;
		public Transform[][] ReplacementFrames;
		public bool[] SetsRot;
		public bool[] SetsPos;
		public bool[] SetsScale;
		public int FrameCount => IsReplacement ? (ReplacementFrames?.Length ?? 0) : (Overlay?.FrameCount ?? 0);
	}

	internal sealed class ViewData
	{
		public readonly Dictionary<string, ActionClip> Single = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, ActionClip> Dual = new( StringComparer.OrdinalIgnoreCase );
		public OverlayBank SingleOverlays;
		public OverlayBank DualOverlays;
		public FunctionOverlayData[] FunctionOverlays;
		public readonly Dictionary<string, Transform[][]> ArmsFrames = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, Transform[][]> GunFrames = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, Transform[]> HandOffsets = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, Transform[]> CameraControls = new( StringComparer.OrdinalIgnoreCase );
		public int RightHandBone = -1;
		public int LeftHandBone = -1;
		public Transform[][] Ammunition;
		public bool[] AmmunitionSetsRot;
		public bool[] AmmunitionSetsPos;
		public bool[] AmmunitionSetsScale;
		public bool AmmunitionIsReplacement;
		public bool AmmunitionIsNormalized;
		public int[] WeaponBoneParents;
	}

	readonly Dictionary<string, ViewData> Views = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, (string Map, uint Weapon, uint Arms)> _sources = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, ViewData> _eliteViews = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, (string Map, uint Weapon, uint Arms)> _eliteSources = new( StringComparer.OrdinalIgnoreCase );

	public bool HasElite( string weapon ) => weapon is not null && _eliteViews.ContainsKey( weapon );

	public ViewData DataFor( string weapon, bool elite = false ) => weapon is null ? null
		: (elite && _eliteViews.TryGetValue( weapon, out var ev ) ? ev : Views.GetValueOrDefault( weapon ));

	public ActionClip Action( string weapon, string label, bool dual, bool elite = false ) =>
		weapon is not null && label is not null && DataFor( weapon, elite ) is { } view
			? (dual ? view.Dual : view.Single).GetValueOrDefault( label ) : null;

	public AnimationTiming? Timing( string weapon, string label, bool dual = false ) => Action( weapon, label, dual )?.Timing;
	public Transform[][] Ammunition( string weapon ) => Views.GetValueOrDefault( weapon )?.Ammunition;

	public IEnumerable<string> AllSoundPaths( string weapon )
	{
		if ( DataFor( weapon ) is not { } view ) yield break;
		foreach ( var clip in view.Single.Values.Concat( view.Dual.Values ) )
		{
			foreach ( var v in clip.Variants )
				foreach ( var s in v.Sounds )
					yield return s.Path;
		}
	}

	// Single and dual right-hand clips must never share a sequence name because dual hides the left arm.
	public static string Sequence( string name, bool dual, bool left ) =>
		string.IsNullOrEmpty( name ) ? name : dual ? (left ? $"{name}:dual_left" : $"{name}:dual_right") : name;

	static string Name( string weapon, bool arms, bool elite = false ) =>
		$"{System.IO.Path.ChangeExtension( weapon, null )}_fp{(elite ? "_elite" : "")}{(arms ? "_arms" : "")}";

	public string ModelPath( string weapon, bool arms, bool elite = false ) =>
		$"mount://{ident}/{Name( weapon, arms, elite && HasElite( weapon ) )}.vmdl";

	public void Collect( CacheFile cache )
	{
		var spartanArms = FirstPersonWeapon.SpartanArms( cache );
		var eliteArms = FirstPersonWeapon.EliteArms( cache );
		if ( spartanArms is null && eliteArms is null )
			return;
		if ( _sources.Count == weapons.Length && (eliteArms is null || _eliteSources.Count == weapons.Length) )
			return;

		foreach ( var entry in weapons )
		{
			var needSpartan = spartanArms is not null && !_sources.ContainsKey( entry.Tag );
			var needElite = eliteArms is not null && !_eliteSources.ContainsKey( entry.Tag );
			if ( !needSpartan && !needElite ) continue;
			var tag = cache.FindTag( SandboxWeapons.CachePath( entry.Tag ), "weap" );
			if ( tag is null ) continue;

			if ( needSpartan && FirstPersonWeapon.Find( tag, spartanArms, 0 ) is { } view && view.Actions.ContainsKey( "idle" ) )
			{
				Views[entry.Tag] = BuildViewData( view );
				_sources[entry.Tag] = (cache.FilePath, tag.Id, spartanArms.Id);
			}
			if ( needElite && FirstPersonWeapon.Find( tag, eliteArms, 1 ) is { } eliteView && eliteView.Actions.ContainsKey( "idle" ) )
			{
				_eliteViews[entry.Tag] = BuildViewData( eliteView );
				_eliteSources[entry.Tag] = (cache.FilePath, tag.Id, eliteArms.Id);
			}
		}

		static ViewData BuildViewData( FirstPersonWeapon view )
		{
			var data = new ViewData
			{
				RightHandBone = view.HandNodeIndex( left: false ),
				LeftHandBone = view.HandNodeIndex( left: true ),
				AmmunitionIsReplacement = view.AmmunitionIsReplacement,
				AmmunitionIsNormalized = view.AmmunitionIsNormalized,
				WeaponBoneParents = view.Weapon.Nodes.Select( n => n.Parent ).ToArray(),
			};
			CollectActions( view.Actions, data.Single );
			CollectActions( view.DualActions, data.Dual );
			return data;
		}

		static void CollectActions( IReadOnlyDictionary<string, GraphAnimation> labels, Dictionary<string, ActionClip> actions )
		{
			foreach ( var (label, head) in labels )
			{
				var rawVariants = FirstPersonWeapon.Variants( head );
				var variants = new List<ActionVariant>( Math.Max( 1, rawVariants.Count ) );
				if ( rawVariants.Count == 0 )
					variants.Add( BuildVariant( head, 1f ) );
				else
					foreach ( var (clip, weight) in rawVariants )
						variants.Add( BuildVariant( clip, weight ) );

				var primary = variants[0];
				actions[label] = new ActionClip( primary.Name, primary.Timing, primary.LoopFrame, primary.DisableOverlays,
					primary.Sounds, primary.Effects, variants.ToArray() );
			}
		}

		static ActionVariant BuildVariant( GraphAnimation clip, float weight )
		{
			var timing = new AnimationTiming( clip.FrameCount, FirstPersonWeapon.PrimaryKeyFrame( clip ),
				FirstPersonWeapon.SecondaryKeyFrame( clip ), FirstPersonWeapon.AllowInterruptionFrame( clip ) );
			var sounds = FirstPersonWeapon.Sounds( clip ).OrderBy( cue => cue.Frame ).ToArray();
			var effects = FirstPersonWeapon.Effects( clip ).OrderBy( cue => cue.Frame ).ToArray();
			return new ActionVariant( clip.Name, timing, clip.LoopFrame, FirstPersonWeapon.DisableOverlays( clip ), sounds, effects, weight );
		}
	}

	public void Register( MountContext context )
	{
		foreach ( var (weapon, source) in _sources )
		{
			context.Add( ResourceType.Model, Name( weapon, true ), new Loader( source.Map, source.Weapon, source.Arms, true, Views[weapon], 0 ) );
			context.Add( ResourceType.Model, Name( weapon, false ), new Loader( source.Map, source.Weapon, source.Arms, false, Views[weapon], 0 ) );
		}
		foreach ( var (weapon, source) in _eliteSources )
		{
			context.Add( ResourceType.Model, Name( weapon, true, true ), new Loader( source.Map, source.Weapon, source.Arms, true, _eliteViews[weapon], 1 ) );
			context.Add( ResourceType.Model, Name( weapon, false, true ), new Loader( source.Map, source.Weapon, source.Arms, false, _eliteViews[weapon], 1 ) );
		}
	}

	sealed class Loader( string map, uint weapon, uint hands, bool arms, ViewData data, int firstPersonIndex ) : Gen3Loader
	{
		protected override bool PreparesOffMainThread => true;

		protected override object Prepare()
		{
			var cache = Host.GetCache( map );
			if ( FirstPersonWeapon.Find( cache.GetTag( weapon ), cache.GetTag( hands ), firstPersonIndex ) is not { } view ) return null;
			var model = arms ? view.Arms : view.Weapon;
			// Halo 3/ODST keep permutation 0 per region; Reach's fp arms have flair_forearm:jun at index 0, so pick only "default" permutations.
			var isReach = cache.Game.AnimationGraph == Gen3AnimationGraph.Reach;
			var prepared = RenderModelBuilder.Prepare( Path, model, null, Halo3Mount.WorldScale,
				maxChoicesPerRegion: arms && !isReach ? 1 : 0, defaultPermutationsOnly: arms && isReach );
			if ( prepared is not { Skinned: true } ) return null;

			var singleClips = AllClips( view.Actions );
			var dualClips = AllClips( view.DualActions );
			var baked = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

			foreach ( var clip in singleClips ) Bake( clip, false, false );
			foreach ( var clip in dualClips )
			{
				Bake( clip, true, false );
				Bake( clip, true, true );
			}

			if ( arms )
			{
				// Build overlays and camera_control tracks once off the main thread.
				data.SingleOverlays ??= BuildOverlayBank( view, view.Overlays );
				if ( view.DualOverlays.Any ) data.DualOverlays ??= BuildOverlayBank( view, view.DualOverlays );
				data.FunctionOverlays ??= BuildFunctionOverlays( view );

				foreach ( var clip in singleClips.Concat( dualClips ).Distinct() )
					CollectCameraControl( view, clip );
			}
			else
			{
				if ( view.Ammunition is { } ammo )
				{
					data.Ammunition = Enumerable.Range( 0, ammo.FrameCount ).Select( rounds => Frame( view.AmmunitionPose( rounds ) ) ).ToArray();
					var (setsRot, setsPos, setsScale) = view.AmmunitionComponents();
					data.AmmunitionSetsRot = setsRot;
					data.AmmunitionSetsPos = setsPos;
					data.AmmunitionSetsScale = setsScale;
				}
			}
			return prepared;

			static List<GraphAnimation> AllClips( IReadOnlyDictionary<string, GraphAnimation> map )
			{
				var list = new List<GraphAnimation>();
				var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
				foreach ( var head in map.Values )
				{
					foreach ( var (clip, _) in FirstPersonWeapon.Variants( head ) )
						if ( seen.Add( clip.Name ) ) list.Add( clip );
				}
				return list;
			}

			void Bake( GraphAnimation clip, bool dual, bool left )
			{
				var seq = Sequence( clip.Name, dual, left );
				if ( !baked.Add( seq ) ) return;
				var frames = new Transform[clip.FrameCount][];
				for ( var f = 0; f < frames.Length; f++ )
					frames[f] = Frame( view.Pose( clip, f, arms, dual, left ) );
				prepared.Animations.Add( new Gen3ModelAnimations.PreparedAnimation( seq, clip.FrameRate, frames ) );

				if ( arms )
				{
					lock ( data.ArmsFrames )
						data.ArmsFrames[seq] = frames;
				}
				else
				{
					// Store pure unreflected parent-local gun poses (bone 0 relative to hand) so procedural posing
					// evaluates at the exact same timestamp as Arms and blends/overlays before left-hand reflection.
					var localFrames = new Transform[clip.FrameCount][];
					var offsets = new Transform[clip.FrameCount];
					for ( var f = 0; f < localFrames.Length; f++ )
					{
						var local = Frame( view.WeaponLocalPose( clip, f ) );
						localFrames[f] = local;
						offsets[f] = local[0];
					}
					lock ( data.GunFrames )
						data.GunFrames[seq] = localFrames;
					lock ( data.HandOffsets )
						data.HandOffsets[seq] = offsets;
				}
			}

			void CollectCameraControl( FirstPersonWeapon fp, GraphAnimation clip )
			{
				lock ( data.CameraControls )
				{
					if ( data.CameraControls.ContainsKey( clip.Name ) ) return;
				}
				var sample0 = fp.CameraControlPose( clip, 0 );
				if ( sample0 is null ) return;
				var track = new Transform[clip.FrameCount];
				var any = false;
				for ( var f = 0; f < track.Length; f++ )
				{
					var pose = fp.CameraControlPose( clip, f ) ?? NodePose.Identity;
					var t = ToTransform( pose );
					track[f] = t;
					if ( t.Position.LengthSquared > 0.00001f || MathF.Abs( t.Rotation.w ) < 0.99999f )
						any = true;
				}
				if ( any )
				{
					lock ( data.CameraControls )
						data.CameraControls[clip.Name] = track;
				}
			}
		}

		static FunctionOverlayData[] BuildFunctionOverlays( FirstPersonWeapon view )
		{
			var overlays = view.FunctionOverlays();
			if ( overlays.Count == 0 ) return [];
			var result = new List<FunctionOverlayData>( overlays.Count );
			foreach ( var ov in overlays )
			{
				if ( ov.Clip.Type == AnimationType.Replacement )
				{
					var frames = Enumerable.Range( 0, ov.Clip.FrameCount ).Select( f => Frame( view.WeaponClipPose( ov.Clip, f ) ) ).ToArray();
					var (rot, pos, scl) = view.WeaponClipComponents( ov.Clip );
					result.Add( new FunctionOverlayData
					{
						Name = ov.Name,
						FrameFunction = ov.FrameFunction,
						SpeedFunction = ov.SpeedFunction,
						WeightFunction = ov.WeightFunction,
						IsReplacement = true,
						ReplacementFrames = frames,
						SetsRot = rot,
						SetsPos = pos,
						SetsScale = scl,
					} );
				}
				else if ( BuildOverlay( view, ov.Clip ) is { } built )
				{
					result.Add( new FunctionOverlayData
					{
						Name = ov.Name,
						FrameFunction = ov.FrameFunction,
						SpeedFunction = ov.SpeedFunction,
						WeightFunction = ov.WeightFunction,
						Overlay = built,
					} );
				}
			}
			return result.ToArray();
		}

		static OverlayBank BuildOverlayBank( FirstPersonWeapon view, FirstPersonWeapon.OverlaySet set )
		{
			return new OverlayBank
			{
				Moving = BuildOverlay( view, set.Moving ),
				Overlays = set.Overlays is not null && (set.OverlaysFrameMap is { Length: >= 9 } || set.Overlays.FrameCount >= 9)
					? BuildOverlay( view, set.Overlays, set.OverlaysFrameMap ) : null,
				PitchAndTurn = set.PitchAndTurn is not null && set.PitchAndTurnBounds is not null
					? BuildOverlay( view, set.PitchAndTurn, set.PitchAndTurnFrameMap ) : null,
				PitchAndTurnBounds = set.PitchAndTurnBounds,
				OverchargedJitter = BuildOverlay( view, set.OverchargedJitter ),
			};
		}

		static OverlayClipData BuildOverlay( FirstPersonWeapon view, GraphAnimation clip, int[] frameMap = null )
		{
			if ( clip is null || !clip.HasData || clip.FrameCount <= 0 ) return null;
			var frames = frameMap?.Length ?? clip.FrameCount;
			var armsCount = view.Arms.Nodes.Count;
			var weapCount = view.Weapon.Nodes.Count;
			var armsDeltas = new (Rotation, Vector3)[frames][];
			var weapDeltas = new (Rotation, Vector3)[frames][];
			var armsActive = new bool[armsCount];
			var weapActive = new bool[weapCount];

			for ( var f = 0; f < frames; f++ )
			{
				var src = frameMap is not null ? frameMap[f] : f;
				var a = view.OverlayDelta( clip, src, arms: true );
				var aRow = new (Rotation, Vector3)[armsCount];
				for ( var i = 0; i < armsCount; i++ )
				{
					var rot = new Rotation( a[i].Rotation.X, a[i].Rotation.Y, a[i].Rotation.Z, a[i].Rotation.W );
					var pos = (Vector3)a[i].Translation * Halo3Mount.WorldScale;
					aRow[i] = (rot, pos);
					if ( pos.LengthSquared > 1e-8f || MathF.Abs( rot.w ) < 0.999999f ) armsActive[i] = true;
				}
				armsDeltas[f] = aRow;

				var w = view.OverlayDelta( clip, src, arms: false );
				var wRow = new (Rotation, Vector3)[weapCount];
				for ( var i = 0; i < weapCount; i++ )
				{
					var rot = new Rotation( w[i].Rotation.X, w[i].Rotation.Y, w[i].Rotation.Z, w[i].Rotation.W );
					var pos = (Vector3)w[i].Translation * Halo3Mount.WorldScale;
					wRow[i] = (rot, pos);
					if ( pos.LengthSquared > 1e-8f || MathF.Abs( rot.w ) < 0.999999f ) weapActive[i] = true;
				}
				weapDeltas[f] = wRow;
			}

			return new OverlayClipData( frames, armsDeltas, weapDeltas, armsActive, weapActive );
		}

		static Transform ToTransform( NodePose p )
		{
			var q = p.Rotation;
			return new Transform( (Vector3)p.Translation * Halo3Mount.WorldScale, new Rotation( q.X, q.Y, q.Z, q.W ), p.Scale );
		}

		static Transform[] Frame( NodePose[] pose )
		{
			var frame = new Transform[pose.Length];
			for ( var i = 0; i < pose.Length; i++ )
				frame[i] = ToTransform( pose[i] );
			return frame;
		}

		protected override object Build( object prepared ) => RenderModelBuilder.BuildPrepared( (RenderModelBuilder.Prepared)prepared );
	}
}
