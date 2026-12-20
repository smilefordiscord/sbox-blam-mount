using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo1.Tags;
using Blam.Gen3.TagData;
using Blam.Gen3.Tags;

namespace Blam.Gen3;

using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

// The Spartan's two render models share a graph. The weapon's root is parented to a hand
// in that graph, although the render models have separate skeletons and bind poses.
public sealed class FirstPersonWeapon
{
	// Recover the profile angle from the vertical world view. The weapon
	// projection uses 0.6908 in place of 0.785 at the game's reference FOV (70 in Halo 3/ODST, 78 in Reach).
	public static float ViewSpread( float verticalDegrees, float referenceFovDegrees = 70f )
	{
		if ( !float.IsFinite( verticalDegrees ) || verticalDegrees is <= 0 or >= 140 ) return 1;
		var half = verticalDegrees * MathF.PI / 360;
		var profileHalf = MathF.Atan( MathF.Tan( half / 0.785f ) / 0.75f );
		var weaponHalf = half * (0.6908f / 0.785f) * (referenceFovDegrees * MathF.PI / 360) / profileHalf;
		return MathF.Tan( half ) / MathF.Tan( weaponHalf );
	}

	public sealed record OverlaySet( GraphAnimation Moving, GraphAnimation Overlays, GraphAnimation PitchAndTurn,
		AimingScreenBounds? PitchAndTurnBounds, GraphAnimation OverchargedJitter,
		int[] PitchAndTurnFrameMap = null, int[] OverlaysFrameMap = null )
	{
		public bool Any => Moving is not null || Overlays is not null || PitchAndTurn is not null || OverchargedJitter is not null;
	}

	public sealed record FunctionOverlay( string Name, GraphAnimation Clip, string FrameFunction, string SpeedFunction, string WeightFunction )
	{
		public bool IsReplacement => Clip.Type == AnimationType.Replacement;
	}

	public RenderModelTag Arms { get; }
	public RenderModelTag Weapon { get; }
	public IReadOnlyDictionary<string, GraphAnimation> Actions { get; }
	public IReadOnlyDictionary<string, GraphAnimation> DualActions { get; }
	public OverlaySet Overlays { get; }
	public OverlaySet DualOverlays { get; }
	public GraphAnimation Ammunition { get; }
	public bool AmmunitionIsReplacement => Ammunition?.Type == AnimationType.Replacement;
	public bool AmmunitionIsNormalized { get; }
	public int HandNodeIndex( bool left ) => left ? _leftHand : _hand;
	public IReadOnlyList<FunctionOverlay> FunctionOverlays() => _functionOverlays;
	readonly AnimationGraphTag _graph;
	readonly ModelAnimationSet _arms, _weapon;
	readonly RenderModelNode[] _armNodeByGraph;
	readonly IReadOnlyList<FunctionOverlay> _functionOverlays;
	readonly int _hand, _leftHand, _leftArm, _rightArm, _cameraControl, _aimYawArm, _aimPitchArm;

	public static TagEntry SpartanArms( CacheFile cache ) => PlayerRepresentation.SpartanArms( cache );
	public static TagEntry EliteArms( CacheFile cache ) => PlayerRepresentation.EliteArms( cache );

	public static FirstPersonWeapon Find( TagEntry weapon, TagEntry arms, int firstPersonIndex = 0 )
	{
		if ( arms is not { Address: not 0 } || weapon is not { Address: not 0 } ) return null;
		var views = weapon.Cache.Layouts.Weapon.Field( "first person" );
		var view = weapon.Data.Element( views.Offset, views.Struct.Size, firstPersonIndex );
		if ( view.IsNull || view.Reference( views.Struct.Field( "first person model" ).Offset ) is not { Address: not 0 } model ) return null;
		var animations = view.Reference( views.Struct.Field( "first person animations" ).Offset );
		if ( !AnimationGraphTag.IsGraph( animations ) ) return null;
		var graph = new AnimationGraphTag( animations );
		var gun = new RenderModelTag( model );
		if ( gun.Nodes.Count == 0 ) return null;
		var root = graph.Nodes.FirstOrDefault( n => n.Name == gun.Nodes[0].Name );
		if ( root is null || root.Parent < 0 || root.Parent >= graph.Nodes.Count ) return null;
		var hands = new RenderModelTag( arms );
		if ( hands.Nodes.Any( n => n.Parent >= n.Index ) ) return null;
		var hand = hands.Nodes.FirstOrDefault( n => n.Name == graph.Nodes[root.Parent].Name );
		return hand is null ? null : new FirstPersonWeapon( hands, gun, graph, hand.Index );
	}

