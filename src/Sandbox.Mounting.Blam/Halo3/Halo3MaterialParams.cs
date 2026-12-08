namespace Sandbox.Mounting.Blam.Halo3;

// halo3_shader's per-material parameter texture (MaterialParamTable), read from its H3Param and H3Texture defines and reached by g_flHalo3Params.
// Halo 3 makes a material's block on its first write rather than at creation, and these SetParam overloads win over the shared ones inside this namespace.
static class Halo3MaterialParams
{
	static readonly MaterialParamTable Table = new( "halo3_shader.shader", "H3Param", "H3Texture", "g_flHalo3Params" );

	public static bool Write( Material material, string name, ReadOnlySpan<float> value ) => Table.Write( material, name, value );

	public static bool Write( Material material, string name, Vector4 value ) => Table.Write( material, name, value );

	public static void Upload( Material material ) => Table.Upload( material );

	public static void Commit( Material material ) => Table.Commit( material );

	public static void CommitPending() => Table.CommitPending();

	public static void Clear() => Table.Clear();

	public static Material CreateCopy( Material source, string name ) => Table.CreateCopy( source, name );

	public static void SetParam( this Material material, string name, float value ) => Table.Set( material, name, value );

	public static void SetParam( this Material material, string name, Vector2 value ) => Table.Set( material, name, value );

	public static void SetParam( this Material material, string name, Vector3 value ) => Table.Set( material, name, value );

	public static void SetParam( this Material material, string name, Vector4 value ) => Table.Set( material, name, value );

	public static void SetParam( this Material material, string name, Texture texture ) => Table.Set( material, name, texture );

	// A texture slot (g_t<slot>, or a bindless index parameter) and its sRGB flag (g_fl<slot>Srgb): an sRGB texture reads through Borealis's sRGB view where its format has one, which decodes before filtering as MCC's sRGB textures do, else halo3_shader decodes it.
	public static void SetSrgbTexture( this Material material, string name, string srgbFlag, Texture texture, bool srgb )
	{
		var view = srgb && Borealis.HasSrgbView( texture );
		using ( Table.Batch( material ) )
		{
			Table.Set( material, name, texture, view );
			Table.Set( material, srgbFlag, srgb && !view ? 1f : 0f );
		}
	}

	public static void SetSlotTexture( this Material material, string slot, Texture texture, bool srgb ) => material.SetSrgbTexture( $"g_t{slot}", $"g_fl{slot}Srgb", texture, srgb );
}
