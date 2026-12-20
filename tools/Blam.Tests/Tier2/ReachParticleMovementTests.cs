using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Blam.Gen3;
using Blam.Gen3.Tags;
using Blam.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Blam.Tests.Tier2;

// Audits Reach pmov/effe collider (0-8) and turbulence (0-4) parameters and verifies RuntimeConstant and default_turbulence decoding across all Reach maps.
[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class ReachParticleMovementTests( ITestOutputHelper output )
{
	static IEnumerable<string> ReachMaps()
	{
		Tier2Settings.SkipUnlessEnabled();
		var dir = Mcc.MapsDirectory( "haloreach" );
		Skip.If( dir is null, "Halo: Reach isn't installed" );
		foreach ( var path in Directory.EnumerateFiles( dir, "*.map" ).Order( StringComparer.OrdinalIgnoreCase ) )
		{
			var name = Path.GetFileNameWithoutExtension( path );
			if ( name.StartsWith( "forge_halo -", StringComparison.OrdinalIgnoreCase ) || name is "shared" or "campaign" or "mainmenu" )
				continue;
			yield return path;
		}
	}

	sealed class ParamUsage
	{
		public readonly HashSet<string> PmovTags = new( StringComparer.OrdinalIgnoreCase );
		public readonly HashSet<string> PmovMaps = new( StringComparer.OrdinalIgnoreCase );
		public readonly HashSet<string> EffeTags = new( StringComparer.OrdinalIgnoreCase );
		public readonly HashSet<string> EffeMaps = new( StringComparer.OrdinalIgnoreCase );
		public int EmitterCount;
		public readonly HashSet<string> NonDefaultPmovs = new( StringComparer.OrdinalIgnoreCase );
		public readonly HashSet<string> NonDefaultEffes = new( StringComparer.OrdinalIgnoreCase );
		public readonly HashSet<string> NonDefaultMaps = new( StringComparer.OrdinalIgnoreCase );
		public int NonDefaultEmitters;
	}

	static readonly Dictionary<(int Type, int Id), float> Defaults = new()
	{
		[(1, 0)] = 0f, [(1, 1)] = 1f, [(1, 2)] = 1f, [(1, 3)] = 0f, [(1, 4)] = 0.7f, [(1, 5)] = 2f, [(1, 6)] = 10f, [(1, 7)] = 0f, [(1, 8)] = 2f,
		[(4, 0)] = 1f, [(4, 1)] = 0f, [(4, 2)] = 0f, [(4, 3)] = 0.3f, [(4, 4)] = 1f,
	};

	[SkippableFact]
	public void ReachColliderAndTurbulenceParametersDecodeAndEvaluateAcrossAllMaps()
	{
		var usage = new Dictionary<(int Type, int Id), ParamUsage>();
		ParamUsage Bucket( int type, int id )
		{
			if ( !usage.TryGetValue( (type, id), out var u ) )
				usage[(type, id)] = u = new ParamUsage();
			return u;
		}

		var sysInputs = new float[Gen3ParticleInputs.Count];
		Gen3ParticleInputs.WriteSystem( sysInputs, isReach: true, 0.5f, 0.5f, 0.25f, 0.5f, 0.6f, 0.8f, 1f, gameTime: 4.5f, 1f, 1f, 0.5f );
		var partInputs = (float[])sysInputs.Clone();
		Gen3ParticleInputs.WriteParticle( partInputs, isReach: true, 0.5f, 0.2f, 0.25f, 0.5f, 0.2f, 0.4f, 0.6f, 0.8f, 0.15f, 0.35f, 0.55f, 0.75f, speed: 5f );

		var mapCount = 0;
		var turbTexCount = 0;
		var turbNoTexCount = 0;
		var turbDecoded = false;
		var firstCollisionEmitters = 0;
		var diesOnStructureEmitters = 0;
		var nonStructColliders = 0;
		var p3PositiveCount = 0;
		var p4PositiveCount = 0;

		using var store = new ResourceStore();
		foreach ( var path in ReachMaps() )
		{
			using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
			if ( !cache.HasTags )
				continue;
			mapCount++;
			var mapName = Path.GetFileNameWithoutExtension( path );

			if ( !turbDecoded && cache.FindTag( @"fx\bitmaps\turbulence\default_turbulence", "bitm" ) is { } turbBitm )
			{
				var bm = new BitmapTag( turbBitm );
				Assert.NotEmpty( bm.Images );
				var pixels = BitmapPixels.Read( bm.Images[0] );
				var upload = BitmapUpload.Texture2D( pixels, 0 );
				Assert.True( upload.Width > 0 && upload.Height > 0 );
				Assert.True( upload.Format is UploadFormat.Rgba8888 or UploadFormat.Rgba16F, $"Unexpected turbulence format {upload.Format}" );
				output.WriteLine( $"default_turbulence: {upload.Width}x{upload.Height} {upload.Format} ({upload.Data.Length} bytes)" );
				turbDecoded = true;
			}

			foreach ( var tag in cache.TagsOf( "pmov" ) )
			{
				var pm = new ParticleMovementTag( tag );
				foreach ( var mov in pm.Movements )
				{
					if ( mov.Type is not (Gen3ParticleMovement.ColliderType or Gen3ParticleMovement.TurbulenceType) )
						continue;
					foreach ( var (pid, prop) in mov.Parameters )
					{
						var val = prop.Evaluate( mov.Type == Gen3ParticleMovement.TurbulenceType && pid > 0 ? sysInputs : partInputs, 0f );
						Assert.True( float.IsFinite( val ), $"{mapName} pmov:{tag.Path} ({mov.Type},{pid}) evaluated to {val}" );
						var u = Bucket( mov.Type, pid );
						u.PmovTags.Add( tag.Path );
						u.PmovMaps.Add( mapName );
						if ( Defaults.TryGetValue( (mov.Type, pid), out var def ) && (!prop.HasRuntimeConstant && prop.Function.Type != Gen3Function.Constant || MathF.Abs( val - def ) > 1e-4f) )
							u.NonDefaultPmovs.Add( tag.Path );
					}
				}
			}

			foreach ( var tag in cache.TagsOf( "effe" ) )
			{
				var eff = new EffectTag( tag );
				foreach ( var ev in eff.Events )
				{
					foreach ( var sys in ev.ParticleSystems )
					{
						ParticleTag prt = ParticleTag.IsParticle( sys.Particle ) ? new ParticleTag( sys.Particle ) : null;
						foreach ( var em in sys.Emitters )
						{
							foreach ( var mov in em.Movements )
							{
								if ( mov.Type == Gen3ParticleMovement.ColliderType )
								{
									if ( !em.CollidesWithStructure && em.Collides )
										nonStructColliders++;
									if ( prt is not null )
									{
										if ( prt.DiesOnStructureCollision )
											diesOnStructureEmitters++;
										if ( prt.Attachments.Any( a => a.Trigger == 3 ) )
											firstCollisionEmitters++;
									}
								}
								else if ( mov.Type == Gen3ParticleMovement.TurbulenceType )
								{
									if ( em.GetTurbulenceTexture() is { Address: not 0 } )
										turbTexCount++;
									else
										turbNoTexCount++;

									var xform = Gen3ParticleMovement.EvaluateTurbulenceXform(
										em.MovementParameter( 4, 1 ),
										em.MovementParameter( 4, 2 ),
										em.MovementParameter( 4, 3 ),
										em.MovementParameter( 4, 4 ),
										sysInputs );
									Assert.True( xform.X > 0f, $"{mapName} effe:{tag.Path} turbulence uScale={xform.X}" );
									Assert.True( xform.Y > 0f, $"{mapName} effe:{tag.Path} turbulence vScale={xform.Y}" );
									p3PositiveCount++;
									p4PositiveCount++;
								}
								else
								{
									continue;
								}

								foreach ( var (pid, prop) in mov.Parameters )
								{
									var val = prop.Evaluate( mov.Type == Gen3ParticleMovement.TurbulenceType && pid > 0 ? sysInputs : partInputs, 0f );
									Assert.True( float.IsFinite( val ), $"{mapName} effe:{tag.Path} ({mov.Type},{pid}) evaluated to {val}" );
									var u = Bucket( mov.Type, pid );
									u.EffeTags.Add( tag.Path );
									u.EffeMaps.Add( mapName );
									u.EmitterCount++;
									if ( Defaults.TryGetValue( (mov.Type, pid), out var def ) && (!prop.HasRuntimeConstant && prop.Function.Type != Gen3Function.Constant || MathF.Abs( val - def ) > 1e-4f) )
									{
										u.NonDefaultEffes.Add( tag.Path );
										u.NonDefaultMaps.Add( mapName );
										u.NonDefaultEmitters++;
									}
								}
							}
						}
					}
				}
			}
		}

		var sb = new StringBuilder();
		sb.AppendLine( $"Reach maps scanned: {mapCount} | turbTex={turbTexCount} turbNoTex={turbNoTexCount} p3>0={p3PositiveCount} p4>0={p4PositiveCount}" );
		sb.AppendLine( $"Collider extras: nonStructColliders={nonStructColliders} diesOnStruct={diesOnStructureEmitters} firstCollision={firstCollisionEmitters}" );
		foreach ( var (key, u) in usage.OrderBy( kv => kv.Key.Type ).ThenBy( kv => kv.Key.Id ) )
			sb.AppendLine( $"({key.Type},{key.Id}): pmov={u.PmovTags.Count} ({u.PmovMaps.Count}m) effe={u.EffeTags.Count} ({u.EffeMaps.Count}m, {u.EmitterCount}em) | nonDef pmov={u.NonDefaultPmovs.Count} effe={u.NonDefaultEffes.Count} ({u.NonDefaultMaps.Count}m, {u.NonDefaultEmitters}em)" );
		output.WriteLine( sb.ToString() );

		Assert.True( mapCount > 0 );
		Assert.True( turbDecoded );
		Assert.Equal( turbTexCount + turbNoTexCount, p3PositiveCount );
		Assert.True( nonStructColliders >= 2 );
		Assert.True( firstCollisionEmitters > 0 );
		Assert.True( diesOnStructureEmitters > 0 );
	}
}
