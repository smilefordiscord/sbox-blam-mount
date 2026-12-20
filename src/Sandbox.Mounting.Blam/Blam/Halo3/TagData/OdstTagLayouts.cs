namespace Blam.Halo3.TagData;

// ODST's exported layouts: Halo 3's, with the object tags and globals moved by ODST's offsets and the structs ODST changed (docs/odst/README.md).
public sealed class OdstTagLayouts( TagLayouts halo3, Gen3Offsets offsets ) : TagLayouts
{
	// Attachments gained a flags field at the start, and the change colour became a byte with flags after it.
	TagStruct ObjectAttachment => field ??= new TagStruct( "object attachment", 0x24 )
		.Reference( 0x4, "type" )
		.StringId( 0x14, "marker" )
		.Enum8( 0x18, "change color", ["none", "primary", "secondary", "tertiary", "quaternary"] )
		.StringId( 0x1C, "primary scale" )
		.StringId( 0x20, "secondary scale" );

	public override TagStruct ObjectDefinition => field ??= halo3.ObjectDefinition.Moved( 0x108, offsets.Object.Object, ObjectAttachment );
	public override TagStruct Item => field ??= halo3.Item.Moved( 0x19C, offsets.Object.Object, ObjectAttachment );
	public override TagStruct Equipment => field ??= halo3.Equipment.Moved( 0x27C, offsets.Object.Object, ObjectAttachment );
	public override TagStruct Weapon => field ??= halo3.Weapon.Moved( 0x4F0, offsets.Object.Weapon, ObjectAttachment );
	public override TagStruct Projectile => field ??= halo3.Projectile.Moved( 0x2B0, offsets.Object.Object, ObjectAttachment );
	public override TagStruct Unit => field ??= halo3.Unit.Moved( 0x2DC, offsets.Object.Unit, ObjectAttachment );
	public override TagStruct Biped => field ??= halo3.Biped.Moved( 0x4F8, offsets.Object.Biped, ObjectAttachment );
	public override TagStruct Vehicle => field ??= halo3.Vehicle.Moved( 0x41C, offsets.Object.Unit, ObjectAttachment );
	public override TagStruct Globals => field ??= halo3.Globals.Moved( halo3.Globals.Size, offsets.Globals.Move );
}
