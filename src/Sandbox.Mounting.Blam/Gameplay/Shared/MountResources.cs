using System;

namespace HaloShared;

// Turns a game's tag paths into the resource paths its mount registers them under; each game's HaloResources derives from this.
public abstract class MountResources<TGame> where TGame : IHaloGame {
	protected MountResources() { }

	// "weapons/pistol/fp/fp.mod2" -> "mount://haloce/weapons/pistol/fp/fp.vmdl".
	public static string ModelPath( string tagPath ) => Mounted( tagPath, ".vmdl" );

	// The mount's "_perm" variant, drawing every part with that bitmap index; 0 is the plain model.
	public static string ModelPath( string tagPath, int shaderPermutation ) =>
		shaderPermutation > 0 ? Mounted( tagPath, $"_perm{shaderPermutation}.vmdl" ) : ModelPath( tagPath );

	// The mount's sound event for a sound tag; it picks a random permutation.
	public static string SoundPath( string tagPath ) => Mounted( tagPath, ".sound" );

	public static string TexturePath( string bitmapPath ) => Mounted( bitmapPath, ".vtex" );

	public static string MapScene( string mapName ) => $"mount://{TGame.Ident}/maps/{mapName}.scene";

	static string Mounted( string tagPath, string extension ) => MountResources.Mounted( TGame.Ident, tagPath, extension );

	// Null if the mount isn't enabled or doesn't have the model.
	public static Model LoadModel( string tagPath ) => MountResources.LoadModel( TGame.Ident, tagPath );

	public static bool MountHas( string mountPath ) => MountResources.MountHas( TGame.Ident, mountPath );

	// Puts a Halo model on a renderer, glass included, and returns the model it got or null.
	// The mount splits a model with transparent glass into "__body", "__glass_tint" and "__glass_reflect" parts.
	// The glass parts go on child renderers of the same kind, bone merged when skinned.
	public static Model SetModelWithGlass( ModelRenderer renderer, string tagPath ) => SetMountedModelWithGlass( renderer, ModelPath( tagPath ) );

	public static Model SetMountedModelWithGlass( ModelRenderer renderer, string vmdlPath ) {
		if ( !renderer.IsValid() ) return null;
		foreach ( var old in renderer.GameObject.Children.Where( x => x.Name.StartsWith( "glass " ) ).ToList() )
			old.Destroy();

		if ( vmdlPath is null || !vmdlPath.EndsWith( ".vmdl" ) ) return null;
		var stem = vmdlPath[..^".vmdl".Length];

		var bodyPath = $"{stem}__body.vmdl";
		if ( !MountHas( bodyPath ) ) {
			var model = Sandbox.Model.Load( vmdlPath );
			if ( model is null || model.IsError ) return null;
			renderer.Model = model;
			return model;
		}

		// Prepare the split body and glass parts in parallel on workers while the main thread builds each one.
		using var prewarm = Sandbox.Mounting.Blam.ModelPrewarm.Start( [bodyPath, $"{stem}__glass_tint.vmdl", $"{stem}__glass_reflect.vmdl"] );

		var body = Sandbox.Model.Load( bodyPath );
		if ( body is null || body.IsError ) return null;
		renderer.Model = body;

		foreach ( var part in new[] { "glass_tint", "glass_reflect" } ) {
			var glass = Sandbox.Model.Load( $"{stem}__{part}.vmdl" );
			if ( glass is null || glass.IsError ) continue;

			var go = renderer.Scene.CreateLocalObject( $"glass {part}", TGame.LocalObjectsStayBehind );
			go.SetParent( renderer.GameObject, false );
			go.LocalTransform = Transform.Zero;
			ModelRenderer child;
			if ( renderer is SkinnedModelRenderer skinned ) {
				var s = go.AddComponent<SkinnedModelRenderer>();
				s.UseAnimGraph = false;
				s.BoneMergeTarget = skinned;
				child = s;
			}
			else {
				child = go.AddComponent<ModelRenderer>();
			}
			child.Model = glass;
			child.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
		return body;
	}

	// Shows or hides a renderer's glass parts, as for a held weapon in first person.
	public static void SetGlassVisible( ModelRenderer renderer, bool visible ) {
		if ( !renderer.IsValid() ) return;
		foreach ( var child in renderer.GameObject.Children )
			if ( child.Name.StartsWith( "glass " ) ) child.Enabled = visible;
	}

	// Sets object function A to D (0 to 1) on a renderer and its glass, for the mount shader's gauges, glows and meters.
	// A negative value restores the baked rest look.
	public static void SetFunction( ModelRenderer renderer, char function, float value ) {
		if ( !renderer.IsValid() ) return;
		var name = $"HaloFunction{function}";
		renderer.Attributes.Set( name, value );
		foreach ( var child in renderer.GameObject.Children )
			if ( child.Name.StartsWith( "glass " ) && child.GetComponent<ModelRenderer>() is { } glass )
				glass.Attributes.Set( name, value );
	}

	// Sets change color A to D on a renderer and its glass, which the mount's shaders tint by.
	public static void SetChangeColor( ModelRenderer renderer, char color, Color value ) {
		if ( !renderer.IsValid() ) return;
		var name = $"HaloChangeColor{color}";
		var rgb = new Vector3( value.r, value.g, value.b );
		renderer.Attributes.Set( name, rgb );
		foreach ( var child in renderer.GameObject.Children )
			if ( child.Name.StartsWith( "glass " ) && child.GetComponent<ModelRenderer>() is { } glass )
				glass.Attributes.Set( name, rgb );
	}

	// Shows one choice of a mount model's body group, which is a Halo region's permutation.
	// Runtime-built models get all-ones part masks, so ModelRenderer.SetBodyGroup would draw every choice at once.
	// Their meshes use one bit per choice through the parts in order, e.g. Warthog barrels 0-1, tires 2-3.
	public static void SetBodyGroup( ModelRenderer renderer, string part, int choice ) {
		var model = renderer?.Model;
		if ( model is null ) return;

		var bit = 0;
		foreach ( var body in model.Parts.All ) {
			var count = body.Choices.Count;
			if ( body.Name == part ) {
				if ( choice < 0 || choice >= count || bit + count > 64 ) return;
				var partMask = (count == 64 ? ulong.MaxValue : (1UL << count) - 1) << bit;
				renderer.BodyGroups = (renderer.BodyGroups & ~partMask) | (1UL << (bit + choice));
				return;
			}
			bit += count;
		}
	}

	// Turns off every body group but the named ones.
	public static void HideBodyGroupsExcept( ModelRenderer renderer, params string[] keep ) {
		var model = renderer?.Model;
		if ( model is null ) return;

		var bit = 0;
		foreach ( var body in model.Parts.All ) {
			var count = body.Choices.Count;
			if ( !keep.Contains( body.Name ) && bit + count <= 64 )
				renderer.BodyGroups &= ~((count == 64 ? ulong.MaxValue : (1UL << count) - 1) << bit);
			bit += count;
		}
	}
}

// The same resource paths for a game a component names at run time by its mount ident (its GameIdent).
public static class MountResources {
	// "objects/weapons/rifle/battle_rifle/battle_rifle.hlmt" -> "mount://<ident>/objects/weapons/rifle/battle_rifle/battle_rifle.vmdl".
	public static string ModelPath( string ident, string tagPath ) => Mounted( ident, tagPath, ".vmdl" );