	FirstPersonWeapon( RenderModelTag arms, RenderModelTag weapon, AnimationGraphTag graph, int hand )
	{
		Arms = arms;
		Weapon = weapon;
		_graph = graph;
		_hand = hand;
		_leftHand = arms.Nodes.FirstOrDefault( n => n.Name == "l_hand" )?.Index ?? -1;
		_leftArm = arms.Nodes.FirstOrDefault( n => n.Name == "l_upperarm" )?.Index ?? -1;
		_rightArm = arms.Nodes.FirstOrDefault( n => n.Name == "r_upperarm" )?.Index ?? -1;
		_aimYawArm = arms.Nodes.FirstOrDefault( n => string.Equals( n.Name, "aim_yaw", StringComparison.OrdinalIgnoreCase ) )?.Index ?? -1;
		_aimPitchArm = arms.Nodes.FirstOrDefault( n => string.Equals( n.Name, "aim_pitch", StringComparison.OrdinalIgnoreCase ) )?.Index ?? -1;
		_cameraControl = graph.Nodes.FirstOrDefault( n => string.Equals( n.Name, "camera_control", StringComparison.OrdinalIgnoreCase ) )?.Index ?? -1;
		var armByName = new Dictionary<string, RenderModelNode>( StringComparer.OrdinalIgnoreCase );
		foreach ( var node in arms.Nodes )
			if ( !string.IsNullOrEmpty( node.Name ) ) armByName.TryAdd( node.Name, node );
		_armNodeByGraph = graph.Nodes.Select( n => !string.IsNullOrEmpty( n.Name ) && armByName.TryGetValue( n.Name, out var found ) ? found : null ).ToArray();
		_arms = ModelAnimationSet.For( arms, graph );
		_weapon = ModelAnimationSet.For( weapon, graph );
		var isReach = graph.Tag.Cache.Game.AnimationGraph == Gen3AnimationGraph.Reach;
		AmmunitionIsNormalized = isReach;
		Ammunition = _weapon.FindLabel( "any", "any", "any", "ammunition" )?.Animation
			?? _weapon.FindLabel( "any", "any", "any", "ammunition_needles" )?.Animation
			?? graph.ObjectOverlays.Where( o => string.Equals( o.Function, "ammo", StringComparison.OrdinalIgnoreCase ) )
				.Select( o => _weapon.Resolve( o.Animation )?.Animation ).FirstOrDefault( a => a is not null );
		// Follow the labels, including aliases. Both shotgun reload_continue labels name one clip.
		var actions = new Dictionary<string, GraphAnimation>( StringComparer.OrdinalIgnoreCase );
		var dual = new Dictionary<string, GraphAnimation>( StringComparer.OrdinalIgnoreCase );
		var singleOverlays = new Dictionary<string, GraphAnimation>( StringComparer.OrdinalIgnoreCase );
		var dualOverlays = new Dictionary<string, GraphAnimation>( StringComparer.OrdinalIgnoreCase );
		var canDual = _leftHand >= 0 && _leftArm >= 0 && _rightArm >= 0;
		foreach ( var label in graph.Labels )
		{
			if ( _arms.Resolve( label.Animation ) is not { } clip )
				continue;
			if ( label.Overlay )
			{
				if ( label.WeaponClass == "any" ) singleOverlays.TryAdd( label.Label, clip.Animation );
				if ( label.WeaponClass == "dual" && canDual ) dualOverlays.TryAdd( label.Label, clip.Animation );
				continue;
			}
			if ( label.WeaponClass == "any" )
			{
				actions.TryAdd( label.Label, clip.Animation );
				// Reach's rocket launcher labels its put_away action as "put_away.jmm".
				if ( label.Label.EndsWith( ".jmm", StringComparison.OrdinalIgnoreCase ) )
					actions.TryAdd( label.Label[..^4], clip.Animation );
			}
			if ( label.WeaponClass == "dual" && canDual ) dual.TryAdd( label.Label, clip.Animation );
		}
		Actions = actions;
		DualActions = dual;
		Overlays = BuildOverlays( graph, _arms, singleOverlays, isReach );
		DualOverlays = canDual ? BuildOverlays( graph, _arms, dualOverlays, false ) : BuildOverlays( graph, _arms, new(), false );
		_functionOverlays = isReach ? BuildFunctionOverlays( graph, _arms, _weapon, Ammunition ) : [];
	}

