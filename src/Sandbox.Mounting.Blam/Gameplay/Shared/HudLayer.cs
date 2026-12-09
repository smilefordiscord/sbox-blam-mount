using System;
using Sandbox.Rendering;

namespace HaloShared;

// What both games' HUD renderers do around their quads: a command list on the camera after post processing (after the scope screen effect at -10000), the quads drawn into a layer, and the layer laid over the frame in gamma space by halo_hud_composite.shader.
public sealed class HudLayer( string name ) {
	public const string CompositeShader = "shaders/halo_hud_composite.shader";

	CommandList _commands;
	CameraComponent _camera;
	bool _recorded;

	// This frame's commands on the camera, cleared of the last frame's.
	public CommandList Record( CameraComponent camera ) {
		_commands ??= new CommandList( name );
		if ( _camera != camera ) {
			Detach();
			_camera = camera;
			_camera.AddCommandList( _commands, Stage.AfterPostProcess, 10000 );
		}
		_commands.Reset();
		_recorded = true;
		return _commands;
	}

	public bool Recorded => _recorded;

	// A cleared layer the quads draw into.
	public RenderTargetHandle BeginLayer( string layerName ) {
		var layer = _commands.GetRenderTarget( layerName, ImageFormat.RGBA16161616F, 1, 1 );
		_commands.Clear( layer, Color.Transparent );
		_commands.SetRenderTarget( layer );
		return layer;
	}

	// Lays the layer over the frame.
	public void Composite( RenderTargetHandle layer, Material composite ) {
		_commands.ClearRenderTarget();
		_commands.Attributes.GrabFrameTexture( "ColorBuffer" );
		_commands.Attributes.Set( "HaloHudLayer", layer.ColorTexture );
		_commands.Blit( composite );
		_commands.ReleaseRenderTarget( layer );
	}

	// Draws nothing until the next Record.
	public void Clear() {
		if ( !_recorded ) return;
		_commands?.Reset();
		_recorded = false;
	}

	public void Detach() {
		if ( _camera.IsValid() && _commands is not null )
			_camera.RemoveCommandList( _commands );
		_camera = null;
	}
}

// A HUD's quad and composite materials, retried every 10 seconds while the shaders may still be compiling.
// warnOnce warns only the first time they're missing (CE's) rather than on every retry (Halo 2's); catchErrors treats a shader that throws as missing (CE's).
public sealed class HudMaterials( string label, string quadShader, bool warnOnce, bool catchErrors ) {
	Material _quad, _composite;
	float _loadedAt = float.MinValue;
	bool _warned;

	public Material Quad => _quad;
	public Material Composite => _composite;

	public bool Load() {
		if ( _quad is not null && _composite is not null ) return true;
		if ( RealTime.Now - _loadedAt < 10 ) return false;
		_loadedAt = RealTime.Now;

		_quad ??= LoadMaterial( quadShader );
		_composite ??= LoadMaterial( HudLayer.CompositeShader );
		if ( _quad is not null && _composite is not null ) return true;

		if ( !warnOnce || !_warned ) {
			_warned = true;
			Log.Warning( $"{label}: {(_quad is null ? quadShader : HudLayer.CompositeShader)} isn't available; the HUD can't draw." );
		}
		return false;
	}

	Material LoadMaterial( string path ) {
		if ( !catchErrors ) return FromShader( path );
		try {
			return FromShader( path );
		}
		catch ( Exception ) {
			return null;
		}
	}

	static Material FromShader( string path ) {
		var shader = Shader.Load( path );
		if ( shader is null || !shader.IsValid || shader.IsError ) return null;
		var material = Material.FromShader( shader );
		return material is not null && material.IsValid && !material.IsError ? material : null;
	}
}

// Three vertex buffers in turn, so the one being filled isn't one the GPU may still be reading.
public sealed class HudVertexRing( string name ) {
	const int BufferCount = 3;
	readonly GpuBuffer<Vertex>[] _buffers = new GpuBuffer<Vertex>[BufferCount];

	public int Capacity { get; private set; }

	// Which of the three the last Next gave, for anything else kept per buffer.
	public int Index { get; private set; }

	public GpuBuffer<Vertex> Next( int count ) {
		if ( count > Capacity ) {
			Capacity = Math.Max( count, Math.Max( 256, Capacity * 2 ) );
			Dispose();
		}

		Index = (Index + 1) % BufferCount;
		return _buffers[Index] ??= new GpuBuffer<Vertex>( Capacity, GpuBuffer.UsageFlags.Vertex, name );
	}

	public void Dispose() {
		for ( var i = 0; i < BufferCount; i++ ) {
			_buffers[i]?.Dispose();
			_buffers[i] = null;
		}
	}

	// The two clip-space triangles of a quad, corner by corner.
	public static readonly Vector2[] Corners = { new( 0, 0 ), new( 1, 0 ), new( 1, 1 ), new( 0, 0 ), new( 1, 1 ), new( 0, 1 ) };
}
