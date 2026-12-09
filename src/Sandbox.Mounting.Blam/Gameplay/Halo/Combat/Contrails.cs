using System;
using Halo.Data;
using HaloShared;

namespace Halo.Combat;

// Halo CE's contrails (ContrailSystemBase).
public sealed class ContrailSystem : ContrailSystemBase {
	public ContrailSystem( Scene scene ) : base( scene, "Halo.Contrails" ) { }

	public static ContrailSystem Get( Scene scene ) => scene?.GetSystem<ContrailSystem>();
}

// Halo CE's contrail definitions, from the tag documents, or the look of the mount's trail renderer without one.
public static class ContrailDefinitions {
	static readonly Dictionary<string, ContrailDefinition> Cache = new();

	// Null when the mount has neither the document nor a trail renderer to fall back on.
	public static ContrailDefinition Get( string contrailPath, TrailRenderer fallback ) {
		if ( string.IsNullOrEmpty( contrailPath ) ) return null;
		contrailPath = contrailPath.Replace( '\\', '/' );
		if ( Cache.TryGetValue( contrailPath, out var cached ) && (cached is not null || fallback is null) ) return cached;

		var definition = new ContrailDefinition { Path = contrailPath, Tag = HaloDataStore.Tag<ContrailTag>( contrailPath ) };
		var stem = HaloEffects.WithoutExtension( contrailPath );
		definition.Material = fallback?.Texturing.Material ?? ContrailDefinition.LoadMaterial( HaloMountCheck.Mount, $"mount://haloce/{stem}__contrail.vmat" );

		if ( definition.Tag is null || definition.Tag.PointStates.Count == 0 || definition.Tag.PointGenerationRate <= 0 ) {
			definition.Tag = null;
			if ( fallback is null || fallback.LifeTime <= 0 ) {
				Cache[contrailPath] = null;
				return null;
			}

			Log.Warning( $"No contrail document mount://haloce/tags/{contrailPath}.json: drawing {contrailPath} from its trail renderer's averaged look" );
			definition.FallbackWidth = fallback.Width;
			definition.FallbackColor = fallback.Color;
			definition.FallbackLife = fallback.LifeTime;
			definition.FallbackUnitsPerTexture = fallback.Texturing.WorldSpace && fallback.Texturing.UnitsPerTexture > 0 ? fallback.Texturing.UnitsPerTexture : 100;
		}

		if ( definition.Material is null ) return null;

		Cache[contrailPath] = definition;
		return definition;
	}
}

// An object's contrail attachment from its tag document. Position is the marker at the default pose, in inches.
public sealed record ContrailAttachment( int Index, string Contrail, string PrefabChild, Vector3 Position, bool Tracer );

public static class ContrailAttachments {
	sealed class TagFile {
		public List<AttachmentData> Attachments { get; set; } = new();
		public PrefabData AttachmentsPrefab { get; set; }
	}

	sealed class AttachmentData {
		public string Type { get; set; }
		public string Marker { get; set; }
	}

	sealed class PrefabData {
		public List<ChildData> Children { get; set; } = new();
	}

	sealed class ChildData {
		public string Name { get; set; }
		public string Kind { get; set; }
		public int? Attachment { get; set; }
		public float[] Position { get; set; }
	}

	static readonly Dictionary<string, List<ContrailAttachment>> Cache = new();

	// In attachment order. The first is the projectile's tracer, which Halo strips from shots that aren't tracers.
	public static List<ContrailAttachment> For( string objectPath ) {
		if ( string.IsNullOrEmpty( objectPath ) ) return new();
		if ( Cache.TryGetValue( objectPath, out var cached ) ) return cached;

		var list = new List<ContrailAttachment>();
		var doc = HaloDataStore.Tag<TagFile>( objectPath );
		if ( doc?.Attachments is { } attachments ) {
			for ( var i = 0; i < attachments.Count; i++ ) {
				var type = attachments[i].Type;
				if ( type is null || !type.EndsWith( ".cont" ) ) continue;

				var child = doc.AttachmentsPrefab?.Children?.FirstOrDefault( x => x.Attachment == i && x.Kind == "contrail" );
				var position = child?.Position is { Length: > 2 } p ? HaloUnits.ToWorld( p ) : Vector3.Zero;
				list.Add( new ContrailAttachment( i, type, child?.Name, position, list.Count == 0 ) );
			}
		}

		// Cached only once the document has loaded.
		if ( doc is not null ) Cache[objectPath] = list;
		return list;
	}
}
