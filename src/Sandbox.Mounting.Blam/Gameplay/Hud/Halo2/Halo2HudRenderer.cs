using Sandbox.Rendering;
using HaloShared;

namespace Halo2.UI;

// The pixel shader constants c1-c8 of one Halo 2 HUD draw.
public struct Halo2HudConstants {
	public Vector4 C1, C2, C3, C4, C5, C6, C7, C8;

	public Vector4 this[int register] {
		readonly get => register switch { 1 => C1, 2 => C2, 3 => C3, 4 => C4, 5 => C5, 6 => C6, 7 => C7, 8 => C8, _ => default };
		set {
			switch ( register ) {
				case 1: C1 = value; break;
				case 2: C2 = value; break;
				case 3: C3 = value; break;
				case 4: C4 = value; break;
				case 5: C5 = value; break;
				case 6: C6 = value; break;
				case 7: C7 = value; break;
				case 8: C8 = value; break;
			}
		}
	}
}

// halo2sbox's HUD renderer: widget quads with halo2_hud.shader into a layer after post processing, laid over the frame in gamma space by halo_hud_composite.shader.
public sealed class Halo2HudRenderer : IDisposable {
	// halo2_hud.shader's templates.
	public enum Template {
		SimpleFlash = 1,
		SimpleCustom = 2,
		GradientFlash = 3,
		Meter = 4,
		Shield = 5,
		TextFlash = 6,
		Dashlight = 7,
		Emblem = 8,
	}

	static readonly HudMaterials Materials = new( "Halo 2 HUD", "shaders/halo2_hud.shader", warnOnce: false, catchErrors: false );

	struct Draw {
		public Template Template;
		public Texture Texture, Texture2;
		public Halo2HudConstants Constants;
		public int First, Count;
	}

	readonly List<Draw> _draws = new();
	Vertex[] _vertices = new Vertex[256];
	int _vertexCount;

	// The vertex buffers in turn, and attributes kept per buffer likewise.
	readonly HudVertexRing _ring = new( "Halo 2 HUD quads" );
	readonly List<RenderAttributes>[] _attributes = { new(), new(), new() };
	// The shader's motion sensor blips, unused here but bound.
	GpuBuffer<Vector4> _blips;

	readonly HudLayer _layer = new( "Halo 2 HUD" );
	Vector2 _screen;

	public void Begin( Vector2 screen ) {
		_screen = screen;
		_draws.Clear();
		_vertexCount = 0;
	}

	public bool HasDraws => _vertexCount > 0;

	// A widget's quad: its top left corner and size in pixels, its uv rectangle and its rotation in radians, clockwise about its centre.
	public void Quad( Template template, Texture texture, in Halo2HudConstants constants, Vector2 position, Vector2 size, Vector2 uv0, Vector2 uv1, float rotation = 0, Texture texture2 = null ) {
		_draws.Add( new Draw {
			Template = template,
			Texture = texture ?? Texture.Transparent,
			Texture2 = texture2 ?? Texture.Transparent,
			Constants = constants,
			First = _vertexCount,
		} );

		var center = position + size * 0.5f;
		if ( _vertices.Length < _vertexCount + 6 ) Array.Resize( ref _vertices, _vertices.Length * 2 );
		var cos = MathF.Cos( rotation );
		var sin = MathF.Sin( rotation );
		foreach ( var corner in HudVertexRing.Corners ) {
			var dx = (corner.x - 0.5f) * size.x;
			var dy = (corner.y - 0.5f) * size.y;
			var x = center.x + dx * cos - dy * sin;
			var y = center.y + dx * sin + dy * cos;
			_vertices[_vertexCount++] = new Vertex {
				Position = new Vector3( x / _screen.x * 2 - 1, 1 - y / _screen.y * 2, 0.5f ),
				TexCoord0 = new Vector4( uv0.x + (uv1.x - uv0.x) * corner.x, uv0.y + (uv1.y - uv0.y) * corner.y, corner.x, corner.y ),
				TexCoord1 = new Vector4( 1, 1, 1, 1 ),
			};
		}
		var draw = _draws[^1];
		draw.Count = 6;
		_draws[^1] = draw;
	}

	// Records this frame's draws on the camera; false when the shaders aren't available.
	public bool Submit( CameraComponent camera ) {
		if ( camera is null || !Materials.Load() ) {
			Clear();
			return false;
		}

		var commands = _layer.Record( camera );
		if ( _vertexCount == 0 || _screen.x <= 0 || _screen.y <= 0 ) return true;

		var buffer = _ring.Next( _vertexCount );
		buffer.SetData( _vertices.AsSpan( 0, _vertexCount ), 0 );
		_blips ??= new GpuBuffer<Vector4>( 2, GpuBuffer.UsageFlags.Structured, "Halo 2 HUD blips" );

		var layer = _layer.BeginLayer( "Halo2HudLayer" );

		var attributes = _attributes[_ring.Index];
		for ( var i = 0; i < _draws.Count; i++ ) {
			var draw = _draws[i];
			if ( i == attributes.Count ) attributes.Add( new RenderAttributes() );
			var a = attributes[i];
			a.Set( "Halo2HudTemplate", (float)(int)draw.Template );
			// Textures bound by attribute aren't asked for by any material, so streamed ones ask for every mip here.
			draw.Texture?.MarkUsed( 65535 );
			draw.Texture2?.MarkUsed( 65535 );
			a.Set( "Halo2HudTexture", draw.Texture );
			a.Set( "Halo2HudTexture2", draw.Texture2 );
			a.Set( "Halo2HudTexture3", Texture.Transparent );
			for ( var r = 1; r <= 8; r++ ) a.Set( ConstantNames[r], draw.Constants[r] );
			a.Set( "Halo2HudBlips", _blips );
			commands.Draw( buffer, Materials.Quad, draw.First, draw.Count, a, Graphics.PrimitiveType.Triangles );
		}

		_layer.Composite( layer, Materials.Composite );
		return true;
	}

	static readonly string[] ConstantNames = { null, "Halo2HudC1", "Halo2HudC2", "Halo2HudC3", "Halo2HudC4", "Halo2HudC5", "Halo2HudC6", "Halo2HudC7", "Halo2HudC8" };

	public void Clear() => _layer.Clear();

	public void Dispose() {
		Clear();
		_layer.Detach();
		_ring.Dispose();
		_blips?.Dispose();
		_blips = null;
	}
}
