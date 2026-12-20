using System;
using System.Collections.Generic;
using System.Linq;
using static Blam.TagJson;

namespace Blam.Halo3.TagData;

// Halo 3 tag data as JSON documents in the shape the Halo CE and Halo 2 mounts write them: one document per tag, game.json and hud.json.
public static class TagExport
{
	// The sections of game.json, each every tag of a class in the maps.
	static readonly (string Section, TagClass Class)[] GameSections =
	[
		("Weapons", new( "weap" )),
		("Projectiles", new( "proj" )),
		("DamageEffects", new( "jpt!" )),
		("Equipment", new( "eqip" )),
		("Bipeds", new( "bipd" )),
		("Vehicles", new( "vehi" )),
	];

	static readonly (string Section, TagClass Class)[] HudSections =
	[
		("ChudDefinitions", new( "chdt" )),
	];

	// True if Tag can write this tag.
	public static bool CanExport( TagEntry tag ) => !string.IsNullOrEmpty( tag.Path ) && tag.Address != 0 && tag.Cache.Layouts.For( tag ) is not null;

	// A tag as JSON, all of the fields in its layout.
	public static byte[] Tag( TagEntry tag )
	{
		var layout = tag.Cache.Layouts.For( tag ) ?? throw new ArgumentException( $"{tag} can't be exported", nameof( tag ) );
		return Write( json => new TagJsonWriter<TagEntry>( new CacheTagSource( tag.Cache ) ).WriteTag( json, tag, layout ) );
	}

	// Every weapon, projectile, damage effect, equipment and biped of the maps, the first map with a tag providing it.
	public static byte[] Game( IEnumerable<CacheFile> maps ) => Gather( maps, GameSections );

	// Every chud definition (weapon, unit and equipment HUDs) of the maps, the first map with a tag providing it.
	public static byte[] Hud( IEnumerable<CacheFile> maps ) => Gather( maps, HudSections );

	// The player's footstep sounds (see MaterialEffectSounds): the material effects of the first player representation's biped with some (campaign and multiplayer Chief share one), or null for none.
	public static List<Dictionary<string, string>> PlayerFootsteps( CacheFile cache )
	{
		if ( cache.Globals is not { } globals )
			return null;

		var data = new CacheTagSource( cache );
		var representations = cache.Layouts.Globals.Field( "player representation" );
		var unit = representations.Struct.Offset( "third person unit" );
		var materialEffects = cache.Layouts.ObjectDefinition.Offset( "material effects" );
		foreach ( var representation in data.BlockElements( data.TagAddress( globals ) + (uint)representations.Offset, representations.Struct.Size ) )
		{
			if ( data.Reference( representation + (uint)unit ) is TagEntry { Address: not 0 } biped
				&& data.Reference( data.TagAddress( biped ) + (uint)materialEffects ) is TagEntry { Address: not 0 } foot )
				return MaterialEffectSounds.Read( data, foot, cache.Layouts.MaterialEffects );
		}

		return null;
	}

	static byte[] Gather( IEnumerable<CacheFile> maps, (string Section, TagClass Class)[] classes )
	{
		var sections = new TagJsonSections();
		var mapNames = new List<string>();
		var game = Gen3Game.Halo3;
		foreach ( var cache in maps )
		{
			game = cache.Game;
			mapNames.Add( cache.Name );
			var writer = new TagJsonWriter<TagEntry>( new CacheTagSource( cache ) );
			foreach ( var (name, tagClass) in classes )
			{
				var section = sections.Get( name );
				foreach ( var tag in cache.Tags.Where( t => t.Class == tagClass && CanExport( t ) ) )
				{
					if ( !section.Has( tag ) )
						section.Add( tag, Write( json => writer.WriteTag( json, tag, cache.Layouts.For( tag ) ) ) );
				}
			}
		}

		return Write( json =>
		{
			json.WriteStartObject();
			json.WriteString( "Source", $"{game.Title} (MCC), read from the installed maps by the {game.Ident} mount" );
			json.WriteStartArray( "Maps" );
			foreach ( var name in mapNames )
				json.WriteStringValue( name );
			json.WriteEndArray();

			foreach ( var (name, _) in classes )
				sections.Write( json, name );

			json.WriteEndObject();
		} );
	}
}
