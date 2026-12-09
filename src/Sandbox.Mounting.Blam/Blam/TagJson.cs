using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Blam;

// What every game's JSON documents (game.json, hud.json, maps/<map>.json, tags/...) are built with.
public static class TagJson
{
	// Compact, with the same light escaping as Indented (animation frame documents).
	public static readonly JsonWriterOptions Compact = new() { Encoder = TagJsonWriter.Indented.Encoder };

	// A document as write writes it, indented.
	public static byte[] Write( Action<Utf8JsonWriter> write ) => Write( write, TagJsonWriter.Indented );

	public static byte[] Write( Action<Utf8JsonWriter> write, JsonWriterOptions options )
	{
		using var stream = new MemoryStream();
		using ( var json = new Utf8JsonWriter( stream, options ) )
			write( json );

		return stream.ToArray();
	}

	// Copies a JSON value written earlier into the document; going through JsonDocument re-indents it to its place.
	public static void WriteRaw( Utf8JsonWriter json, byte[] value )
	{
		using var document = JsonDocument.Parse( value );
		document.RootElement.WriteTo( json );
	}

	// A property holding a value written earlier, or null.
	public static void WriteRawProperty( Utf8JsonWriter json, string name, byte[] value )
	{
		json.WritePropertyName( name );
		if ( value is null )
			json.WriteNullValue();
		else
			WriteRaw( json, value );
	}

	// Where a tag's document goes: tags/weapons/pistol/pistol.weap.json.
	public static string TagPath( ITagEntry tag ) => $"tags/{TagJsonWriter.TagName( tag )}.json";
}

// The sections of a document that gathers tags from several maps (game.json, hud.json): each section holds a tag once, under its name, in the order found.
public sealed class TagJsonSections
{
	readonly Dictionary<string, Section> _sections = new();

	// The section with this name, created empty when first asked for.
	public Section Get( string name ) => _sections.TryGetValue( name, out var section ) ? section : _sections[name] = new Section();

	// Writes a section as an object of tag name: value, empty if nothing was added to it.
	public void Write( Utf8JsonWriter json, string name )
	{
		json.WriteStartObject( name );
		if ( _sections.TryGetValue( name, out var section ) )
		{
			foreach ( var (key, value) in section.Entries )
			{
				json.WritePropertyName( key );
				TagJson.WriteRaw( json, value );
			}
		}
		json.WriteEndObject();
	}

	public sealed class Section
	{
		readonly HashSet<string> _keys = new();
		public List<(string Key, byte[] Value)> Entries { get; } = new();

		public bool Has( ITagEntry tag ) => _keys.Contains( TagJsonWriter.TagName( tag ) );

		// Adds a tag's value unless the section has the tag already.
		public void Add( ITagEntry tag, byte[] value )
		{
			var key = TagJsonWriter.TagName( tag );
			if ( _keys.Add( key ) )
				Entries.Add( (key, value) );
		}
	}
}

// The tags a mount serves as tags/<path>.<class>.json, by path: a tag comes from the first map that has it, unless a later preferred (multiplayer or shared) map has it too.
public sealed class TagJsonIndex
{
	readonly Dictionary<string, (string MapPath, uint TagId, bool Preferred)> _tags = new( StringComparer.OrdinalIgnoreCase );

	public IEnumerable<(string Path, string MapPath, uint TagId)> Tags
	{
		get
		{
			foreach ( var (path, (mapPath, tagId, _)) in _tags )
				yield return (path, mapPath, tagId);
		}
	}

	// Notes a tag of a map: its document comes from this map if no map has given it yet, or only a less preferred one has.
	public void Add( ITagEntry tag, uint tagId, string mapPath, bool preferred )
	{
		var path = TagJson.TagPath( tag );
		if ( !_tags.TryGetValue( path, out var found ) || (preferred && !found.Preferred) )
			_tags[path] = (mapPath, tagId, preferred);
	}
}