	static IReadOnlyList<FunctionOverlay> BuildFunctionOverlays( AnimationGraphTag graph, ModelAnimationSet arms, ModelAnimationSet weapon, GraphAnimation ammunition )
	{
		var list = new List<FunctionOverlay>();
		foreach ( var o in graph.ObjectOverlays )
		{
			if ( string.Equals( o.Function, "ammo", StringComparison.OrdinalIgnoreCase ) ) continue;
			var clip = (arms.Resolve( o.Animation ) ?? weapon.Resolve( o.Animation ))?.Animation;
			if ( clip is not { HasData: true, FrameCount: > 0 } || clip == ammunition ) continue;
			var frameFn = o.FunctionControls == 0 && !string.IsNullOrEmpty( o.Function ) ? o.Function : null;
			var speedFn = !string.IsNullOrEmpty( o.PlaybackSpeedFunction ) ? o.PlaybackSpeedFunction : (o.FunctionControls == 2 && !string.IsNullOrEmpty( o.Function ) ? o.Function : null);
			var weightFn = !string.IsNullOrEmpty( o.BlendWeightFunction ) ? o.BlendWeightFunction : (o.FunctionControls == 1 && !string.IsNullOrEmpty( o.Function ) ? o.Function : null);
			if ( frameFn is null && speedFn is null && weightFn is null ) continue;
			list.Add( new FunctionOverlay( o.Label, clip, frameFn, speedFn, weightFn ) );
		}
		return list;
	}

	static readonly AimingScreenBounds DefaultReachLookBounds = new( 0.995f, 0.995f, 1, 1, 1.396f, 1.571f, 1, 1 );

	static OverlaySet BuildOverlays( AnimationGraphTag graph, ModelAnimationSet arms, Dictionary<string, GraphAnimation> map, bool isReach )
	{
		map.TryGetValue( "moving", out var moving );
		map.TryGetValue( "overlays", out var overlays );
		map.TryGetValue( "pitch_and_turn", out var pitchAndTurn );
		map.TryGetValue( "overcharged_jitter", out var jitter );
		AimingScreenBounds? bounds = null;
		int[] pitchAndTurnMap = null;
		int[] overlaysMap = null;

		if ( isReach )
		{
			// Reach replaces pitch_and_turn/overlays with New Blend Screens (look, acceleration_screens / accelration_screens) whose frame coordinates sit on aim_yaw and aim_pitch.
			var lookClip = graph.NewBlendScreens.Where( s => s.YawSource == 4 && s.PitchSource == 5 )
				.Select( s => arms.Resolve( s.Animation )?.Animation ).FirstOrDefault( a => a is not null )
				?? (map.TryGetValue( "look", out var byLabel ) ? byLabel : null);
			if ( lookClip is { HasData: true, FrameCount: >= 9 } && MapReachLookFrames( graph, lookClip ) is { } mappedLook )
			{
				pitchAndTurn = lookClip;
				pitchAndTurnMap = mappedLook;
				bounds = graph.BlendScreens.Count > 0 ? graph.BlendScreens[0].Bounds : DefaultReachLookBounds;
			}

			var accClip = graph.NewBlendScreens.Where( s => s.YawSource == 41 && s.PitchSource == 42 )
				.Select( s => arms.Resolve( s.Animation )?.Animation ).FirstOrDefault( a => a is not null )
				?? (map.TryGetValue( "acceleration_screens", out var acc ) ? acc : map.TryGetValue( "accelration_screens", out var typo ) ? typo : null);
			if ( accClip is { HasData: true, FrameCount: >= 5 } && MapReachAccelFrames( graph, accClip ) is { } mappedAcc )
			{
				overlays = accClip;
				overlaysMap = mappedAcc;
			}
		}

		if ( bounds is null && pitchAndTurn is not null && pitchAndTurn.BlendScreen >= 0 && pitchAndTurn.BlendScreen < graph.BlendScreens.Count )
			bounds = graph.BlendScreens[pitchAndTurn.BlendScreen].Bounds;
		return new OverlaySet( moving, overlays, pitchAndTurn, bounds, jitter, pitchAndTurnMap, overlaysMap );
	}

