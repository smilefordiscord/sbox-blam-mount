using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Every Halo 3 biped model with a human-like skeleton as a player model: players/<model>.vmdl refitted onto s&box's human skeleton, and players/<model>.clothing wearing it.
// Campaign maps strip geometry for unused models, so Find collects every map's copy and Register orders live geometry first, then the most variants, then map order (matching Halo3Models).
sealed class PlayerModels
{
	public const string Folder = "players";

	// Readable names for well-known Halo 3 bipeds; the rest are titled after their render model tag.
	static readonly Dictionary<string, string> Titles = new( StringComparer.OrdinalIgnoreCase )
	{
		["masterchief"] = "Master Chief",
		["mp_masterchief"] = "Spartan",
		["dervish"] = "Arbiter",
		["elite"] = "Elite",
		["mp_elite"] = "Elite (Multiplayer)",
		["marine"] = "Marine",
		["marine_female"] = "Marine (Female)",
		["odst"] = "ODST",
		["johnson"] = "Sergeant Johnson",
		["miranda"] = "Miranda Keyes",
		["lord_hood"] = "Lord Hood",
		["cortana"] = "Cortana",
		["cortana_near_death"] = "Cortana (Damaged)",
		["brute"] = "Brute",
		["jackal"] = "Jackal",
		["crewman"] = "Crewman",
		["civilian_fem"] = "Civilian (Female)",
		["worker"] = "Worker",
		["truth"] = "Prophet of Truth",
		["truth_hologram"] = "Prophet of Truth (Hologram)",
		["floodcombat_human"] = "Flood Combat Form",
		["floodcombat_brute"] = "Flood Combat Brute",
		["floodcombat_elite"] = "Flood Combat Elite",
	};

	sealed record Source( string MapPath, uint HlmtTagId, string DefaultVariant, bool Live, int Variants, int Order );

	readonly Dictionary<string, List<Source>> _bipeds = new( StringComparer.OrdinalIgnoreCase );
	int _order;

	public static string ModelName( string biped ) => $"{Folder}/{biped}";
	public static string ClothingName( string biped ) => $"{Folder}/{biped}.clothing";

	public static string Title( string biped ) => Titles.TryGetValue( biped, out var title )
		? title
		: string.Join( ' ', biped.Split( ['_', ' '], StringSplitOptions.RemoveEmptyEntries ).Select( w => char.ToUpperInvariant( w[0] ) + w[1..] ) );

	// Collects candidate bipeds from a map (reads only tag data, no resource pages).
	public void Find( CacheFile cache )
	{
		foreach ( var tag in cache.TagsOf( "bipd" ) )
		{
			if ( tag.Address == 0 || string.IsNullOrEmpty( tag.Path ) || !ObjectTag.IsObject( tag ) )
				continue;

			var obje = new ObjectTag( tag );
			if ( obje.Model is not { Address: not 0 } hlmtTag || string.IsNullOrEmpty( hlmtTag.Path ) )
				continue;

			var hlmt = new ModelTag( hlmtTag );
			if ( hlmt.RenderModel is not { Address: not 0 } modeTag || string.IsNullOrEmpty( modeTag.Path ) )
				continue;

			var biped = System.IO.Path.GetFileName( Halo3Mount.ResourcePath( modeTag.Path ) );
			if ( string.IsNullOrEmpty( biped ) )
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

			var live = cache.Resources.Get( modeTag.Data.U32( RenderGeometry.RenderModelOffset + 0x7C ) ) is not null;
			AddSource( biped, new Source( cache.FilePath, hlmtTag.Id, obje.DefaultVariant, live, hlmt.VariantCount, _order++ ) );

			// Sergeant Johnson is a named variant of the marine hlmt in Halo 3.
			if ( string.Equals( biped, "marine", StringComparison.OrdinalIgnoreCase )
				&& new ObjectModel( hlmtTag ).Variants.Any( v => string.Equals( v.Name, "johnson", StringComparison.OrdinalIgnoreCase ) ) )
			{
				AddSource( "johnson", new Source( cache.FilePath, hlmtTag.Id, "johnson", live, hlmt.VariantCount, _order++ ) );
			}
		}
	}

	void AddSource( string biped, Source source )
	{
		if ( !_bipeds.TryGetValue( biped, out var sources ) )
			_bipeds[biped] = sources = new();
		sources.Add( source );
	}

	public void Register( MountContext context, string ident )
	{
		foreach ( var (biped, sources) in _bipeds )
		{
			var ordered = sources
				.OrderByDescending( s => s.Live )
				.ThenByDescending( s => s.Variants )
				.ThenBy( s => s.Order )
				.Select( s => (s.MapPath, s.HlmtTagId, s.DefaultVariant) )
				.ToList();

			context.Add( ResourceType.Model, ModelName( biped ), new PlayerModelLoader( ordered ) );
			context.Add( ResourceType.GameResource, ClothingName( biped ), new PlayerClothingLoader( Title( biped ), $"mount://{ident}/{ModelName( biped )}.vmdl" ) );
		}
	}
}

// A Halo 3 biped's model refitted as a player model, trying maps with live geometry first on the main thread.
sealed class PlayerModelLoader( IReadOnlyList<(string MapPath, uint HlmtTagId, string DefaultVariant)> sources ) : Halo3Loader
{
	protected override bool BuildsOnMainThread => true;

	protected override object Load()
	{
		foreach ( var (mapPath, hlmtTagId, defaultVariant) in sources )
		{
			var tag = Host.GetCache( mapPath ).GetTag( hlmtTagId );
			if ( tag is null )
				continue;

			var hlmt = new ModelTag( tag );
			if ( hlmt.RenderModel is not { } renderModel )
				continue;

			try
			{
				if ( RenderModelBuilder.BuildPlayer( Path, new RenderModelTag( renderModel ), hlmt, Halo3Mount.WorldScale, Host.Logger, defaultVariant ) is { } built )
					return built;
			}
			catch ( Exception e )
			{
				Host.Logger.Warning( e, $"Couldn't build player model {tag}: {e.Message}" );
			}
		}

		return null;
	}
}

// The player model as something to wear: it replaces the body and takes no other clothing.
sealed class PlayerClothingLoader( string title, string model ) : Halo3Loader
{
	protected override object Load() => new Clothing
	{
		Title = $"{title} (Halo 3)",
		Type = Clothing.ClothingType.PlayerModel,
		BodyModel = model,
		AllowedSlots = Clothing.Slots.None,
	};
}
