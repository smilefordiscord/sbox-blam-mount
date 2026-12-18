using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Sandbox.Mounting.Blam;

// A shader's per-material parameters, a float4 texel each in a texture per material that the material only holds the bindless index of, as Borealis's GPU-driven passes load a material's whole constant buffer and texture table for every pixel.
// The layout and defaults are the shader's own param and texture defines (e.g. H3Param and H3Texture), read from the copy of the shader embedded in this assembly.
// Writes before Commit stay on the CPU, and after it each write uploads the row (or once at the end of a Batch).
sealed class MaterialParamTable
{
	// A name's place in the row: its slot and components; Empty is the colour of a texture slot's empty texture, null for a value.
	sealed record Entry( int Slot, int Component, int Count, Color? Empty );

	sealed class Layout
	{
		public Dictionary<string, Entry> Entries = new( StringComparer.Ordinal );
		public int Width;
		public float[] Defaults;
	}

	internal sealed class Block
	{
		public MaterialParamTable Table;
		public float[] Data;
		public Texture Texture;
		public Dictionary<string, Texture> Held = new( StringComparer.Ordinal );
		public int Batches;
		public bool Dirty;
	}

	// Every table's blocks, so the shared SetParam can find a material's table without knowing its shader.
	static readonly ConditionalWeakTable<Material, Block> Blocks = new();
	static readonly Dictionary<Color, Texture> EmptyTextures = new();

	readonly string _shaderResource;
	readonly string _paramMacro;
	readonly string _textureMacro;
	readonly Lazy<Layout> _layout;
	readonly List<(Material Material, Block Block, long Since)> _uncommitted = new();
	readonly object _lock = new();

	public string IndexParameter { get; }

	// Debug builds log a name the shared SetParam sends past a block of this table to material.Set (a typo, or a constant missing from the layout), for tables whose materials should have no other constants.
	public bool Strict { get; init; }

	public MaterialParamTable( string shaderResource, string paramMacro, string textureMacro, string indexParameter )
	{
		_shaderResource = shaderResource;
		_paramMacro = paramMacro;
		_textureMacro = textureMacro;
		IndexParameter = indexParameter;
		_layout = new Lazy<Layout>( ReadLayout );
	}

	// The table a material's block belongs to, null for a material no table holds.
	public static MaterialParamTable Of( Material material ) => material is not null && Blocks.TryGetValue( material, out var block ) ? block.Table : null;

	public bool Holds( string name ) => name is not null && _layout.Value.Entries.ContainsKey( name );