	// Reach blend screens encode each frame's yaw on aim_yaw (local Y) and pitch on aim_pitch (local Z); map frames to Halo 3's 3x3 (row*3 + col) layout.
	static int[] MapReachLookFrames( AnimationGraphTag graph, GraphAnimation clip )
	{
		var (yawNode, pitchNode) = AimNodes( graph );
		if ( yawNode < 0 || pitchNode < 0 ) return null;
		var data = clip.Decode();
		var grid = new int[9];
		Array.Fill( grid, -1 );
		for ( var f = 0; f < clip.FrameCount; f++ )
		{
			var (col, row) = ClassifyAim( data, yawNode, pitchNode, f );
			grid[row * 3 + col] = f;
		}
		var center = grid[4];
		if ( center < 0 ) return null;
		for ( var i = 0; i < grid.Length; i++ )
			if ( grid[i] < 0 ) grid[i] = center;
		return grid;
	}

	// Map Reach acceleration_screens (5 or 9 frames) into Halo 3's 9 sway slots: 0=+fwd, 1=-fwd, 2=right, 3=left, 4..8=center.
	static int[] MapReachAccelFrames( AnimationGraphTag graph, GraphAnimation clip )
	{
		var (yawNode, pitchNode) = AimNodes( graph );
		if ( yawNode < 0 || pitchNode < 0 ) return null;
		var data = clip.Decode();
		int fwd = -1, back = -1, right = -1, left = -1, center = -1;
		for ( var f = 0; f < clip.FrameCount; f++ )
		{
			var (col, row) = ClassifyAim( data, yawNode, pitchNode, f );
			if ( col == 1 && row == 1 ) center = f;
			else if ( col == 1 && row == 2 ) fwd = f;
			else if ( col == 1 && row == 0 ) back = f;
			else if ( col == 0 && row == 1 ) right = f;
			else if ( col == 2 && row == 1 ) left = f;
		}
		if ( center < 0 ) return null;
		return [fwd >= 0 ? fwd : center, back >= 0 ? back : center, right >= 0 ? right : center, left >= 0 ? left : center, center, center, center, center, center];
	}

	static (int Yaw, int Pitch) AimNodes( AnimationGraphTag graph )
	{
		var yaw = -1;
		var pitch = -1;
		foreach ( var n in graph.Nodes )
		{
			if ( string.Equals( n.Name, "aim_yaw", StringComparison.OrdinalIgnoreCase ) ) yaw = n.Index;
			else if ( string.Equals( n.Name, "aim_pitch", StringComparison.OrdinalIgnoreCase ) ) pitch = n.Index;
		}
		return (yaw, pitch);
	}

	static (int Col, int Row) ClassifyAim( AnimationData data, int yawNode, int pitchNode, int frame )
	{
		var qy = yawNode < data.NodeCount ? data.Rotation( yawNode, frame ) ?? Quaternion.Identity : Quaternion.Identity;
		var qp = pitchNode < data.NodeCount ? data.Rotation( pitchNode, frame ) ?? Quaternion.Identity : Quaternion.Identity;
		var yaw = qy.Y * qy.W;
		var pitch = qp.Z * qp.W;
		var col = yaw < -0.15f ? 0 : yaw > 0.15f ? 2 : 1;
		var row = pitch < -0.15f ? 0 : pitch > 0.15f ? 2 : 1;
		return (col, row);
	}

