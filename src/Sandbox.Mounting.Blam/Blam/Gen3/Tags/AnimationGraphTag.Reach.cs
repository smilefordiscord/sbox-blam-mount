using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Blam.Halo1.Tags;

namespace Blam.Gen3.Tags;

// How a Gen3 game lays out its jmad tags: Halo 3's (ODST's too, apart from AnimationGraphOffsets) or Reach's.
public enum Gen3AnimationGraph
{
	Halo3,
	Reach,
}

// Reader for Halo: Reach's jmad tags (0x1B8), into the same records as Halo 3's: parent graph 0x0, codec pack 0x12, skeleton nodes 0x48 (0x2C: name, sibling 0x4, child 0x6, parent 0x8, model flags 0xA, joint flags 0xB),
// blend screens 0x6C (0x1C, as Halo 3), animations 0x94 (0x3C), new function overlays 0xAC (0x18), modes 0x104 (0x30), vehicle suspension 0x110 (0x30), function overlays 0x11C (0x14, as Halo 3's object overlays),
// old and new inheritance lists 0x128 / 0x134 (0x2C: graph, node map 0x10, node map flags 0x1C, flags 0x28; no root z scale), arm node masks 0x14C / 0x16C, tag resource groups 0x1AC (0xC: reference count, resource handle 0x4).
// Field names from Assembly's Reach jmad plugin (read as documentation); layouts checked on all 42 maps (docs/reach/objects.md).
public sealed partial class AnimationGraphTag
{
	// An animation entry (0x3C): name 0x0, weight 0x4, loop frame 0x8, playback flags 0xA, parent 0x14, next 0x16, production flags 0x18, blend screen 0x1A (i8), shared graph reference 0x1C, shared animation index 0x2C,
	// and its header in a shared animation data block 0x30 (0xD4, none when the animation is another graph's): node count 0x0, frame count 0x2, type 0x4 (0 none, 1 base, 2 overlay, 3 replacement), frame info type 0x5,
	// internal flags 0xA (2 world relative), node list checksum 0x14, production checksum 0x18 (= its resource member's), resource group 0x20, member 0x22, object-space parent nodes 0x68 (0x1C).
	void ReadReach( TagView d )
	{
		ParentGraph = IsGraph( d.Reference( 0 ) ) ? d.Reference( 0 ) : null;
		CodecPack = d.I16( 0x12 );

		var index = 0;
		Nodes = d.Block( 0x48, 0x2C ).Select( n => new AnimationGraphNode( index++, n.StringId( 0 ) ?? "", n.I16( 4 ), n.I16( 6 ), n.I16( 8 ), n.U8( 0xA ), n.U8( 0xB ) ) ).ToList();

		BlendScreens = d.Block( 0x6C, 0x1C ).Select( s => new BlendScreen( s.StringId( 0 ) ?? "", new AimingScreenBounds(
			s.F32( 0x4 ), s.F32( 0x8 ), s.I16( 0xC ), s.I16( 0xE ), s.F32( 0x10 ), s.F32( 0x14 ), s.I16( 0x18 ), s.I16( 0x1A ) ) ) ).ToList();

		// An entry without data plays the animation of the same name in its shared graph, whose resource groups hold it.
		var sharedGraphs = new Dictionary<uint, Lazy<AnimationGraphTag>>();
		var animations = new List<GraphAnimation>();
		foreach ( var e in d.Block( 0x94, 0x3C ) )
		{
			var header = e.Block( 0x30, 0xD4 ).FirstOrDefault();
			Lazy<AnimationGraphTag> shared = null;
			if ( header.IsNull && e.Reference( 0x1C ) is { } other && IsGraph( other ) && e.I16( 0x2C ) is var sharedIndex and >= 0 && sharedIndex < other.Data.Count( 0x94 ) )
			{
				header = other.Data.Element( 0x94, 0x3C, sharedIndex ).Block( 0x30, 0xD4 ).FirstOrDefault();
				if ( !sharedGraphs.TryGetValue( other.Id, out shared ) )
					sharedGraphs[other.Id] = shared = other.Id == Tag.Id ? new Lazy<AnimationGraphTag>( () => this ) : new Lazy<AnimationGraphTag>( () => new AnimationGraphTag( other ) );
			}

			var hasHeader = !header.IsNull;
			animations.Add( new GraphAnimation
			{
				Graph = this,
				Index = animations.Count,
				Name = e.StringId( 0 ) ?? "",
				Weight = e.F32( 0x4 ),
				LoopFrame = e.I16( 0x8 ),
				PlaybackFlags = e.U16( 0xA ),
				BlendScreen = e.I8( 0x1A ),
				NextAnimation = e.I16( 0x16 ),
				NodeCount = hasHeader ? header.U8( 0 ) : 0,
				FrameCount = hasHeader ? header.I16( 0x2 ) : 0,
				Type = hasHeader ? ReachAnimationType( header.U8( 0x4 ) ) : AnimationType.Base,
				FrameInfoType = hasHeader ? (AnimationFrameInfoType)header.U8( 0x5 ) : AnimationFrameInfoType.None,
				InternalFlags = hasHeader ? header.U16( 0xA ) : 0,
				ProductionChecksum = hasHeader ? header.U32( 0x18 ) : 0,
				ResourceGroup = hasHeader ? header.I16( 0x20 ) : -1,
				ResourceMember = hasHeader ? header.I16( 0x22 ) : -1,
				ObjectSpaceParentNodes = hasHeader ? header.Count( 0x68 ) : 0,
				SharedGraph = shared,
			} );
		}
		Animations = animations;

		static AnimationReference Reference( TagView at ) => new( at.I16( 0 ), at.I16( 2 ) );

		// New blend screens (0xA0, 0x2C: label, yaw source 0x12, pitch source 0x14, graph 0x28, animation 0x2A) and the functions block their weights index (0x30, 0x18: name, function data 0x4).
		NewBlendScreens = d.Block( 0xA0, 0x2C ).Select( s => new ReachBlendScreen( s.StringId( 0 ) ?? "", s.U16( 0x12 ), s.U16( 0x14 ), Reference( s.At( 0x28 ) ) )
		{
			Flags = s.I32( 0x4 ),
			Weight = s.F32( 0x8 ),
			InterpolationRate = s.F32( 0xC ),
			WeightSource = s.U16( 0x16 ),
			YawFunction = s.StringId( 0x18 ) ?? "",
			PitchFunction = s.StringId( 0x1C ) ?? "",
			WeightFunction = s.StringId( 0x20 ) ?? "",
			WeightFunctionIndex = s.I16( 0x24 ),
		} ).ToList();
		GraphFunctions = d.Block( 0x30, 0x18 ).Select( f => f.Data( 0x4 ).ToArray() ).ToList();

		// Modes (0x30: label, weapon classes 0xC) > weapon classes (0x38: label, weapon types 0x8) > weapon types (0x14: label, sets 0x8) > sets (0x48: label, actions 0xC, overlays 0x18) > entries (0xC: label, graph 0x8, animation 0xA).
		var labels = new List<AnimationLabel>();
		foreach ( var mode in d.Block( 0x104, 0x30 ) )
		{
			var modeName = mode.StringId( 0 ) ?? "";
			foreach ( var weaponClass in mode.Block( 0xC, 0x38 ) )
			{
				var className = weaponClass.StringId( 0 ) ?? "";
				foreach ( var weaponType in weaponClass.Block( 0x8, 0x14 ) )
				{
					var typeName = weaponType.StringId( 0 ) ?? "";
					foreach ( var set in weaponType.Block( 0x8, 0x48 ) )
					{
						var setName = set.StringId( 0 ) ?? "";
						foreach ( var action in set.Block( 0xC, 0xC ) )
							labels.Add( new AnimationLabel( modeName, className, typeName, action.StringId( 0 ) ?? "", false, Reference( action.At( 8 ) ) ) { Set = setName } );
						foreach ( var overlay in set.Block( 0x18, 0xC ) )
							labels.Add( new AnimationLabel( modeName, className, typeName, overlay.StringId( 0 ) ?? "", true, Reference( overlay.At( 8 ) ) ) { Set = setName } );
					}
				}
			}
		}
		Labels = labels;

		VehicleSuspension = d.Block( 0x110, 0x30 ).Select( s => new VehicleSuspensionEntry( s.StringId( 0 ) ?? "", Reference( s.At( 4 ) ), s.StringId( 0xC ) ?? "", s.F32( 0x14 ), s.F32( 0x18 ),
			s.F32( 0x1C ), s.StringId( 0x20 ) ?? "", s.F32( 0x24 ), s.F32( 0x28 ), s.F32( 0x2C ) ) ).ToList();

		// Function overlays as Halo 3's object overlays, then Reach's new function overlays (0x18: name, flags 0x4, frame ratio 0x8, playback speed 0xC, blend weight 0x10, graph 0x14, animation 0x16).
		ObjectOverlays = d.Block( 0x11C, 0x14 ).Select( o => new ObjectOverlay( o.StringId( 0 ) ?? "", Reference( o.At( 4 ) ), o.U16( 0xA ), o.StringId( 0xC ) ?? "" ) )
			.Concat( d.Block( 0xAC, 0x18 ).Select( o =>
			{
				var frameRatio = o.StringId( 0x8 ) ?? "";
				var playbackSpeed = o.StringId( 0xC ) ?? "";
				var blendWeight = o.StringId( 0x10 ) ?? "";
				var (controls, function) = frameRatio.Length > 0 ? (0, frameRatio)
					: blendWeight.Length > 0 ? (1, blendWeight)
					: playbackSpeed.Length > 0 ? (2, playbackSpeed)
					: (0, "");
				return new ObjectOverlay( o.StringId( 0 ) ?? "", Reference( o.At( 0x14 ) ), controls, function )
				{
					PlaybackSpeedFunction = playbackSpeed.Length > 0 ? playbackSpeed : null,
					BlendWeightFunction = blendWeight.Length > 0 ? blendWeight : null,
				};
			} ) ).ToList();

		Inheritance = d.Block( 0x128, 0x2C ).Concat( d.Block( 0x134, 0x2C ) )
			.Select( i => new InheritedGraph( i.Reference( 0 ), i.Block( 0x10, 2 ).Select( m => (int)m.I16( 0 ) ).ToList(), 1, i.I32( 0x28 ) ) ).ToList();
		LeftArmNodes = ReadArmMask( d, 0x14C, Nodes.Count );
		RightArmNodes = ReadArmMask( d, 0x16C, Nodes.Count );
		ResourceGroups = d.Block( 0x1AC, 0xC ).Select( g => g.U32( 4 ) ).ToList();
	}

