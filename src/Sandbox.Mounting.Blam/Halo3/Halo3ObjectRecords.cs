using System.Reflection;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// A live scene's objects' probes, cube maps, change colours and scene look as rows of one float4 texture (halo3_shader's H3LoadObject), each renderer naming its row by its tint.
// Borealis keeps a renderer with render attributes off its GPU-resident list (no GPU culling, a Mesh Prepare every frame), so these renderers carry none.
sealed class Halo3ObjectRecords
{
	public const string Attribute = "Halo3ObjectRecords";

	// Off, recorded renderers keep the engine's empty attribute sets (off the resident list) with the same look: for measuring what residency saves.
	public static bool KeepResident { get; set; } = true;

	// Texels per row (halo3_shader's H3LoadObject has the layout) and the tint's blue that marks a row.
	const int Width = 17;
	const int Marker = 0x5A;
	const int MaxRows = 256 * 256;

	readonly List<float[]> _rows = new();
	readonly Dictionary<ModelRenderer, int> _rowOf = new();
	readonly List<Texture> _held = new();
	readonly RenderAttributes _scratch = new();
	Texture _texture;
	int _checks;

	public int Count => _rows.Count;

	// Gives a renderer a row (scene look on, no probe), or false when it can't name one: a tint of its own (a saved record tint is taken back), a material of another shader (which would take the row's tint as a colour), or no rows left.
	public bool Add( ModelRenderer renderer )
	{
		if ( _rowOf.ContainsKey( renderer ) )
			return true;
		var tint = renderer.Tint;
		var recordTint = tint.a == 1 && (int)MathF.Round( tint.b * 255 ) == Marker;
		if ( (tint != Color.White && !recordTint) || _rows.Count >= MaxRows || !ReadsRecords( renderer ) )
			return false;
		var row = new float[Width * 4];
		Put( row, 9, new Vector4( 0, 0, 1, 0 ) );
		Put( row, 11, new Vector4( 0, 0, 1, 0 ) );
		Put( row, 12, new Vector4( -1, 0, 0, 0 ) );
		for ( var k = 13; k <= 16; k++ )
			Put( row, k, Vector4.One );
		_rowOf[renderer] = _rows.Count;
		_rows.Add( row );
		return true;
	}

	public bool Has( ModelRenderer renderer ) => _rowOf.ContainsKey( renderer );

	// Whether every material the renderer draws with is halo3_shader's (or one of the variants built from it).
	static bool ReadsRecords( ModelRenderer renderer )
	{
		if ( renderer.Model is not { } model || model.IsError )
			return false;
		if ( renderer.MaterialOverride is { } material )
			return IsHalo3Shader( material );
		var any = false;
		foreach ( var m in model.Materials )
		{
			if ( !IsHalo3Shader( m ) )
				return false;
			any = true;
		}
		return any;
	}

	static bool IsHalo3Shader( Material material ) => material?.Shader?.ResourcePath is Halo3Materials.ShaderPath or Halo3Materials.TransparentShaderPath or Halo3Materials.TerrainShaderPath or Halo3Materials.WaterShaderPath;

	// The renderer's probe and cube map, as Halo3Lightmap.SetProbe and SetCubemap give them in attributes.
	public void Light( ModelRenderer renderer, LightProbe probe, Halo3Cubemap cubemap )
	{
		if ( !_rowOf.TryGetValue( renderer, out var index ) )
			return;
		var row = _rows[index];
		_scratch.Clear();
		Halo3Lightmap.SetProbe( _scratch, probe );
		Halo3Lightmap.SetCubemap( _scratch, cubemap );
		if ( _scratch.GetFloat( "Halo3HasProbe" ) > 0.5f )
		{
			for ( var k = 0; k < 9; k++ )
				Put( row, k, _scratch.GetVector4( $"Halo3ProbeSh{k}" ) );
			Put( row, 9, _scratch.GetVector4( "Halo3ProbeSun" ) );
			Put( row, 10, _scratch.GetVector4( "Halo3ProbeSunColor" ) );
			row[11 * 4] = 1;
		}
		if ( _scratch.GetFloat( "Halo3HasEnvMap" ) > 0.5f )
		{
			if ( (_scratch.GetTexture( "Halo3EnvMapCube" ) ?? _scratch.GetTexture( "Halo3EnvMap" )) is { } held )
				_held.Add( held );
			Put( row, 12, new Vector4( _scratch.GetFloat( "Halo3EnvMapIndex", -1 ), 1, _scratch.GetFloat( "Halo3EnvMapIsCube" ), _scratch.GetFloat( "Halo3EnvMapSrgb" ) ) );
		}
	}

