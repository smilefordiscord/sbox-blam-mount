using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Sandbox.Mounting.Blam.Halo3;

// halo3_shader's per-material parameters, a float4 texel each in a texture per material that the material only holds the bindless index of (g_flHalo3Params), as Borealis's GPU-driven passes load a material's whole constant buffer and texture table for every pixel.
// The layout and defaults are the shader's own H3Param and H3Texture defines, read from the copy of halo3_shader.shader embedded in this assembly.
// Writes before Commit stay on the CPU, and after it each write uploads the row.
static class Halo3MaterialParams
{
	const string IndexParameter = "g_flHalo3Params";
	const string ShaderResource = "halo3_shader.shader";

	// A name's place in the row: its slot and components; Empty is the colour of a texture slot's empty texture, null for a value.
	sealed record Entry( int Slot, int Component, int Count, Color? Empty );

	sealed class Layout
	{
		public Dictionary<string, Entry> Entries = new( StringComparer.Ordinal );
		public int Width;
		public float[] Defaults;
	}

	sealed class Block
	{
		public float[] Data;
		public Texture Texture;
		public Dictionary<string, Texture> Held = new( StringComparer.Ordinal );
	}

	static readonly Lazy<Layout> TheLayout = new( ReadLayout );
	static readonly ConditionalWeakTable<Material, Block> Blocks = new();
	static readonly List<(Material Material, Block Block, long Since)> Uncommitted = new();
	static readonly Dictionary<Color, Texture> EmptyTextures = new();
	static readonly object Lock = new();

	static Layout ReadLayout()
	{
		using var stream = typeof( Halo3MaterialParams ).Assembly.GetManifestResourceStream( ShaderResource )
			?? throw new InvalidOperationException( $"{ShaderResource} isn't embedded in the mount assembly." );
		using var reader = new StreamReader( stream );
		var text = reader.ReadToEnd();

		var layout = new Layout();
		var defaults = new Dictionary<int, float[]>();
		float[] Slot( int slot ) => defaults.TryGetValue( slot, out var d ) ? d : defaults[slot] = new float[4];
		var param = new Regex( @"^\s*#define\s+(g_\w+)\s+H3Param\(\s*(\d+),\s*float4\(([^)]*)\)\s*\)(?:\.([xyzw]+))?\s*$", RegexOptions.Multiline );
		var texture = new Regex( @"^\s*#define\s+(g_t\w+)\s+H3Texture\(\s*(\d+),\s*float4\(([^)]*)\)\s*\)\s*$", RegexOptions.Multiline );
		static float[] Floats( string list ) => list.Split( ',' ).Select( v => float.Parse( v.Trim(), System.Globalization.CultureInfo.InvariantCulture ) ).ToArray();

		void Add( string name, Entry entry )
		{
			if ( layout.Entries.TryGetValue( name, out var known ) && known != entry )
				throw new InvalidOperationException( $"{ShaderResource} gives {name} two places." );
			layout.Entries[name] = entry;
			layout.Width = Math.Max( layout.Width, entry.Slot + 1 );
		}

		foreach ( Match m in param.Matches( text ) )
		{
			var slot = int.Parse( m.Groups[2].Value );
			var values = Floats( m.Groups[3].Value );
			var swizzle = m.Groups[4].Success ? m.Groups[4].Value : "xyzw";
			var first = "xyzw".IndexOf( swizzle[0] );
			Add( m.Groups[1].Value, new Entry( slot, first, swizzle.Length, null ) );
			for ( var c = first; c < first + swizzle.Length; c++ )
				Slot( slot )[c] = values[c];
		}
		foreach ( Match m in texture.Matches( text ) )
		{
			var slot = int.Parse( m.Groups[2].Value );
			var c = Floats( m.Groups[3].Value );
			Add( m.Groups[1].Value, new Entry( slot, 0, 1, new Color( c[0], c[1], c[2], c[3] ) ) );
			Slot( slot )[0] = -1;
		}
		if ( layout.Entries.Count == 0 )
			throw new InvalidOperationException( $"{ShaderResource} has no H3Param defines." );

		layout.Defaults = new float[layout.Width * 4];
		foreach ( var (slot, d) in defaults )
			d.CopyTo( layout.Defaults, slot * 4 );
		return layout;
	}

	// The 1x1 texture an empty texture slot holds, in the colour the shader gives it.
	static Texture EmptyTexture( Color color )
	{
		lock ( EmptyTextures )
		{
			if ( !EmptyTextures.TryGetValue( color, out var texture ) )
			{
				byte B( float v ) => (byte)Math.Clamp( MathF.Round( v * 255 ), 0, 255 );
				EmptyTextures[color] = texture = Texture.Create( 1, 1 ).WithData( new[] { B( color.r ), B( color.g ), B( color.b ), B( color.a ) } ).WithStaticUsage().Finish();
			}
			return texture;
		}
	}

