using System.Numerics;
using System.Text;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Halo1.Tags;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Lists Reach's object-space overlay nodes (jmad extra slot 3) and interpolated object functions (obje functions 0x40) on a few maps; runs when BLAM_MCC_TESTS=1, maps from BLAM_REACH_MAPS.
[Trait( "Category", "Mcc" )]
public sealed class ReachObjectSpaceAndFunctionReport( ITestOutputHelper output )
{
	static IEnumerable<string> Maps( string dir )
	{
		var names = (Environment.GetEnvironmentVariable( "BLAM_REACH_MAPS" ) ?? "20_sword_slayer,m35,m10").Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
		return names.Where( n => !n.StartsWith( "forge_halo -", StringComparison.OrdinalIgnoreCase ) ).Select( n => Path.Combine( dir, n + ".map" ) ).Where( File.Exists );
	}

	[SkippableFact]
	public void ObjectSpaceOverlays()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		var dir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( dir is null, "MCC haloreach maps not found" );

		var sb = new StringBuilder();
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		int animations = 0, decoded = 0, withObjectSpace = 0, notScreen = 0, centreIdentity = 0, centreFrames = 0;
		using var store = new ResourceStore();
		foreach ( var path in Maps( dir ) )
		{
			using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
			if ( !cache.HasTags )
				continue;
			foreach ( var tag in cache.Tags.Where( AnimationGraphTag.IsGraph ) )
			{
				AnimationGraphTag graph;
				try { graph = new AnimationGraphTag( tag ); }
				catch ( Exception e ) { sb.AppendLine( $"{tag.Path}: {e.Message}" ); continue; }

				var screens = graph.NewBlendScreens.Where( s => s.Animation.Graph < 0 ).ToLookup( s => s.Animation.Animation );
				foreach ( var animation in graph.Animations.Where( a => a.HasData && a.SharedGraph is null ) )
				{
					animations++;
					AnimationData data;
					try { data = animation.Decode(); decoded++; }
					catch { continue; }
					if ( data.ObjectSpace.Length == 0 )
						continue;
					withObjectSpace++;
					var key = $"{tag.Path}:{animation.Name}";
					if ( !seen.Add( key ) )
						continue;

					var screen = screens[animation.Index].FirstOrDefault();
					if ( screen is null )
						notScreen++;
					Assert.Equal( AnimationType.Overlay, animation.Type );

					var centre = CentreFrame( data );
					var line = new StringBuilder( $"{key} [{animation.FrameCount}f, screen {(screen is null ? "-" : $"{screen.Label} yaw {screen.YawSource} pitch {screen.PitchSource}")}, centre f{centre}]" );
					foreach ( var track in data.ObjectSpace )
					{
						var name = track.Node < graph.Nodes.Count ? graph.Nodes[track.Node].Name : $"#{track.Node}";
						var parent = track.Node < graph.Nodes.Count && graph.Nodes[track.Node].Parent is var pi and >= 0 && pi < graph.Nodes.Count ? graph.Nodes[pi].Name : "-";
						name = $"{name}<{parent}";
						var codec = data.IsStatic( 0, track.Node ) || data.IsAnimated( 0, track.Node ) || data.IsStatic( 1, track.Node ) || data.IsAnimated( 1, track.Node );
						var maxAngle = track.Rotations.Max( Angle );
						var maxMove = track.Translations.Max( t => t.Length() );
						var c = Math.Min( centre, track.Rotations.Length - 1 );
						centreFrames++;
						if ( Angle( track.Rotations[c] ) < 0.5f && track.Translations[c].Length() < 0.001f )
							centreIdentity++;
						line.Append( $" | {name}{(codec ? " (codec too)" : "")}: max {maxAngle:F1}deg {maxMove:F4}wu, centre {Angle( track.Rotations[c] ):F2}deg {Fmt( track.Translations[c] )}, f0 {Fmt( track.Rotations[0] )} {Fmt( track.Translations[0] )}" );
					}
					sb.AppendLine( line.ToString() );
				}
			}
		}

