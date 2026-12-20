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

// Audits Reach particle property inputs 18-27 across all installed Reach caches and checks evaluation parity.
[Trait( "Category", "Mcc" ), Collection( Tier2Settings.Collection )]
public sealed class ReachParticleInputsTests( ITestOutputHelper output )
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

	sealed class InputStats
	{
		public int ActiveInput, ActiveRange, ActiveMod;
		public readonly HashSet<string> Prt3Tags = new( StringComparer.OrdinalIgnoreCase );
		public readonly HashSet<string> EffeTags = new( StringComparer.OrdinalIgnoreCase );
		public readonly HashSet<string> PmovTags = new( StringComparer.OrdinalIgnoreCase );
		public readonly HashSet<string> Maps = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, int> ByProperty = new( StringComparer.OrdinalIgnoreCase );
	}

	[SkippableFact]
	public void ReachParticleInputs18Through27EvaluateCleanlyAcrossAllMaps()
	{
		var stats = new InputStats[Gen3ParticleInputs.Count];
		for ( var i = 0; i < stats.Length; i++ )
			stats[i] = new InputStats();

		var sampleInputs = new float[Gen3ParticleInputs.Count];
		Gen3ParticleInputs.WriteSystem( sampleInputs, isReach: true, 0.5f, 0.5f, 0.25f, 0.5f, 0.6f, 0.8f, 1f, 10f, 1f, 1f, 0.5f );
		Gen3ParticleInputs.WriteParticle( sampleInputs, isReach: true, 0.5f, 0.1f, 0.25f, 0.5f, 0.2f, 0.4f, 0.6f, 0.8f, 0.15f, 0.35f, 0.55f, 0.75f, speed: 5f, simA: 0.4f, simB: 0.6f );

		void Record( string map, string kind, string tagPath, string propName, ParticleProperty prop )
		{
			if ( prop is null || prop.IsEmpty )
				return;

			var evaluated = prop.Evaluate( sampleInputs, 0 );
			Assert.True( float.IsFinite( evaluated ), $"{map} {kind}:{tagPath}.{propName} evaluated to {evaluated}" );

			var fn = prop.Function;
			void Hit( int idx, bool isActive, string slot )
			{
				if ( !isActive || idx < 0 || idx >= stats.Length )
					return;
				var s = stats[idx];
				if ( slot == "in" ) s.ActiveInput++;
				else if ( slot == "rng" ) s.ActiveRange++;
				else s.ActiveMod++;

				s.Maps.Add( map );
				if ( kind == "prt3" ) s.Prt3Tags.Add( tagPath );
				else if ( kind == "effe" ) s.EffeTags.Add( tagPath );
				else s.PmovTags.Add( tagPath );

				var key = $"{kind}.{propName}({slot})";
				s.ByProperty[key] = s.ByProperty.GetValueOrDefault( key ) + 1;
			}

			Hit( (int)prop.Input, fn.Type != Gen3Function.Constant, "in" );
			Hit( (int)prop.Range, fn.IsRange, "rng" );
			if ( prop.Modifier != 0 )
				Hit( (int)prop.ModifierInput, true, "mod" );
		}

		var mapCount = 0;
		using var store = new ResourceStore();
		foreach ( var path in ReachMaps() )
		{
			using var cache = CacheFile.Open( path, Gen3Game.HaloReach, store );
			if ( !cache.HasTags )
				continue;
			mapCount++;
			var mapName = Path.GetFileNameWithoutExtension( path );

			foreach ( var tag in cache.TagsOf( "prt3" ) )
			{
				var prt = new ParticleTag( tag );
				Record( mapName, "prt3", tag.Path, "AspectRatio", prt.AspectRatio );
				Record( mapName, "prt3", tag.Path, "Color", prt.Color );
				Record( mapName, "prt3", tag.Path, "Intensity", prt.Intensity );
				Record( mapName, "prt3", tag.Path, "Alpha", prt.Alpha );
				Record( mapName, "prt3", tag.Path, "FrameIndex", prt.FrameIndex );
				Record( mapName, "prt3", tag.Path, "AnimationRate", prt.AnimationRate );
				Record( mapName, "prt3", tag.Path, "PaletteAnimation", prt.PaletteAnimation );
			}

			foreach ( var tag in cache.TagsOf( "effe" ) )
			{
				var eff = new EffectTag( tag );
				foreach ( var ev in eff.Events )
				{
					foreach ( var sys in ev.ParticleSystems )
					{
						foreach ( var em in sys.Emitters )
						{
							Record( mapName, "effe", tag.Path, "Offset", em.Offset );
							Record( mapName, "effe", tag.Path, "Direction", em.Direction );
							Record( mapName, "effe", tag.Path, "EmissionRadius", em.EmissionRadius );
							Record( mapName, "effe", tag.Path, "EmissionAngle", em.EmissionAngle );
							Record( mapName, "effe", tag.Path, "EmissionAxisAngle", em.EmissionAxisAngle );
							Record( mapName, "effe", tag.Path, "StartingCount", em.StartingCount );
							Record( mapName, "effe", tag.Path, "MaximumCount", em.MaximumCount );
							Record( mapName, "effe", tag.Path, "EmissionRate", em.EmissionRate );
							Record( mapName, "effe", tag.Path, "Lifespan", em.Lifespan );
							Record( mapName, "effe", tag.Path, "SelfAcceleration", em.SelfAcceleration );
							Record( mapName, "effe", tag.Path, "InitialVelocity", em.InitialVelocity );
							Record( mapName, "effe", tag.Path, "Rotation", em.Rotation );
							Record( mapName, "effe", tag.Path, "RotationRate", em.RotationRate );
							Record( mapName, "effe", tag.Path, "ParticleSize", em.ParticleSize );
							Record( mapName, "effe", tag.Path, "Scale", em.Scale );
							Record( mapName, "effe", tag.Path, "Tint", em.Tint );
							Record( mapName, "effe", tag.Path, "Alpha", em.Alpha );
							Record( mapName, "effe", tag.Path, "AlphaBlackPoint", em.AlphaBlackPoint );

							foreach ( var mov in em.Movements )
							{
								foreach ( var (pid, prop) in mov.Parameters )
									Record( mapName, "effe", tag.Path, $"Mov({mov.Type},{pid})", prop );
							}
						}
					}
				}
			}

			foreach ( var tag in cache.TagsOf( "pmov" ) )
			{
				var pm = new ParticleMovementTag( tag );
				foreach ( var mov in pm.Movements )
				{
					foreach ( var (pid, prop) in mov.Parameters )
						Record( mapName, "pmov", tag.Path, $"Mov({mov.Type},{pid})", prop );
				}
			}
		}

		var sb = new StringBuilder();
		sb.AppendLine( $"Reach maps scanned: {mapCount}" );
		for ( var i = 18; i < Gen3ParticleInputs.Count; i++ )
		{
			var s = stats[i];
			sb.AppendLine( $"Input {i}: active in={s.ActiveInput} rng={s.ActiveRange} mod={s.ActiveMod} | prt3={s.Prt3Tags.Count} effe={s.EffeTags.Count} pmov={s.PmovTags.Count} maps={s.Maps.Count}" );
		}
		output.WriteLine( sb.ToString() );

		Assert.True( mapCount > 0 );
		Assert.True( stats[18].EffeTags.Count >= 4 );
		Assert.True( stats[20].Prt3Tags.Count >= 7 );
		Assert.True( stats[22].Prt3Tags.Count > 0 && stats[25].Prt3Tags.Count > 0 );
		Assert.True( stats[26].EffeTags.Count > 0 && stats[27].EffeTags.Count > 0 );
	}
}
