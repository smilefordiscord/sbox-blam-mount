using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halo2Bitmaps = Blam.Halo2.Tags.BitmapTag;
using Halo2Cache = Blam.Halo2.CacheFile;
using Halo2Textures = Blam.Halo2.TextureFile;
using Halo2Upload = Blam.Halo2.BitmapUpload;

namespace Blam.Halo3;

public readonly record struct HighResScopePixels( int Width, int Height, byte[] Rgba );

// Halo 3 ships Bungie's half-size/DXT5 scope bitmaps (e.g. 123x121 battle_rifle_scope and
// 128x128 battle_rifle_scope_elements). The same MCC install's Halo 2 shared.map holds the
// original uncompressed 2x A8R8G8B8 artwork for the Battle Rifle, Sniper Rifle and Carbine
// scopes. Read them once when Halo 2 is installed and fall back to Halo 3's own bitmaps otherwise.
public sealed class HighResScopes
{
	public readonly record struct Mapping( string Halo3Path, int Halo3Sequence, string Halo2Path, int Halo2Image, bool Flip180, int Pad );

	static readonly Mapping[] Halo3Mappings =
	[
		new( @"ui\chud\bitmaps\scopes\battle_rifle_scope", 0, @"ui\hud\bitmaps\new_hud\scope_masks\battle_rifle_scope_mask", 0, Flip180: true, Pad: 0 ),
		new( @"ui\chud\bitmaps\scopes\battle_rifle_scope_elements", 0, @"ui\hud\bitmaps\new_hud\scope_masks\battle_rifle_scope_mask", 1, Flip180: false, Pad: 8 ),
		new( @"ui\chud\bitmaps\scopes\battle_rifle_scope_elements", 1, @"ui\hud\bitmaps\new_hud\scope_masks\battle_rifle_scope_mask", 2, Flip180: false, Pad: 8 ),
		new( @"ui\chud\bitmaps\scopes\battle_rifle_scope_elements", 2, @"ui\hud\bitmaps\new_hud\scope_masks\battle_rifle_scope_mask", 3, Flip180: false, Pad: 8 ),
		new( @"ui\chud\bitmaps\scopes\sniper_rifle_scope", 0, @"ui\hud\bitmaps\new_hud\scope_masks\sniper_rifle_scope_mask", 0, Flip180: true, Pad: 0 ),
		new( @"ui\chud\bitmaps\scopes\carbine_scope", 0, @"ui\hud\bitmaps\new_hud\scope_masks\carbine_scope_mask", 0, Flip180: true, Pad: 0 ),
	];

	// Halo 3's scopes, the ones Halo 2 has originals of.
	public static IReadOnlyList<Mapping> Halo3 => Halo3Mappings;

	readonly Dictionary<(string Path, int Sequence), HighResScopePixels> _sprites = new( KeyComparer.Instance );

	sealed class KeyComparer : IEqualityComparer<(string Path, int Sequence)>
	{
		public static readonly KeyComparer Instance = new();
		public bool Equals( (string Path, int Sequence) a, (string Path, int Sequence) b ) =>
			a.Sequence == b.Sequence && string.Equals( a.Path, b.Path, StringComparison.OrdinalIgnoreCase );
		public int GetHashCode( (string Path, int Sequence) k ) =>
			HashCode.Combine( StringComparer.OrdinalIgnoreCase.GetHashCode( k.Path ?? "" ), k.Sequence );
	}

	public int Count => _sprites.Count;

	public static HighResScopes LoadFromMcc( string mccDirectory, IReadOnlyList<Mapping> mappings = null )
	{
		mappings ??= Halo3Mappings;
		var scopes = new HighResScopes();
		if ( mappings.Count == 0 || string.IsNullOrEmpty( mccDirectory ) )
			return scopes;

		var h2Maps = Path.Combine( mccDirectory, "halo2", "h2_maps_win64_dx11" );
		var sharedPath = Path.Combine( h2Maps, "shared.map" );
		var texturesPath = Path.Combine( h2Maps, "textures.dat" );
		if ( !File.Exists( sharedPath ) || !File.Exists( texturesPath ) )
			return scopes;

		try
		{
			using var cache = Halo2Cache.Open( sharedPath );
			using var textures = new Halo2Textures( texturesPath );
			var byPath = new Dictionary<string, Halo2Bitmaps>( StringComparer.OrdinalIgnoreCase );
			foreach ( var tag in cache.Tags )
			{
				if ( tag.Class == Halo2Bitmaps.Class && !string.IsNullOrEmpty( tag.Path ) && tag.Address != 0
					&& mappings.Any( m => string.Equals( m.Halo2Path, tag.Path, StringComparison.OrdinalIgnoreCase ) ) )
					byPath.TryAdd( tag.Path, new Halo2Bitmaps( tag ) );
			}

			foreach ( var m in mappings )
			{
				if ( !byPath.TryGetValue( m.Halo2Path, out var bitm ) || m.Halo2Image >= bitm.Bitmaps.Count )
					continue;
				var image = bitm.Bitmaps[m.Halo2Image];
				if ( !Halo2Upload.IsSupported( image ) )
					continue;
				var raw = textures.Read( image.PixelDataOffset, image.PixelDataSize );
				var rgba = Halo2Upload.TopLevelRgba( image, raw );
				if ( rgba is null || rgba.Length < image.Width * image.Height * 4 )
					continue;

				var transformed = Transform( rgba, image.Width, image.Height, m.Flip180, m.Pad, out var w, out var h );
				scopes._sprites[(m.Halo3Path, m.Halo3Sequence)] = new HighResScopePixels( w, h, transformed );
			}
		}
		catch
		{
			// Optional enhancement: missing or incompatible Halo 2 files fall back to Halo 3's own scope bitmaps.
		}

		return scopes;
	}

	public bool TryGet( string halo3BitmapPath, int sequence, out HighResScopePixels pixels )
	{
		if ( string.IsNullOrEmpty( halo3BitmapPath ) )
		{
			pixels = default;
			return false;
		}
		return _sprites.TryGetValue( (halo3BitmapPath, sequence), out pixels );
	}

	static byte[] Transform( byte[] src, int sw, int sh, bool flip180, int pad, out int dw, out int dh )
	{
		dw = sw + pad * 2;
		dh = sh + pad * 2;
		var dst = new byte[dw * dh * 4];
		for ( var sy = 0; sy < sh; sy++ )
		{
			var dy = (flip180 ? sh - 1 - sy : sy) + pad;
			for ( var sx = 0; sx < sw; sx++ )
			{
				var dx = (flip180 ? sw - 1 - sx : sx) + pad;
				var si = (sy * sw + sx) * 4;
				var di = (dy * dw + dx) * 4;
				// These scope masks and elements are pure black (chud_simple colours 0) modulated by alpha.
				dst[di] = 0;
				dst[di + 1] = 0;
				dst[di + 2] = 0;
				dst[di + 3] = src[si + 3];
			}
		}
		return dst;
	}
}