	Layout ReadLayout()
	{
		using var stream = typeof( MaterialParamTable ).Assembly.GetManifestResourceStream( _shaderResource )
			?? throw new InvalidOperationException( $"{_shaderResource} isn't embedded in the mount assembly." );
		using var reader = new StreamReader( stream );
		var text = reader.ReadToEnd();

		var layout = new Layout();
		var defaults = new Dictionary<int, float[]>();
		float[] Slot( int slot ) => defaults.TryGetValue( slot, out var d ) ? d : defaults[slot] = new float[4];
		var param = new Regex( $@"^\s*#define\s+(g_\w+)\s+{Regex.Escape( _paramMacro )}\(\s*(\d+),\s*float4\(([^)]*)\)\s*\)(?:\.([xyzw]+))?\s*$", RegexOptions.Multiline );
		var texture = new Regex( $@"^\s*#define\s+(g_t\w+)\s+{Regex.Escape( _textureMacro )}\(\s*(\d+),\s*float4\(([^)]*)\)\s*\)\s*$", RegexOptions.Multiline );
		static float[] Floats( string list ) => list.Split( ',' ).Select( v => float.Parse( v.Trim(), System.Globalization.CultureInfo.InvariantCulture ) ).ToArray();

		// The parser ignores #if structure, so a name defined in two variant branches must get the same place.
		void Add( string name, Entry entry )
		{
			if ( layout.Entries.TryGetValue( name, out var known ) && known != entry )
				throw new InvalidOperationException( $"{_shaderResource} gives {name} two places." );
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
			throw new InvalidOperationException( $"{_shaderResource} has no {_paramMacro} defines." );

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

	// The material's block, made with the shader's defaults and every texture slot's empty texture. Call under _lock.
	Block BlockOf( Material material )
	{
		if ( Blocks.TryGetValue( material, out var block ) )
		{
			if ( block.Table != this )
				throw new InvalidOperationException( $"{material.Name} belongs to {block.Table._shaderResource}'s parameters, not {_shaderResource}'s." );
			return block;
		}
		var layout = _layout.Value;
		block = new Block { Table = this, Data = (float[])layout.Defaults.Clone() };
		foreach ( var entry in layout.Entries.Values )
		{
			if ( entry.Empty is { } empty )
				block.Data[entry.Slot * 4] = EmptyTexture( empty ).Index;
		}
		Blocks.Add( material, block );
		_uncommitted.Add( (material, block, Environment.TickCount64) );
		return block;
	}

	Entry EntryOf( string name ) => name is null ? null : _layout.Value.Entries.GetValueOrDefault( name );

	// Gives the material its block now, so the shared SetParam routes its writes here from the start.
	public void Attach( Material material )
	{
		if ( material is null )
			return;
		lock ( _lock )
			BlockOf( material );
	}

	// Writes a value into the material's block without uploading it; false for a name the block doesn't hold.
	public bool Write( Material material, string name, ReadOnlySpan<float> value )
	{
		if ( material is null || EntryOf( name ) is not { } entry )
			return false;
		lock ( _lock )
			value[..Math.Min( value.Length, entry.Count )].CopyTo( BlockOf( material ).Data.AsSpan( entry.Slot * 4 + entry.Component ) );
		return true;
	}

	public bool Write( Material material, string name, Vector4 value ) => Write( material, name, [value.x, value.y, value.z, value.w] );

	// Uploads the material's block if it's committed (until then it's only on the CPU), or marks it for the end of its batch.
	public void Upload( Material material )
	{
		if ( material is null )
			return;
		lock ( _lock )
		{
			if ( Blocks.TryGetValue( material, out var block ) && block.Table == this )
				UploadBlock( block );
		}
	}

	// Call under _lock.
	void UploadBlock( Block block )
	{
		if ( block.Batches > 0 )
		{
			block.Dirty = true;
			return;
		}
		if ( block.Texture is { } texture )
			texture.Update( new ReadOnlySpan<float>( block.Data ), 0, 0, _layout.Value.Width, 1 );
	}

	// Makes the material's parameter texture from its block and points the material at it: once it's built, as every later write uploads.
	public void Commit( Material material )
	{
		if ( material is null )
			return;
		lock ( _lock )
		{
			var block = BlockOf( material );
			_uncommitted.RemoveAll( u => u.Block == block );
			if ( block.Texture is not null )
				return;
			block.Texture = Texture.Create( _layout.Value.Width, 1, ImageFormat.RGBA32323232F )
				.WithData( new ReadOnlySpan<float>( block.Data ) )
				.WithDynamicUsage()
				.Finish();
			material.Set( IndexParameter, (float)block.Texture.Index );
		}
	}

	// Commits the blocks left waiting over a second (call once a frame), so a material some path built without committing still draws with its parameters.
	public void CommitPending()
	{
		List<Material> pending;
		lock ( _lock )
		{
			if ( _uncommitted.Count == 0 )
				return;
			var before = Environment.TickCount64 - 1000;
			pending = _uncommitted.Where( u => u.Since < before ).Select( u => u.Material ).ToList();
		}
		foreach ( var material in pending )
			Commit( material );
	}

	// Forgets the blocks still waiting to be committed (mount shutdown).
	public void Clear()
	{
		lock ( _lock )
			_uncommitted.Clear();
	}

	// A copy of a material with its own block, a copy of the source's, to be committed once the copy is built.
	public Material CreateCopy( Material source, string name )
	{
		var copy = source?.CreateCopy( name );
		if ( copy is null )
			return null;
		lock ( _lock )
		{
			var from = BlockOf( source );
			var block = new Block { Table = this, Data = (float[])from.Data.Clone(), Held = new Dictionary<string, Texture>( from.Held, StringComparer.Ordinal ) };
			Blocks.AddOrUpdate( copy, block );
			_uncommitted.Add( (copy, block, Environment.TickCount64) );
		}
		// The copy came with the source's index: it reads its own parameters from its commit on, the shader's defaults until then.
		copy.Set( IndexParameter, -1f );
		return copy;
	}

	public void Set( Material material, string name, float value )
	{
		if ( Write( material, name, [value] ) )
			Upload( material );
		else
			material?.Set( name, value );
	}

	public void Set( Material material, string name, Vector2 value )
	{
		if ( Write( material, name, [value.x, value.y] ) )
			Upload( material );
		else
			material?.Set( name, value );
	}

	public void Set( Material material, string name, Vector3 value )
	{
		if ( Write( material, name, [value.x, value.y, value.z] ) )
			Upload( material );
		else
			material?.Set( name, value );
	}

	public void Set( Material material, string name, Vector4 value )
	{
		if ( Write( material, name, value ) )
			Upload( material );
		else
			material?.Set( name, value );
	}

	// A texture by its bindless index, into a texture slot (null: its empty texture) or a bindless index parameter (null: -1); the block holds it, since an index doesn't keep a texture alive and Borealis gives a freed slot to other textures.
	public void Set( Material material, string name, Texture texture ) => Set( material, name, texture, false );

	// srgbView: the index of the texture's sRGB view (Borealis.HasSrgbView), one after its own.
	public void Set( Material material, string name, Texture texture, bool srgbView )
	{
		if ( material is null )
			return;
		if ( EntryOf( name ) is not { } entry )
		{
			material.Set( name, texture );
			return;
		}
		var index = texture is not null ? texture.Index + (srgbView ? 1 : 0) : entry.Empty is { } empty ? EmptyTexture( empty ).Index : -1;
		bool had;
		lock ( _lock )
		{
			var block = BlockOf( material );
			had = block.Held.ContainsKey( name );
			if ( texture is null )
				block.Held.Remove( name );
			else
				block.Held[name] = texture;
			block.Data[entry.Slot * 4 + entry.Component] = index;
		}
		Upload( material );
		material.AskForMips( name, texture, had );
	}

	// Holds back the material's uploads until the scope ends, then uploads once if anything was written; a no-op for a material without a block in this table.
	public BatchScope Batch( Material material )
	{
		if ( material is null || !Blocks.TryGetValue( material, out var block ) || block.Table != this )
			return default;
		lock ( _lock )
			block.Batches++;
		return new BatchScope( block );
	}

	public readonly struct BatchScope : IDisposable
	{
		readonly Block _block;

		internal BatchScope( Block block ) => _block = block;

		public void Dispose()
		{
			if ( _block is not { } block )
				return;
			var table = block.Table;
			lock ( table._lock )
			{
				if ( --block.Batches > 0 || !block.Dirty )
					return;
				block.Dirty = false;
				table.UploadBlock( block );
			}
		}
	}
}

// SetParam for shared code that doesn't know the material's shader: a name the material's parameter table holds goes into its texture, anything else to material.Set.
// Halo3MaterialParams has its own SetParam that wins inside Sandbox.Mounting.Blam.Halo3 and makes Halo 3's blocks on first write.
static class MaterialParams
{
	static MaterialParamTable TableFor( Material material, string name )
	{
		if ( MaterialParamTable.Of( material ) is not { } table )
			return null;
		if ( table.Holds( name ) )
			return table;
#if DEBUG
		if ( table.Strict && Missing.TryAdd( name, 0 ) )
			Log.Warning( $"{name} isn't in {material.Name}'s parameter texture layout: it goes to material.Set, which its shader doesn't read" );
#endif
		return null;
	}

#if DEBUG
	static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Missing = new( StringComparer.Ordinal );
#endif

	public static void SetParam( this Material material, string name, float value )
	{
		if ( TableFor( material, name ) is { } table )
			table.Set( material, name, value );
		else
			material?.Set( name, value );
	}

	public static void SetParam( this Material material, string name, Vector2 value )
	{
		if ( TableFor( material, name ) is { } table )
			table.Set( material, name, value );
		else
			material?.Set( name, value );
	}

	public static void SetParam( this Material material, string name, Vector3 value )
	{
		if ( TableFor( material, name ) is { } table )
			table.Set( material, name, value );
		else
			material?.Set( name, value );
	}

	public static void SetParam( this Material material, string name, Vector4 value )
	{
		if ( TableFor( material, name ) is { } table )
			table.Set( material, name, value );
		else
			material?.Set( name, value );
	}

	public static void SetParam( this Material material, string name, Texture texture )
	{
		if ( TableFor( material, name ) is { } table )
			table.Set( material, name, texture );
		else
			material?.Set( name, texture );
	}

	// A bindless index parameter: into the material's parameter texture, whose block then holds the texture, else Borealis.SetBindless.
	public static void SetBindlessParam( this Material material, string name, Texture texture )
	{
		if ( TableFor( material, name ) is { } table )
			table.Set( material, name, texture );
		else
			material.SetBindless( name, texture );
	}

	// One upload for a run of SetParam writes on the material (e.g. object lighting's dozen), as `using ( material.BatchParams() ) { ... }`.
	public static MaterialParamTable.BatchScope BatchParams( this Material material ) => MaterialParamTable.Of( material )?.Batch( material ) ?? default;
}
