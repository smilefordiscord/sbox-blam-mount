using System;
using Halo2.Data;
using HaloShared;

namespace Halo2.Combat;

// Halo 2's contrails (ContrailSystemBase).
public sealed class ContrailSystem : ContrailSystemBase {
	public ContrailSystem( Scene scene ) : base( scene, "Halo2.Contrails" ) { }

	public static ContrailSystem Get( Scene scene ) => scene?.GetSystem<ContrailSystem>();
}

// Halo 2's contrail definitions: the tag document and the mount's material, both needed.
public static class ContrailDefinitions {
	static readonly Dictionary<string, ContrailDefinition> Cache = new();

	// Null when the mount has no tag document or material for it.
	public static ContrailDefinition Get( string contrailPath ) {
		if ( string.IsNullOrEmpty( contrailPath ) ) return null;
		contrailPath = contrailPath.Replace( '\\', '/' );
		if ( Cache.TryGetValue( contrailPath, out var cached ) && (cached is null || cached.Material.IsValid) ) return cached;

		var tag = HaloDataStore.Tag<ContrailTag>( contrailPath );
		var material = ContrailDefinition.LoadMaterial( HaloMountCheck.Mount, $"mount://{HaloMountCheck.Ident}/{HaloEffects.WithoutExtension( contrailPath )}__contrail.vmat" );
		var definition = tag is { PointStates.Count: > 0, PointGenerationRate: > 0 } && material is not null ? new ContrailDefinition { Tag = tag, Material = material } : null;
		if ( definition is not null || HaloDataStore.IsAvailable ) Cache[contrailPath] = definition;
		return definition;
	}
}

// A contrail an object carries: its tag and its marker at the default pose, in inches from the object's origin.
// The tracer is the projectile's first contrail attachment, which Halo leaves off shots that aren't tracers.
public sealed record ContrailAttachment( string Contrail, Vector3 Position, bool Tracer );

// Halo's contrails are drawn by ContrailSystem from their tags, not by the trail renderers the mount's prefabs carry.
// The prefabs still say where each one is: a child tagged halo_contrail per marker instance.
public static class ContrailAttachments {
	const string ContrailTag = "halo_contrail";

	sealed class TagFile {
		public List<AttachmentData> Attachments { get; set; } = new();
	}

	sealed class AttachmentData {
		public string Type { get; set; }
	}

	static readonly Dictionary<string, List<ContrailAttachment>> Cache = new();

	// The contrails of an object's prefab, in prefab order.
	public static List<ContrailAttachment> For( string objectPath, PrefabFile prefab ) {
		if ( string.IsNullOrEmpty( objectPath ) || prefab is null ) return new();
		if ( Cache.TryGetValue( objectPath, out var cached ) ) return cached;

		var doc = HaloDataStore.Tag<TagFile>( objectPath );
		var tracer = doc?.Attachments.FirstOrDefault( x => x.Type?.EndsWith( ".cont" ) ?? false )?.Type;

		var list = new List<ContrailAttachment>();
		var root = SceneUtility.GetPrefabScene( prefab );
		foreach ( var child in root.GetAllObjects( false ).Where( x => x.Tags.Has( ContrailTag ) ) ) {
			// The mount's contrail material is "<contrail tag>__contrail.vmat".
			var material = child.GetComponent<TrailRenderer>( true )?.Texturing.Material?.ResourcePath;
			const string suffix = "__contrail.vmat";
			var prefix = $"mount://{HaloMountCheck.Ident}/";
			if ( material is null || !material.StartsWith( prefix ) || !material.EndsWith( suffix ) ) continue;

			var contrail = $"{material[prefix.Length..^suffix.Length]}.cont";
			var position = root.WorldTransform.PointToLocal( child.WorldPosition );
			list.Add( new ContrailAttachment( contrail, position, contrail == tracer ) );
		}

		// Cached only once the document has loaded.
		if ( doc is not null ) Cache[objectPath] = list;
		return list;
	}

	// Removes the prefab's own trail renderers from a spawned copy.
	public static void Strip( GameObject go ) {
		foreach ( var contrail in go.GetAllObjects( false ).Where( x => x.Tags.Has( ContrailTag ) ).ToList() )
			contrail.Destroy();
	}
}