	// Halo 3 c_model_animation::animation_flags bit 4 disables first-person sway/moving/pitch_and_turn overlays.
	public static bool DisableOverlays( GraphAnimation clip ) => (clip.PlaybackFlags & (1 << 4)) != 0;

	// Follows the jmad NextAnimation variant chain (with weights) for fire/idle/melee/posing variation.
	public static IReadOnlyList<(GraphAnimation Clip, float Weight)> Variants( GraphAnimation head )
	{
		if ( head is null ) return [];
		var list = new List<(GraphAnimation, float)>();
		var seen = new HashSet<int>();
		var current = head;
		while ( current is not null && seen.Add( current.Index ) )
		{
			if ( current.HasData )
				list.Add( (current, current.Weight > 0 ? current.Weight : 1f) );
			var next = current.NextAnimation;
			current = next >= 0 && next < current.Graph.Animations.Count ? current.Graph.Animations[next] : null;
		}
		return list;
	}

	public readonly record struct EffectCue( string Path, int Frame, int Flags )
	{
		public bool ForHand( bool left ) => (Flags & (left ? 4 : 2)) == 0;
	}

	// The block holding an animation's events and the graph whose sound and effect lists they index; Reach keeps them in shared animation data, possibly another graph's.
	static (TagView Events, TagView Graph, AnimationGraphOffsets At) EventSource( GraphAnimation clip )
	{
		var graph = clip.Graph.Tag.Data;
		var at = clip.Graph.Tag.Cache.Game.Offsets.AnimationGraph;
		var animation = graph.Element( at.Animations, at.AnimationSize, clip.Index );
		if ( at.SharedData < 0 || animation.IsNull )
			return (animation, graph, at);
		var shared = animation.Element( at.SharedData, at.SharedDataSize, 0 );
		if ( !shared.IsNull )
			return (shared, graph, at);
		if ( animation.Reference( at.SharedGraph ) is { Address: not 0 } other && other.Is( new TagClass( "jmad" ) ) )
		{
			var borrowed = other.Data.Element( at.Animations, at.AnimationSize, animation.I16( at.SharedIndex ) );
			if ( !borrowed.IsNull )
				return (borrowed.Element( at.SharedData, at.SharedDataSize, 0 ), other.Data, at);
		}
		return (default, graph, at);
	}

	// Animation effect events, referencing the graph's effects (0x14: effect, flags 0x10).
	public static IEnumerable<EffectCue> Effects( GraphAnimation clip )
	{
		var (events, graph, at) = EventSource( clip );
		if ( events.IsNull )
			yield break;
		foreach ( var e in events.Block( at.EffectEvents, at.EffectEventSize ) )
		{
			var effect = graph.Element( at.EffectReferences, 0x14, e.I16( 0 ) );
			if ( !effect.IsNull && effect.Reference( 0 ) is { Address: not 0 } tag && tag.Is( new TagClass( "effe" ) ) )
				yield return new EffectCue( tag.Path, e.I16( 2 ), effect.I16( 0x10 ) );
		}
	}

	// The same frame events used by the 30 Hz simulation, available without reading animation resource pages.
	public static int EventFrame( GraphAnimation clip, int kind )
	{
		var (events, _, at) = EventSource( clip );
		if ( events.IsNull )
			return 0;
		foreach ( var e in events.Block( at.FrameEvents, 4 ) )
			if ( e.I16( 0 ) == kind ) return e.I16( 2 );
		return 0;
	}

	public static int PrimaryKeyFrame( GraphAnimation clip ) => EventFrame( clip, clip.Graph.Tag.Cache.Game.Offsets.AnimationGraph.FrameEventPrimaryKey );
	public static int SecondaryKeyFrame( GraphAnimation clip ) => EventFrame( clip, clip.Graph.Tag.Cache.Game.Offsets.AnimationGraph.FrameEventSecondaryKey );
	public static int AllowInterruptionFrame( GraphAnimation clip ) => EventFrame( clip, clip.Graph.Tag.Cache.Game.Offsets.AnimationGraph.FrameEventAllowInterruption );

