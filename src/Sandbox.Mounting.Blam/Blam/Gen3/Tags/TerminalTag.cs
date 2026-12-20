using System;
using System.Collections.Generic;
using System.Linq;

namespace Blam.Gen3.Tags;

// A Reach Data Pad or Vault terminal's authored strings and activation sound, read from its term and unic tags.
public sealed record TerminalData( string TagName, string Action, string ActivationSound, IReadOnlyList<string> Pages );

// Reads Reach terminal (term) tags: action string +0x204, activation sound +0x20C, unic string list +0x22C, pages block +0x23C (0x8: unk, image, string_id).
public static class TerminalTag
{
	public static readonly TagClass Class = new( "term" );

	public static TerminalData ReadReach( TagEntry tag )
	{
		if ( tag is not { Address: not 0 } || tag.Class != Class )
			return null;

		var d = tag.Data;
		var action = d.StringId( 0x204 ) ?? "";
		var sound = d.Reference( 0x20C )?.Path;
		var unic = d.Reference( 0x22C );
		var pages = new List<string>();
		if ( unic is { Address: not 0 } )
		{
			var strings = tag.Cache.GetUnicodeStrings( unic, 0x2C );
			var byId = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
			foreach ( var (id, text) in strings )
			{
				if ( !string.IsNullOrEmpty( id ) )
					byId.TryAdd( id, text );
			}
			foreach ( var page in d.Block( 0x23C, 8 ) )
			{
				var sid = page.StringId( 4 );
				if ( !string.IsNullOrEmpty( sid ) && byId.TryGetValue( sid, out var text ) )
					pages.Add( CleanText( text ) );
			}
			if ( pages.Count == 0 )
			{
				foreach ( var (_, text) in strings )
					pages.Add( CleanText( text ) );
			}
		}

		var name = tag.Path;
		var slash = name.LastIndexOfAny( ['\\', '/'] );
		if ( slash >= 0 ) name = name[(slash + 1)..];
		return new TerminalData( name, action, sound, pages );
	}

	static string CleanText( string raw ) => raw
		.Replace( "\r\n", "\n" )
		.Replace( "\r", "\n" )
		.Trim();
}
