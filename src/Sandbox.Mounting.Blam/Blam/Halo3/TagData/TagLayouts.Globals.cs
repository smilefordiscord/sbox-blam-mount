namespace Blam.Halo3.TagData;

// The globals' player representations and material effects (foot), as far as the mount reads them: which biped a player is and what its feet play on each global material.
public static partial class TagLayouts
{
	static TagStruct GlobalsPlayerRepresentation => field ??= new TagStruct( "player representation", 0x5C )
		.Reference( 0x28, "third person unit" );

	public static TagStruct Globals => field ??= new TagStruct( "globals", 0x608 )
		.Block( 0x440, "player representation", GlobalsPlayerRepresentation );

	// What plays on one global material (by name), as Halo 2's.
	static TagStruct MaterialEffectMaterial => field ??= new TagStruct( "material effect material", 0x28 )
		.Reference( 0x0, "tag" )
		.Reference( 0x10, "secondary tag" )
		.StringId( 0x20, "material name" );

	static TagStruct MaterialEffect => field ??= new TagStruct( "material effect", 0x24 )
		.Block( 0xC, "sounds", MaterialEffectMaterial )
		.Block( 0x18, "effects", MaterialEffectMaterial );

	// Effects by material: a biped's footsteps (0 walk, 1 run, 3 shuffle, 4 jump, 5 land) or an object's impacts.
	public static TagStruct MaterialEffects => field ??= new TagStruct( "material effects", 0xC )
		.Block( 0x0, "effects", MaterialEffect );
}