	// The renderer's change colours (primary..quaternary, linear), as Halo3Lightmap.SetChangeColors gives them; false without a row.
	public bool SetChangeColors( ModelRenderer renderer, Vector4[] colors )
	{
		if ( !_rowOf.TryGetValue( renderer, out var index ) )
			return false;
		var row = _rows[index];
		for ( var k = 0; k < 4; k++ )
			Put( row, 13 + k, k < colors.Length ? colors[k] : Vector4.One );
		row[11 * 4 + 1] = 1;
		return true;
	}

	// Uploads the rows, points the scene at them and tints each renderer with its row.
	public void Commit( Scene scene )
	{
		if ( _rows.Count == 0 )
			return;
		var data = new float[_rows.Count * Width * 4];
		for ( var i = 0; i < _rows.Count; i++ )
			_rows[i].CopyTo( data, i * Width * 4 );
		_texture = Texture.Create( Width, _rows.Count, ImageFormat.RGBA32323232F )
			.WithData( new ReadOnlySpan<float>( data ) )
			.WithStaticUsage()
			.Finish();
		scene.RenderAttributes.Set( Attribute, (float)_texture.Index );
		foreach ( var (renderer, row) in _rowOf )
		{
			if ( renderer.IsValid() )
				renderer.Tint = new Color( (row >> 8) / 255f, (row & 0xFF) / 255f, Marker / 255f, 1 );
		}
		DropEmptyAttributes();
	}

	// Renderer.OnSceneObjectCreated makes every renderer's scene object an empty attribute set, which alone keeps it off the resident list: drop it while nothing has been set in it.
	public void DropEmptyAttributes()
	{
		if ( AttributesField is null || NotifyChanged is null || IsEmpty is null || AttributesChange is null || _checks++ % 16 != 0 )
			return;
		if ( !KeepResident )
		{
			foreach ( var renderer in _rowOf.Keys )
			{
				if ( renderer.IsValid() )
					_ = renderer.SceneObject?.Attributes;
			}
			return;
		}
		foreach ( var renderer in _rowOf.Keys )
		{
			if ( !renderer.IsValid() || renderer.SceneObject is not { } sceneObject )
				continue;
			if ( AttributesField.GetValue( sceneObject ) is not RenderAttributes attributes || IsEmpty.GetValue( attributes ) is not true )
				continue;
			AttributesField.SetValue( sceneObject, null );
			NotifyChanged.Invoke( sceneObject, AttributesChange );
		}
	}

	static void Put( float[] row, int texel, Vector4 value )
	{
		row[texel * 4] = value.x;
		row[texel * 4 + 1] = value.y;
		row[texel * 4 + 2] = value.z;
		row[texel * 4 + 3] = value.w;
	}

	const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
	static readonly FieldInfo AttributesField = typeof( SceneObject ).GetField( "_attributes", Private );
	static readonly PropertyInfo IsEmpty = typeof( RenderAttributes ).GetProperty( "IsEmpty", Private );
	static readonly MethodInfo NotifyChanged = typeof( SceneObject ).GetMethod( "NotifyChanged", Private );
	static readonly object[] AttributesChange = NotifyChanged?.GetParameters() is [{ ParameterType: { IsEnum: true } kind }] ? [Enum.Parse( kind, "Attributes" )] : null;
}
