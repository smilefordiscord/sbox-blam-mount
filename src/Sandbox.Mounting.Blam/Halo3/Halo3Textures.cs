using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// Registers every bitmap of a map's bitmap tags as mount://<ident>/<tag path>[_<index>].vtex (MccMount.TextureName).
// Cube maps are cube textures, arrays texture arrays; BitmapTextureLoader.Create still makes one array layer on request.
static class Halo3Textures
{
	// Reads tag data only (bitm, zone and play tags), never a page: mounting runs this over every map.
	public static void Register( MountContext context, CacheFile cache, HashSet<string> registered )
	{
		var availability = BitmapAvailability.For( cache );
		foreach ( var tag in cache.TagsOf( "bitm" ) )
		{
			if ( string.IsNullOrEmpty( tag.Path ) || tag.Address == 0 )
				continue;

			var data = tag.Data;
			if ( data.IsNull )
				continue;

			var imageCount = global::Blam.Halo3.Tags.BitmapTag.ImageCount( data );
			if ( imageCount <= 0 )
				continue;

			// Skip duplicate bitmaps before parsing BitmapTag or checking resource availability.
			var basePath = Halo3Mount.ResourcePath( tag.Path );
			var allRegistered = true;
			for ( var i = 0; i < imageCount; i++ )
			{
				var key = i == 0 ? $"{basePath}.vtex" : $"{basePath}_{i}.vtex";
				if ( !registered.Contains( key ) )
				{
					allRegistered = false;
					break;
				}
			}
			if ( allRegistered )
				continue;

			foreach ( var image in new BitmapTag( tag ).Images )
			{
				if ( image.Width <= 0 || image.Height <= 0 )
					continue;

				var name = image.Index == 0 ? basePath : $"{basePath}_{image.Index}";
				var key = $"{name}.vtex";
				if ( registered.Contains( key ) )
					continue;

				// Images whose pixels this map doesn't have are left for a later map that does.
				var state = availability.Check( image, out var interop );
				if ( state is not (BitmapState.Available or BitmapState.MissingHighRes) || !BitmapUpload.IsSupported( interop.Type, interop.Format ) )
					continue;

				registered.Add( key );
				context.Add( ResourceType.Texture, name, new BitmapTextureLoader( cache.FilePath, tag.Id, image.Index ) );
			}
		}
	}

	// The registered texture of one image of a bitmap tag; an error texture if no map has its pixels.
	public static Texture Load( TagEntry bitmapTag, int index = 0 ) => Gen3Mount.Of( bitmapTag.Cache ) is { } mount ? Texture.Load( mount.TexturePath( bitmapTag.Path, index ) ) : null;

	// Whether MCC samples the image through an sRGB view (s&box leaves that to the shader: SrgbRead, or decode in the shader).
	public static bool IsSrgb( TagEntry bitmapTag, int index = 0 )
	{
		var images = new BitmapTag( bitmapTag ).Images;
		return index >= 0 && index < images.Count && images[index].IsSrgb;
	}

	// Decodes one image straight from its cache file, outside the resource system (e.g. a map's own copy of a tag).
	public static Texture Create( TagEntry bitmapTag, int index = 0, string name = null ) =>
		BitmapTextureLoader.Create( BitmapPixels.Read( new BitmapTag( bitmapTag ).Images[index] ), BitmapTextureKind.Default, 0, name ?? Halo3Mount.TextureName( bitmapTag.Path, index ) );
}
