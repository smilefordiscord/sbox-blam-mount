using System;
using Sandbox.Rendering;
using HaloShared;

namespace Halo.UI;

// Blends the HUD in gamma space as Halo does; a linear-light blend loses faint adds and over-darkens.
// Quads render into a layer after post processing, then one full screen pass composites it.
// Meters, scope ladders and the sensor sweep are computed per texel on the GPU, so the CPU only writes vertices.
// If a shader fails to load, Submit returns false and the HUD draws nothing.
[Title( "Halo HUD Renderer" ), Icon( "layers" )]
public sealed class HaloHudRenderer : Component {
	static readonly HudMaterials Materials = new( "Halo HUD", "shaders/halo_hud.shader", warnOnce: true, catchErrors: true );

	// A null texture draws a solid rectangle; rotation is degrees clockwise.
	public readonly record struct Quad( Texture Texture, Rect Rect, Color Color, bool Additive, float Rotation ) {
		// Reads the bitmap's alpha as 1, for the additive half of Halo's HUD blend.
		public bool Opaque { get; init; }

		// A texel sub-rectangle such as a glyph, sampled from the top mip and clamped half a texel inside.
		public Rect? Region { get; init; }

		// Texels the shader computes instead of reading the bitmap.
		public QuadEffect Effect { get; init; }
	}

	// Matches the shader's HaloHudMode.
	public enum QuadKind {
		Bitmap = 0,
		// The raw meter bitmap recolored by its thresholds, HudMeter's rule.
		Meter = 1,
		// Two raw maps combined, such as the sniper's pitch ladders.
		Multitexture = 2,
		// The motion sensor sweep under its mask.
		Sweep = 3,
		// Halo 3's gradient meter: lit up to its value in two colours mixed by the bitmap's green, faint past it.
		Gradient = 4,
		// Reach's shield meter: lit up to current value, damage lag band up to trailing value, unlit past it.
		ShieldMeter = 5,
	}

	// Laid out as the HUD shader reads them.
	public struct QuadEffect {
		public QuadKind Kind;
		public Texture Secondary;
		public Vector4 A, B, C, D, E;
	}

	readonly HudVertexRing _ring = new( "Halo HUD quads" );
	Vertex[] _vertices = Array.Empty<Vertex>();
	readonly Dictionary<Texture, RenderAttributes> _attributes = new();

	readonly HudLayer _layer = new( "Halo HUD" );
	float _submitted = -1;

	// Draws quads in order this frame.
	// False, drawing nothing, when the shaders aren't available.
	public bool Submit( CameraComponent camera, IReadOnlyList<Quad> quads ) {
		using var perf = HaloPerf.Measure( "HUD.Renderer.Submit" );
		if ( camera is null || !Materials.Load() ) {
			Clear();
			return false;
		}

		var commands = _layer.Record( camera );
		_submitted = Time.Now;
		if ( quads.Count == 0 ) return true;

		var screen = Screen.Size;
		if ( screen.x <= 0 || screen.y <= 0 ) return true;

		var count = quads.Count * 6;
		var buffer = _ring.Next( count );
		if ( _vertices.Length < _ring.Capacity ) _vertices = new Vertex[_ring.Capacity];
		for ( var i = 0; i < quads.Count; i++ )
			WriteQuad( i * 6, quads[i], screen );
		buffer.SetData( _vertices.AsSpan( 0, count ), 0 );

		var layer = _layer.BeginLayer( "HaloHudLayer" );

		// One draw per run of bitmap quads sharing a texture, and one per generated quad.
		_effectSet ^= 1;
		var effects = _effectAttributes[_effectSet] ??= new List<RenderAttributes>();
		var effectCount = 0;
		for ( var start = 0; start < quads.Count; ) {
			var quad = quads[start];
			var texture = Source( quad );
			var end = start + 1;

			// Textures bound by attribute aren't asked for by any material, so streamed ones ask for every mip here.
			texture.MarkUsed( 65535 );
			quad.Effect.Secondary?.MarkUsed( 65535 );

			if ( quad.Effect.Kind != QuadKind.Bitmap ) {
				if ( effectCount == effects.Count ) effects.Add( new RenderAttributes() );
				var attributes = effects[effectCount++];
				SetEffect( attributes, texture, quad.Effect );
				commands.Draw( buffer, Materials.Quad, start * 6, 6, attributes, Graphics.PrimitiveType.Triangles );
				start = end;
				continue;
			}

			while ( end < quads.Count && quads[end].Effect.Kind == QuadKind.Bitmap && Source( quads[end] ) == texture )
				end++;

			commands.Draw( buffer, Materials.Quad, start * 6, (end - start) * 6, Attributes( texture ), Graphics.PrimitiveType.Triangles );
			start = end;
		}

		_layer.Composite( layer, Materials.Composite );
		return true;
	}