		var summary = $"animations {animations}, decoded {decoded}, with object-space nodes {withObjectSpace} ({seen.Count} unique), not on a new blend screen {notScreen}, centre frames near identity {centreIdentity}/{centreFrames}";
		output.WriteLine( summary );
		output.WriteLine( sb.ToString() );
		File.WriteAllText( @"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\animfn\objectspace-report.txt", summary + "\n" + sb );
	}

	[SkippableFact]
	public void InterpolatedObjectFunctions()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		var dir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( dir is null, "MCC haloreach maps not found" );

		var sb = new StringBuilder();
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var modes = new int[5];
		int functions = 0;
		using var store = new ResourceStore();
		foreach ( var path in Maps( dir ) )
		{
			using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
			if ( !cache.HasTags )
				continue;
			var l = cache.Layouts.ObjectDefinition;
			var e = l.Element( "functions" );
			foreach ( var tag in cache.Tags.Where( ObjectTag.IsObject ) )
			{
				var set = new ObjectFunctionSet( tag );
				functions += set.Functions.Count;
				var raw = tag.Data.Block( l.Offset( "functions" ), e.Size );
				var runtime = tag.Data.Count( 0xF8 );
				for ( var i = 0; i < raw.Count; i++ )
				{
					var f = raw[i];
					var interpolation = f.Block( 0x30, 0x18 );
					var ranged = f.StringId( 0x10 ) ?? "";
					if ( interpolation.Count == 0 && ranged.Length == 0 )
						continue;
					var key = $"{tag.Path}.{tag.Class}#{i}";
					if ( !seen.Add( key ) )
						continue;
					var line = $"{Path.GetFileNameWithoutExtension( path )} {key}: import '{f.StringId( 4 )}' export '{f.StringId( 8 )}' ranged '{ranged}' flags {f.I32( 0 ):X} runtime index {f.I32( 0x3C )} (object has {runtime})";
					foreach ( var p in interpolation )
					{
						var mode = p.I32( 0 );
						modes[Math.Clamp( mode, 0, 4 )]++;
						line += $" | mode {mode} travel {p.F32( 4 )} accel {p.F32( 8 )} k {p.F32( 0xC )} c {p.F32( 0x10 )} fraction {p.F32( 0x14 )}";
					}
					line += $" | parsed: {string.Join( ", ", set.Functions[i].Interpolation )}";
					sb.AppendLine( line );
				}
			}
		}

		var summary = $"functions {functions}, with interpolation or ranged name {seen.Count}; modes constant velocity {modes[0]}, linear acceleration {modes[1]}, damped spring {modes[2]}, fractional {modes[3]}, other {modes[4]}";
		output.WriteLine( summary );
		output.WriteLine( sb.ToString() );
		File.WriteAllText( @"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\animfn\functions-report.txt", summary + "\n" + sb );
	}

	// Poses spartans aim overlays over their base animations and measures b_r_grip's forward axis against each screen point, with slot 3 as Reach applies it, pre-multiplied, and ignored.
	[SkippableFact]
	public void ObjectSpaceGripDirection()
	{
		Skip.IfNot( Environment.GetEnvironmentVariable( "BLAM_MCC_TESTS" ) == "1", "set BLAM_MCC_TESTS=1" );
		var dir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( dir is null, "MCC haloreach maps not found" );
		var path = Path.Combine( dir, "20_sword_slayer.map" );
		Skip.IfNot( File.Exists( path ), "20_sword_slayer missing" );

		using var store = new ResourceStore();
		using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
		var hlmt = cache.Tags.Where( t => t.Class == ObjectModel.Class ).Select( t => new ModelTag( t ) )
			.First( m => m.Animation?.Path?.EndsWith( @"spartans\spartans", StringComparison.OrdinalIgnoreCase ) == true && m.RenderModel is not null );
		var model = new RenderModelTag( hlmt.RenderModel );
		var set = ModelAnimationSet.For( model, hlmt );
		var grip = model.Nodes.First( n => n.Name == "b_r_grip" ).Index;
		var sb = new StringBuilder();
		var totals = new double[3];
		var count = 0;
		foreach ( var (baseName, overlayName) in new[] {
			("combat:rifle:any:idle", "combat:rifle:aim_still_down"), ("combat:rifle:turn_right", "combat:rifle:aim_turn_right_up"), ("combat:rifle:turn_left", "combat:rifle:aim_turn_left_up"), ("combat:rifle:move_front_slow", "combat:rifle:aim_walk_front_up"), ("crouch:rifle:turn_left", "crouch:rifle:aim_turn_left_up"), ("crouch:rifle:turn_right", "crouch:rifle:aim_turn_right_up"),
			("combat:pistol:any:idle", "combat:pistol:aim_still_down"),
			("flight:rifle:any:idle", "flight:rifle:aim_still_up") } )
		{
			var overlay = set.Animations.FirstOrDefault( a => a.Name.EndsWith( overlayName, StringComparison.OrdinalIgnoreCase ) );
			var under = set.Animations.FirstOrDefault( a => a.Name.Equals( baseName, StringComparison.OrdinalIgnoreCase ) )
				?? set.Animations.FirstOrDefault( a => a.Name.Equals( baseName.Replace( ":any", "" ), StringComparison.OrdinalIgnoreCase ) );
			if ( overlay is null || under is null )
			{
				sb.AppendLine( $"{baseName} + {overlayName}: missing ({(under is null ? "base" : "overlay")})" );
				continue;
			}
			var data = overlay.Animation.Decode();
			if ( data.PoseOverlay is not { } mesh || data.ObjectSpace.Length == 0 )
				continue;
			var basePose = set.LocalPose( under, 0 );
			var centre = CentreFrame( data );
			var gunAtCentre = new (float Yaw, float Pitch)[3];
			var rows = new List<string>();
			var own = new double[3];
			var ownCount = 0;
			for ( var pass = 0; pass < 2; pass++ )
			{
				for ( var f = 0; f < Math.Min( mesh.Points.Length, overlay.Animation.FrameCount ); f++ )
				{
					if ( pass == 0 && f != centre )
						continue;
					var line = $"  f{f} point ({mesh.Points[f].Yaw:F3},{mesh.Points[f].Pitch:F3})";
					for ( var variant = 0; variant < 3; variant++ )
					{
						var gun = Forward( Pose( model, overlay, data, basePose, f, variant )[grip].Rotation );
						if ( pass == 0 )
						{
							gunAtCentre[variant] = gun;
							continue;
						}
						var dy = Wrap( gun.Yaw - gunAtCentre[variant].Yaw );
						var dp = gun.Pitch - gunAtCentre[variant].Pitch;
						var error = Math.Sqrt( Square( dy - mesh.Points[f].Yaw ) + Square( dp - mesh.Points[f].Pitch ) );
						if ( MathF.Abs( mesh.Points[f].Pitch ) < 1.5f )
						{
							totals[variant] += error;
							own[variant] += error;
						}
						line += $" | {Variants[variant]} gun delta ({dy:F3},{dp:F3}) err {error:F3}";
					}
					if ( pass == 1 && MathF.Abs( mesh.Points[f].Pitch ) < 1.5f )
						ownCount++;
					if ( pass == 1 )
					{
						count += MathF.Abs( mesh.Points[f].Pitch ) < 1.5f ? 1 : 0;
						rows.Add( line );
					}
				}
			}
			sb.AppendLine( $"{under.Name} + {overlay.Name} (centre f{centre}), mean error off the poles: " + string.Join( ", ", Enumerable.Range( 0, 3 ).Select( v => $"{Variants[v]} {own[v] / Math.Max( 1, ownCount ):F4}" ) ) );
			rows.ForEach( r => sb.AppendLine( r ) );
		}

		var summary = $"grip forward vs screen point, mean error rad over {count} points off the pitch poles: " + string.Join( ", ", Enumerable.Range( 0, 3 ).Select( v => $"{Variants[v]} {totals[v] / Math.Max( 1, count ):F4}" ) );
		output.WriteLine( summary );
		output.WriteLine( sb.ToString() );
		File.WriteAllText( @"C:\Users\smile4\Desktop\sbox-blam-mount\scratch\animfn\grip-direction-report.txt", summary + "\n" + sb );
		Assert.True( totals[0] < totals[1] && totals[0] < totals[2], summary );
	}

	static readonly string[] Variants = ["reach", "pre-multiplied", "no slot 3"];

	// The overlay frame over a base pose in model space; variant 0 applies slot 3 to the pre-overlay model-space pose then re-parents, 1 pre-multiplies its rotation, 2 ignores it.
	static (Quaternion Rotation, Vector3 Translation)[] Pose( RenderModelTag model, RenderModelAnimation overlay, AnimationData data, NodePose[] basePose, int frame, int variant )
	{
		var before = ModelAnimationSet.ToModelSpace( model, basePose );
		var local = (NodePose[])basePose.Clone();
		for ( var n = 0; n < Math.Min( data.NodeCount, overlay.NodeOfAnimationNode.Length ); n++ )
		{
			var node = overlay.NodeOfAnimationNode[n];
			if ( node < 0 )
				continue;
			var r = data.Rotation( n, frame );
			var t = data.Translation( n, frame );
			local[node] = new NodePose( r is { } dr ? Quaternion.Normalize( local[node].Rotation * dr ) : local[node].Rotation, t is { } dt ? local[node].Translation + dt : local[node].Translation, local[node].Scale );
		}
		if ( variant == 2 )
			return ModelAnimationSet.ToModelSpace( model, local );

		var targets = new Dictionary<int, (Quaternion Rotation, Vector3 Translation)>();
		foreach ( var track in data.ObjectSpace )
		{
			var node = track.Node < overlay.NodeOfAnimationNode.Length ? overlay.NodeOfAnimationNode[track.Node] : -1;
			if ( node < 0 )
				continue;
			var (r, t) = before[node];
			var dr = track.Rotations[Math.Min( frame, track.Rotations.Length - 1 )];
			var dt = track.Translations[Math.Min( frame, track.Translations.Length - 1 )];
			targets[node] = (Quaternion.Normalize( variant == 0 ? r * dr : dr * r ), t + dt);
		}

		var world = new (Quaternion Rotation, Vector3 Translation)[local.Length];
		for ( var i = 0; i < world.Length; i++ )
		{
			var parent = model.Nodes[i].Parent;
			if ( targets.TryGetValue( i, out var target ) )
			{
				world[i] = target;
				continue;
			}
			if ( parent < 0 || parent >= i )
			{
				world[i] = (local[i].Rotation, local[i].Translation);
				continue;
			}
			var (pr, pt) = world[parent];
			world[i] = (Quaternion.Normalize( pr * local[i].Rotation ), pt + Vector3.Transform( local[i].Translation, pr ));
		}
		return world;
	}

	static (float Yaw, float Pitch) Forward( Quaternion q )
	{
		var f = Vector3.Transform( Vector3.UnitX, q );
		return (MathF.Atan2( f.Y, f.X ), MathF.Asin( Math.Clamp( f.Z, -1, 1 ) ));
	}

	static float Wrap( float a ) => a > MathF.PI ? a - 2 * MathF.PI : a < -MathF.PI ? a + 2 * MathF.PI : a;
	static double Square( double v ) => v * v;

	// The frame of the pose mesh point nearest (0, 0), the screen's centre.
	static int CentreFrame( AnimationData data )
	{
		if ( data.PoseOverlay is not { Points.Length: > 0 } mesh )
			return 0;
		var best = 0;
		for ( var i = 1; i < mesh.Points.Length; i++ )
		{
			if ( mesh.Points[i].Yaw * mesh.Points[i].Yaw + mesh.Points[i].Pitch * mesh.Points[i].Pitch < mesh.Points[best].Yaw * mesh.Points[best].Yaw + mesh.Points[best].Pitch * mesh.Points[best].Pitch )
				best = i;
		}
		return best;
	}

	static float Angle( Quaternion q ) => 2 * MathF.Acos( Math.Clamp( MathF.Abs( q.W ), 0, 1 ) ) * 180 / MathF.PI;
	static string Fmt( Vector3 v ) => $"({v.X:F3},{v.Y:F3},{v.Z:F3})";
	static string Fmt( Quaternion q ) => $"[{q.X:F3},{q.Y:F3},{q.Z:F3},{q.W:F3}]";
}