	// The two events on a dual reload are separate recordings for each hand. Other
	// pairs, such as the sword's hum and cloth, both play on the same hand.
	public readonly record struct SoundCue( string Path, int Frame, int Flags )
	{
		public bool ForHand( bool left ) => (Flags & (left ? 4 : 2)) == 0;
	}

	public static IEnumerable<SoundCue> Sounds( GraphAnimation clip )
	{
		var (events, graph, at) = EventSource( clip );
		if ( events.IsNull )
			yield break;
		foreach ( var e in events.Block( at.SoundEvents, 8 ) )
		{
			var sound = graph.Element( at.SoundReferences, 0x14, e.I16( 0 ) );
			if ( !sound.IsNull && sound.Reference( 0 ) is { } tag && tag.Is( new TagClass( "snd!" ) ) )
				yield return new SoundCue( tag.Path, e.I16( 2 ), sound.I16( 0x10 ) );
		}
	}

	// The Needler's ammunition clip replaces the local needle poses; the gun root still follows the action.
	public NodePose[] AmmunitionPose( int rounds ) => WeaponClipPose( Ammunition, rounds );

	// Parent-local poses for a weapon-side clip (ammunition or a replacement function overlay).
	public NodePose[] WeaponClipPose( GraphAnimation clip, int frame ) => clip is null ? null :
		_weapon.LocalPose( _weapon.Find( clip.Name ), Math.Clamp( frame, 0, clip.FrameCount - 1 ) );

	// Which components each weapon bone actually sets in the ammunition clip (so replacement animations don't clobber unset rotations/scales).
	public (bool[] Rotation, bool[] Translation, bool[] Scale) AmmunitionComponents() => WeaponClipComponents( Ammunition );

	// Which components each weapon bone actually sets in a replacement clip.
	public (bool[] Rotation, bool[] Translation, bool[] Scale) WeaponClipComponents( GraphAnimation clip )
	{
		var count = Weapon.Nodes.Count;
		var setsRot = new bool[count];
		var setsPos = new bool[count];
		var setsScale = new bool[count];
		if ( clip is null || _weapon.Find( clip.Name ) is not { } entry )
			return (setsRot, setsPos, setsScale);
		var data = entry.Animation.Decode();
		for ( var n = 0; n < Math.Min( data.NodeCount, entry.NodeOfAnimationNode.Length ); n++ )
		{
			var node = entry.NodeOfAnimationNode[n];
			if ( node < 0 || node >= count ) continue;
			setsRot[node] = data.SetsRotation( n );
			setsPos[node] = data.SetsTranslation( n );
			setsScale[node] = data.SetsScale( n );
		}
		return (setsRot, setsPos, setsScale);
	}

	// Unreflected parent-local poses for every weapon bone (bone 0 is relative to the owning hand).
	public NodePose[] WeaponLocalPose( GraphAnimation clip, int frame ) =>
		_weapon.LocalPose( _weapon.Find( clip.Name ), frame );

	// Raw per-node overlay deltas (identity where untouched) for applying overlays procedurally in Gen3FirstPersonPose.
	public NodePose[] OverlayDelta( GraphAnimation clip, int frame, bool arms )
	{
		var set = arms ? _arms : _weapon;
		var count = (arms ? Arms : Weapon).Nodes.Count;
		var deltas = new NodePose[count];
		for ( var i = 0; i < count; i++ ) deltas[i] = NodePose.Identity;
		if ( clip is null || set.Find( clip.Name ) is not { } entry ) return deltas;

		var zeroAimNodes = arms && ((clip == Overlays.PitchAndTurn && Overlays.PitchAndTurnFrameMap is not null)
			|| (clip == Overlays.Overlays && Overlays.OverlaysFrameMap is not null));
		var data = entry.Animation.Decode();
		for ( var n = 0; n < Math.Min( data.NodeCount, entry.NodeOfAnimationNode.Length ); n++ )
		{
			var node = entry.NodeOfAnimationNode[n];
			if ( node < 0 || node >= count ) continue;
			if ( zeroAimNodes && (node == _aimYawArm || node == _aimPitchArm) ) continue;
			var r = data.Rotation( n, frame );
			var t = data.Translation( n, frame );
			var s = data.Scale( n, frame );
			if ( r is not null || t is not null || s is not null )
				deltas[node] = new NodePose( r ?? Quaternion.Identity, t ?? Vector3.Zero, s ?? 1f );
		}
		return deltas;
	}