	public static string Mounted( string ident, string tagPath, string extension ) {
		if ( string.IsNullOrEmpty( tagPath ) ) return null;

		var path = tagPath.Replace( '\\', '/' );
		var dot = path.LastIndexOf( '.' );
		if ( dot > path.LastIndexOf( '/' ) )
			path = path[..dot];

		return $"mount://{ident}/{path}{extension}";
	}

	// Null if the mount isn't enabled or doesn't have the model.
	public static Model LoadModel( string ident, string tagPath ) {
		var path = ModelPath( ident, tagPath );
		if ( path is null ) return null;

		var model = Sandbox.Model.Load( path );
		return model is null || model.IsError ? null : model;
	}

	public static bool MountHas( string ident, string mountPath ) {
		try { return Sandbox.Mounting.Directory.Get( ident )?.GetByPath( mountPath ) is not null; }
		catch { return false; }
	}
}

public static class LocalObjects {
	public const string Tag = "halo_local";

	// An object that exists only on this machine, like effects, view models and corpses.
	// Never networked, and tagged so the map loader knows it isn't part of the level.
	// stayBehind also marks it NotNetworked so a host handoff doesn't copy it (IHaloGame.LocalObjectsStayBehind).
	public static GameObject CreateLocalObject( this Scene scene, string name, bool stayBehind = true ) {
		var go = scene.CreateObject();
		go.Name = name;
		if ( stayBehind ) {
			go.MakeLocal();
		}
		else {
			go.NetworkMode = NetworkMode.Never;
			go.Tags.Add( Tag );
		}
		return go;
	}

	public static void MakeLocal( this GameObject go ) {
		go.KeepOffNetwork();
		go.Tags.Add( Tag );
	}

	// A host handoff copies the old host's NetworkMode.Never objects into the new host's scene; NotNetworked ones stay behind.
	public static void KeepOffNetwork( this GameObject go ) {
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotNetworked;
	}
}

public static class HostObjects {
	// Spawns an object the host runs for everyone, owned by the host.
	// A host migration hands it to the new host; by default the engine deletes it along with the old host.
	public static void NetworkSpawnForHost( this GameObject go ) {
		var options = NetworkSpawnOptions.Default;
		options.Owner = Connection.Local;
		options.OrphanedMode = NetworkOrphaned.Host;
		go.NetworkSpawn( options );
	}
}