	// Mount bitmaps use their mipmapped RGBA copies; the HUD's own textures are used as they are.
	// A solid rectangle samples white.
	static Texture Source( in Quad quad ) {
		var texture = quad.Texture;
		if ( texture is null ) return Texture.White;
		// Generated quads read raw copies; regions read their page as it is.
		if ( quad.Effect.Kind != QuadKind.Bitmap || quad.Region is not null ) return texture;
		return string.IsNullOrEmpty( texture.ResourcePath ) ? texture : HudTextures.Mipped( texture );
	}

	RenderAttributes Attributes( Texture texture ) {
		if ( _attributes.TryGetValue( texture, out var attributes ) ) return attributes;
		if ( _attributes.Count > 512 ) _attributes.Clear();
		attributes = new RenderAttributes();
		attributes.Set( "HaloHudTexture", texture );
		attributes.Set( "HaloHudTexture2", Texture.White );
		attributes.Set( "HaloHudMode", 0f );
		_attributes[texture] = attributes;
		return attributes;
	}

	// One attribute set per generated quad, double-buffered across frames so the GPU isn't reading one being rewritten.
	readonly List<RenderAttributes>[] _effectAttributes = new List<RenderAttributes>[2];
	int _effectSet;

	static void SetEffect( RenderAttributes attributes, Texture texture, in QuadEffect effect ) {
		attributes.Set( "HaloHudTexture", texture );
		attributes.Set( "HaloHudTexture2", effect.Secondary ?? Texture.White );
		attributes.Set( "HaloHudMode", (float)(int)effect.Kind );
		attributes.Set( "HaloHudA", effect.A );
		attributes.Set( "HaloHudB", effect.B );
		attributes.Set( "HaloHudC", effect.C );
		attributes.Set( "HaloHudD", effect.D );
		attributes.Set( "HaloHudE", effect.E );
	}

	// Two clip-space triangles, rotated about the rect's center.
	void WriteQuad( int at, in Quad quad, Vector2 screen ) {
		var rect = quad.Rect;
		var center = rect.Center;
		var radians = quad.Rotation.DegreeToRadian();
		var cos = MathF.Cos( radians );
		var sin = MathF.Sin( radians );
		var color = new Vector4( quad.Color.r, quad.Color.g, quad.Color.b, quad.Color.a );
		var kind = new Vector4( quad.Additive ? 1 : 0, quad.Opaque ? 1 : 0, quad.Region is not null ? 1 : 0, 0 );

		// A region's uv, clamped to its outermost texel centers.
		Vector2 uv0 = Vector2.Zero, uv1 = Vector2.One, lo = Vector2.Zero, hi = Vector2.One;
		if ( quad.Region is { } region && quad.Texture is { Width: > 0, Height: > 0 } page ) {
			var size = new Vector2( page.Width, page.Height );
			uv0 = new Vector2( region.Left, region.Top ) / size;
			uv1 = new Vector2( region.Right, region.Bottom ) / size;
			lo = new Vector2( region.Left + 0.5f, region.Top + 0.5f ) / size;
			hi = new Vector2( region.Right - 0.5f, region.Bottom - 0.5f ) / size;
		}

		for ( var i = 0; i < 6; i++ ) {
			var corner = HudVertexRing.Corners[i];
			var dx = (corner.x - 0.5f) * rect.Width;
			var dy = (corner.y - 0.5f) * rect.Height;
			var x = center.x + dx * cos - dy * sin;
			var y = center.y + dx * sin + dy * cos;

			_vertices[at + i] = new Vertex {
				Position = new Vector3( x / screen.x * 2 - 1, 1 - y / screen.y * 2, 0.5f ),
				TexCoord0 = new Vector4( uv0.x + (uv1.x - uv0.x) * corner.x, uv0.y + (uv1.y - uv0.y) * corner.y, lo.x, lo.y ),
				TexCoord1 = color,
				Normal = new Vector3( hi.x, hi.y, 0 ),
				Tangent = kind,
			};
		}
	}

	public void Clear() => _layer.Clear();

	// A frame the HUD didn't submit, such as while dead, draws nothing.
	protected override void OnPreRender() {
		if ( _layer.Recorded && _submitted != Time.Now )
			Clear();
	}

	protected override void OnDisabled() {
		Clear();
		_layer.Detach();
	}

	protected override void OnDestroy() {
		Clear();
		_layer.Detach();
		_ring.Dispose();
	}
}
