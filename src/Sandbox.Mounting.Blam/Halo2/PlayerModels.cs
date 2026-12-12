using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

// Every Halo 2 biped model with a human-like skeleton as a player model: players/<model>.vmdl refitted onto s&box's human skeleton, and players/<model>.clothing wearing it.
static class PlayerModels
{
	public const string Folder = "players";

	static readonly global::Blam.TagClass BipedClass = new( "bipd" );

	// Readable names for well-known bipeds; the rest are titled after their render model tag.
	static readonly Dictionary<string, string> Titles = new( StringComparer.OrdinalIgnoreCase )
	{
		["masterchief"] = "Master Chief",
		["masterchief_mp"] = "Spartan",
		["dervish"] = "Arbiter",
		["elite"] = "Elite",
		["elite_mp"] = "Elite (Multiplayer)",
		["elite_ranger"] = "Elite Ranger",
		["heretic"] = "Heretic Elite",
		["heretic_leader"] = "Heretic Leader",
		["brute"] = "Brute",
		["brute_tartarus"] = "Tartarus",
		["marine"] = "Marine",
		["marine_female"] = "Marine (Female)",
		["marine_massive"] = "Marine (Heavy)",
		["odst"] = "ODST",
		["johnson"] = "Sergeant Johnson",
		["miranda"] = "Miranda Keyes",
		["lord_hood"] = "Lord Hood",
		["cortana"] = "Cortana",
		["floodcombat_human"] = "Flood Combat Form",
		["floodcombat_elite"] = "Flood Combat Elite",
		["prophet_truth"] = "Prophet of Truth",
		["prophet_mercy"] = "Prophet of Mercy",
		["prophet_minor"] = "Prophet Minor",
	};

	public static string ModelName( string biped ) => $"{Folder}/{biped}";
	public static string ClothingName( string biped ) => $"{Folder}/{biped}.clothing";

	public static string Title( string biped ) => Titles.TryGetValue( biped, out var title )
		? title
		: string.Join( ' ', biped.Split( ['_', ' '], StringSplitOptions.RemoveEmptyEntries ).Select( w => char.ToUpperInvariant( w[0] ) + w[1..] ) );

	public static void Register( MountContext context, string ident, CacheFile cache, HashSet<string> registered )
	{
		foreach ( var tag in cache.Tags )
		{
			if ( tag.Class != BipedClass || tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) || !ObjectTag.IsObject( tag ) )
				continue;

			var obje = new ObjectTag( tag );
			if ( obje.Model is not { Address: not 0 } hlmtTag || hlmtTag.Class != ModelTag.Class || string.IsNullOrEmpty( hlmtTag.Path ) )
				continue;

			var hlmt = new ModelTag( hlmtTag );
			if ( hlmt.RenderModel is not { Address: not 0 } modeTag || modeTag.Class != RenderModelTag.Class || string.IsNullOrEmpty( modeTag.Path ) )
				continue;

			// One per render model: bipeds sharing one (multiplayer/campaign clones, cinematic variants) would only repeat it.
			var biped = System.IO.Path.GetFileName( Halo2Mount.ResourcePath( modeTag.Path ) );
			if ( string.IsNullOrEmpty( biped ) || registered.Contains( ModelName( biped ) ) )
				continue;

			try
			{
				if ( !PlayerBody.CanFit( new RenderModelTag( modeTag ).Nodes.Select( n => n.Name ) ) )
					continue;
			}
			catch
			{
				continue;
			}

			registered.Add( ModelName( biped ) );
			var ownerCache = hlmtTag.Cache?.FilePath ?? cache.FilePath;
			context.Add( ResourceType.Model, ModelName( biped ), new PlayerModelLoader( ownerCache, hlmtTag.Id, obje.DefaultVariant ) );
			context.Add( ResourceType.GameResource, ClothingName( biped ), new PlayerClothingLoader( Title( biped ), $"mount://{ident}/{ModelName( biped )}.vmdl" ) );

			// Sergeant Johnson is a named variant of the marine hlmt in Halo 2.
			if ( string.Equals( biped, "marine", StringComparison.OrdinalIgnoreCase )
				&& !registered.Contains( ModelName( "johnson" ) )
				&& hlmt.Variants.Any( v => string.Equals( v.Name, "johnson", StringComparison.OrdinalIgnoreCase ) ) )
			{
				registered.Add( ModelName( "johnson" ) );
				context.Add( ResourceType.Model, ModelName( "johnson" ), new PlayerModelLoader( ownerCache, hlmtTag.Id, "johnson" ) );
				context.Add( ResourceType.GameResource, ClothingName( "johnson" ), new PlayerClothingLoader( Title( "johnson" ), $"mount://{ident}/{ModelName( "johnson" )}.vmdl" ) );
			}
		}
	}
}

// A Halo 2 biped's model refitted as a player model, built on the main thread like Halo CE's.
sealed class PlayerModelLoader( string mapPath, uint hlmtTagId, string defaultVariant ) : Halo2Loader
{
	protected override bool BuildsOnMainThread => true;

	protected override object Load()
	{
		var cache = Host.GetCache( mapPath );
		var tag = cache.GetTag( hlmtTagId );
		if ( tag is null || tag.Class != ModelTag.Class )
			return null;

		var hlmt = new ModelTag( tag );
		if ( hlmt.RenderModel is not { Address: not 0 } renderModel || renderModel.Class != RenderModelTag.Class )
			return null;

		try
		{
			return RenderModelBuilder.BuildPlayer( Path, new RenderModelTag( renderModel ), hlmt, Halo2Mount.WorldScale, Host.Logger, defaultVariant );
		}
		catch ( Exception e )
		{
			Host.Logger.Warning( e, $"Couldn't build player model {tag}: {e.Message}" );
			return null;
		}
	}
}

// The player model as something to wear: it replaces the body and takes no other clothing.
sealed class PlayerClothingLoader( string title, string model ) : Halo2Loader
{
	protected override object Load() => new Clothing
	{
		Title = $"{title} (Halo 2)",
		Type = Clothing.ClothingType.PlayerModel,
		BodyModel = model,
		AllowedSlots = Clothing.Slots.None,
	};
}
