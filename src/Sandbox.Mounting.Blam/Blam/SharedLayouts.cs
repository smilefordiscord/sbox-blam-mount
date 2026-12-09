namespace Blam;

// Layouts and option lists that are the same in every game that has them.
public static class SharedLayouts
{
	public static string[] Noise => field ??= ["silent", "medium", "loud", "shout", "quiet"];

	public static string[] HudMessagingFlags => field ??= ["use text from string list instead", "override default color", "width offset is absolute icon width"];

	public static TagStruct HudButtonIcon => field ??= new TagStruct( "hud globals button icon", 0x10 )
		.Index( 0x0, "sequence index" )
		.Int16( 0x2, "width offset" )
		.Point2Int( 0x4, "offset from reference corner" )
		.ColorArgbInt( 0x8, "override icon color" )
		.Int8( 0xC, "frame rate" )
		.Flags8( 0xD, "flags", HudMessagingFlags )
		.Index( 0xE, "text index" );

	public static TagStruct BitmapSprite => field ??= new TagStruct( "bitmap sprite", 0x20 )
		.Index( 0x0, "bitmap index" )
		.Float( 0x8, "left" )
		.Float( 0xC, "right" )
		.Float( 0x10, "top" )
		.Float( 0x14, "bottom" )
		.Point2( 0x18, "registration point" );
}