	// The material's block, made with the shader's defaults and every texture slot's empty texture. Call under Lock.
	static Block BlockOf( Material material )
	{
		if ( Blocks.TryGetValue( material, out var block ) )
			return block;
		var layout = TheLayout.Value;
		block = new Block { Data = (float[])layout.Defaults.Clone() };
		foreach ( var entry in layout.Entries.Values )
		{
			if ( entry.Empty is { } empty )
				block.Data[entry.Slot * 4] = EmptyTexture( empty ).Index;
		}
		Blocks.Add( material, block );
		Uncommitted.Add( (material, block, Environment.TickCount64) );
		return block;
	}

	static Entry EntryOf( string name ) => TheLayout.Value.Entries.GetValueOrDefault( name );

	// Writes a value into the material's block without uploading it; false for a name the block doesn't hold.
	public static bool Write( Material material, string name, ReadOnlySpan<float> value )
	{
		if ( material is null || EntryOf( name ) is not { } entry )
			return false;
		lock ( Lock )
			value[..Math.Min( value.Length, entry.Count )].CopyTo( BlockOf( material ).Data.AsSpan( entry.Slot * 4 + entry.Component ) );
		return true;
	}

	public static bool Write( Material material, string name, Vector4 value ) => Write( material, name, [value.x, value.y, value.z, value.w] );

	// Uploads the material's block if it's committed (until then it's only on the CPU).
	public static void Upload( Material material )
	{
		if ( material is null )
			return;
		lock ( Lock )
		{
			if ( Blocks.TryGetValue( material, out var block ) && block.Texture is { } texture )
				texture.Update( new ReadOnlySpan<float>( block.Data ), 0, 0, TheLayout.Value.Width, 1 );
		}
	}

	// Makes the material's parameter texture from its block and points the material at it: once it's built, as every later write uploads.
	public static void Commit( Material material )
	{
		if ( material is null )
			return;
		lock ( Lock )
		{
			var block = BlockOf( material );
			Uncommitted.RemoveAll( u => u.Block == block );
			if ( block.Texture is not null )
				return;
			block.Texture = Texture.Create( TheLayout.Value.Width, 1, ImageFormat.RGBA32323232F )
				.WithData( new ReadOnlySpan<float>( block.Data ) )
				.WithDynamicUsage()
				.Finish();
			material.Set( IndexParameter, (float)block.Texture.Index );
		}
	}

	// Commits the blocks left waiting over a second (Halo3Materials.Animate, once a frame), so a material some path built without committing still draws with its parameters.
	public static void CommitPending()
	{
		List<Material> pending;
		lock ( Lock )
		{
			if ( Uncommitted.Count == 0 )
				return;
			var before = Environment.TickCount64 - 1000;
			pending = Uncommitted.Where( u => u.Since < before ).Select( u => u.Material ).ToList();
		}
		foreach ( var material in pending )
			Commit( material );
	}

	// Forgets the blocks still waiting to be committed (mount shutdown).
	public static void Clear()
	{
		lock ( Lock )
			Uncommitted.Clear();
	}

	// A copy of a material with its own block, a copy of the source's, to be committed once the copy is built.
	public static Material CreateCopy( Material source, string name )
	{
		var copy = source?.CreateCopy( name );
		if ( copy is null )
			return null;
		lock ( Lock )
		{
			var from = BlockOf( source );
			var block = new Block { Data = (float[])from.Data.Clone(), Held = new Dictionary<string, Texture>( from.Held, StringComparer.Ordinal ) };
			Blocks.AddOrUpdate( copy, block );
			Uncommitted.Add( (copy, block, Environment.TickCount64) );
		}
		// The copy came with the source's index: it reads its own parameters from its commit on, the shader's defaults until then.
		copy.Set( IndexParameter, -1f );
		return copy;
	}

	public static void SetParam( this Material material, string name, float value )
	{
		if ( Write( material, name, [value] ) )
			Upload( material );
		else
			material?.Set( name, value );
	}

	public static void SetParam( this Material material, string name, Vector2 value )
	{
		if ( Write( material, name, [value.x, value.y] ) )
			Upload( material );
		else
			material?.Set( name, value );
	}

	public static void SetParam( this Material material, string name, Vector3 value )
	{
		if ( Write( material, name, [value.x, value.y, value.z] ) )
			Upload( material );
		else
			material?.Set( name, value );
	}

	public static void SetParam( this Material material, string name, Vector4 value )
	{
		if ( Write( material, name, value ) )
			Upload( material );
		else
			material?.Set( name, value );
	}

	// A texture by its bindless index, into a texture slot (null: its empty texture) or a bindless index parameter (null: -1); the block holds it, since an index doesn't keep a texture alive and Borealis gives a freed slot to other textures.
	public static void SetParam( this Material material, string name, Texture texture )
	{
		if ( material is null )
			return;
		if ( EntryOf( name ) is not { } entry )
		{
			material.Set( name, texture );
			return;
		}
		var index = texture is not null ? texture.Index : entry.Empty is { } empty ? EmptyTexture( empty ).Index : -1;
		lock ( Lock )
		{
			var block = BlockOf( material );
			if ( texture is null )
				block.Held.Remove( name );
			else
				block.Held[name] = texture;
			block.Data[entry.Slot * 4 + entry.Component] = index;
		}
		Upload( material );
	}
}