	// Weapon root's local pose relative to its owning hand (reflected across X-Z when left),
	// so the gun stays rigidly welded to the posed hand through sway, moving bob and blends.
	public NodePose WeaponHandOffset( GraphAnimation clip, int frame, bool left = false )
	{
		var weapon = _weapon.LocalPose( _weapon.Find( clip.Name ), frame );
		var root = weapon[0];
		if ( left )
		{
			var q = root.Rotation;
			var t = root.Translation;
			root = new NodePose( new Quaternion( -q.X, q.Y, -q.Z, q.W ), new Vector3( t.X, -t.Y, t.Z ), root.Scale );
		}
		return root;
	}

	// Model-space pose of the graph's camera_control node for a clip's frame, or null when the clip doesn't animate it.
	public NodePose? CameraControlPose( GraphAnimation clip, int frame )
	{
		if ( _cameraControl < 0 || clip is null || !clip.HasData ) return null;
		var data = clip.Decode();
		if ( _cameraControl >= data.NodeCount || (!data.SetsRotation( _cameraControl ) && !data.SetsTranslation( _cameraControl )) )
			return null;

		var pose = new NodePose( data.Rotation( _cameraControl, frame ) ?? Quaternion.Identity,
			data.Translation( _cameraControl, frame ) ?? Vector3.Zero, data.Scale( _cameraControl, frame ) ?? 1f );
		for ( var parent = _graph.Nodes[_cameraControl].Parent; parent >= 0 && parent < _graph.Nodes.Count; parent = _graph.Nodes[parent].Parent )
		{
			var def = parent < _armNodeByGraph.Length ? _armNodeByGraph[parent] : null;
			var r = parent < data.NodeCount ? data.Rotation( parent, frame ) ?? def?.Rotation ?? Quaternion.Identity : def?.Rotation ?? Quaternion.Identity;
			var t = parent < data.NodeCount ? data.Translation( parent, frame ) ?? def?.Translation ?? Vector3.Zero : def?.Translation ?? Vector3.Zero;
			var s = parent < data.NodeCount ? data.Scale( parent, frame ) ?? 1f : 1f;
			pose = new NodePose( Quaternion.Normalize( r * pose.Rotation ), t + Vector3.Transform( pose.Translation * s, r ), s * pose.Scale );
		}
		return pose;
	}

	// Each dual hand plays its own action. The graph animates both hands, but parents just one gun to r_hand.
	public NodePose[] Pose( GraphAnimation clip, int frame, bool arms, bool dual = false, bool left = false )
	{
		var hands = _arms.LocalPose( _arms.Find( clip.Name ), frame );
		if ( arms )
		{
			// Hide the unused branch behind the eye, leaving the authored hand and fingers intact.
			if ( dual ) hands[left ? _rightArm : _leftArm] = new NodePose( Quaternion.Identity, -Vector3.UnitX, 0.001f );
			return hands;
		}
		var weapon = _weapon.LocalPose( _weapon.Find( clip.Name ), frame );
		var root = weapon[0];
		if ( left )
		{
			// Reflect the attachment relative to the hand, keeping the weapon mesh and its winding unchanged.
			var q = root.Rotation;
			var t = root.Translation;
			root = new NodePose( new Quaternion( -q.X, q.Y, -q.Z, q.W ), new Vector3( t.X, -t.Y, t.Z ), root.Scale );
		}
		for ( var i = left ? _leftHand : _hand; i >= 0; i = Arms.Nodes[i].Parent )
		{
			var p = hands[i];
			root = new NodePose( Quaternion.Normalize( p.Rotation * root.Rotation ),
				p.Translation + Vector3.Transform( root.Translation * p.Scale, p.Rotation ), p.Scale * root.Scale );
		}
		weapon[0] = root;
		return weapon;
	}
}