	// Reach numbers its types from none (0); its base, overlay and replacement are Halo 3's plus one.
	static AnimationType ReachAnimationType( int type ) => type switch
	{
		2 => AnimationType.Overlay,
		3 => AnimationType.Replacement,
		_ => AnimationType.Base,
	};

	// A Reach resource member (0x64): checksum 0x4, frame count 0x8, node count 0xA, movement type 0xB, i32 static, animated, static flags, animated flags and movement sizes 0xC..0x1C, twelve i32 extra data sizes 0x20..0x4C, data reference 0x50.
	// The data is static | animated | static node flags | animated node flags | movement | extra data, so it fills Halo 3's record with no uncompressed or pill part; of the extra data only slot 2 (pose overlay meshes) and slot 3 (object-space nodes) are read.
	static AnimationResourceMember[] ReachMembers( ResourceData resource )
	{
		var members = new List<AnimationResourceMember>();
		foreach ( var m in resource.Block( resource.Root, 0x64 ) )
		{
			var staticSize = resource.I32( m + 0xC );
			var compressedSize = resource.I32( m + 0x10 );
			var staticFlagsSize = resource.I32( m + 0x14 );
			var animatedFlagsSize = resource.I32( m + 0x18 );
			var movementSize = resource.I32( m + 0x1C );
			var extra0 = resource.I32( m + 0x20 );
			var extra1 = resource.I32( m + 0x24 );
			var extra2 = resource.I32( m + 0x28 );
			var extra3 = resource.I32( m + 0x2C );
			var data = resource.DataReference( m + 0x50 );

			ReadOnlyMemory<byte> poseOverlay = default;
			var poseOffset = staticSize + compressedSize + staticFlagsSize + animatedFlagsSize + movementSize + extra0 + extra1;
			if ( extra2 >= 12 && poseOffset >= 0 && poseOffset + extra2 <= data.Length )
				poseOverlay = data.Slice( poseOffset, extra2 );

			ReadOnlyMemory<byte> objectSpace = default;
			var objectSpaceOffset = poseOffset + extra2;
			if ( extra3 >= 12 && extra2 >= 0 && objectSpaceOffset >= 0 && objectSpaceOffset + extra3 <= data.Length )
				objectSpace = data.Slice( objectSpaceOffset, extra3 );

			members.Add( new AnimationResourceMember( resource.U32( m + 0x4 ), (ushort)resource.I16( m + 0x8 ), resource.U8( m + 0xA ), (sbyte)resource.U8( m + 0xB ),
				staticFlagsSize, animatedFlagsSize, movementSize, 0, staticSize, 0, compressedSize, data )
			{
				PoseOverlayData = poseOverlay,
				ObjectSpaceData = objectSpace,
			} );
		}
		return members.ToArray();
	}
}
