using System.Runtime.CompilerServices;
using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam.Halo2;

/// <summary>
/// The lens flares' visibility, kept from frame to frame: one slot per flare of every lens flare model in a scene
/// (<see cref="LensFlareModels"/>), measured against the depth buffer after the opaque things and eased toward each
/// frame's value by halo2_flare_visibility.shader; halo2_lens_flare.shader reads it (HaloFlareVisibility at the
/// renderer's HaloFlareSlot plus the flare's index in its model, in its view's row).
/// </summary>
/// <remarks>
/// Halo tests each flare with an occlusion query and moves a visibility byte toward the result every frame it draws:
/// 1/8 of the way in, half of it out (docs/halo2: overnight/effects/lens_flare_re.md). Measured afresh
/// each frame, a flare stepped on and off as an edge crossed it, where MCC's fades.
/// </remarks>
sealed class FlareVisibility
{
	public const string ShaderPath = "shaders/halo2_flare_visibility.shader";
	public const string SlotAttribute = "HaloFlareSlot";
	public const string TextureAttribute = "HaloFlareVisibility";
	public const string FrameAttribute = "HaloFlareFrame";
	public const string HasFrameAttribute = "HaloHasFlareFrame";

	// The shaders' Slots and Rows: a row of results per view rendering the scene, past the slots three columns naming
	// the view that wrote it.
	const int Slots = 1024;
	const int Rows = 4;
	const int TagColumns = 3;
	const int ScanInterval = 10;

	static Material _material;
	static readonly ConditionalWeakTable<Scene, FlareVisibility> ByScene = new();

	Texture _params;
	Texture _current;
	Texture _previous;
	CommandList _commands;
	bool _commandsRecorded;
	bool _hadDraws;
	Scene _scene;
	int _frame;

	readonly float[] _data = new float[Slots * 3 * 4];
	readonly Dictionary<ModelRenderer, int> _slots = new();
	readonly List<(ModelRenderer Renderer, IReadOnlyList<LensFlareModels.Flare> Flares, bool FirstPerson)> _renderers = new();
	readonly List<HaloStageDraws.Step> _steps = new();
	readonly HashSet<ModelRenderer> _seen = new();
	readonly List<ModelRenderer> _goneSlots = new();
	Scene _drawsScene;
	HaloStageDraws _draws;
	int _nextSlot;

	/// <summary>
	/// The command list to run after the opaque things (null if the shader can't be loaded).
	/// </summary>
	public CommandList Commands => _commands ??= Build();

	// Runs render without this scene's flare visibility blits, restoring them if active.
	internal static void Without( Scene scene, Action render )
	{
		if ( !scene.IsValid() || !ByScene.TryGetValue( scene, out var visibility ) || !visibility._commandsRecorded )
		{
			render();
			return;
		}

		visibility._commands.Reset();
		try
		{
			render();
		}
		finally
		{
			if ( visibility._commandsRecorded )
				visibility.RecordCommands();
		}
	}

	CommandList Build()
	{
		_material ??= Material.Create( "halo2/flare_visibility.vmat", ShaderPath );
		if ( _material is null )
			return null;

		_params = Texture.Create( Slots, 3, ImageFormat.RGBA32323232F ).WithData( new ReadOnlySpan<float>( _data ) ).Finish();
		_current = FloatTarget( "halo2 flare visibility" );
		_previous = FloatTarget( "halo2 flare visibility last" );

		return new CommandList( "Halo 2 lens flare visibility" );
	}

	void RecordCommands()
	{
		if ( _commands is null )
			return;
		_commands.Reset();
		_commands.Attributes.Set( "HaloFlareParams", _params );
		Pass( _commands, 0, _current, _previous );
		Pass( _commands, 1, _previous, _current );
		_commands.ClearRenderTarget();
		_commandsRecorded = true;
	}

	void ClearCommands()
	{
		if ( !_commandsRecorded || _commands is null )
			return;
		_commands.Reset();
		_commandsRecorded = false;
	}

	// Built rather than Texture.CreateRenderTarget( name, format, size ), which now swaps RGBA32323232F for RGBA8888.
	static Texture FloatTarget( string name ) =>
		Texture.CreateRenderTarget().WithFormat( ImageFormat.RGBA32323232F ).WithSize( Slots + TagColumns, Rows ).WithInitialColor( Color.Magenta ).Create( name );

	static void Pass( CommandList commands, int pass, Texture source, Texture target )
	{
		commands.ResourceBarrierTransition( target, ResourceState.RenderTarget, 0 );
		commands.SetRenderTarget( RenderTarget.From( target, null ) );
		commands.Attributes.Set( "HaloFlareSource", source );
		commands.Attributes.Set( "HaloFlarePass", pass );
		commands.Blit( _material );
		commands.ResourceBarrierTransition( target, ResourceState.PixelShaderResource, 0 );
	}

	/// <summary>
	/// Hands every lens flare renderer its slot and writes the slots' flares (where they are now) for this frame.
	/// </summary>
	public void Update( Scene scene )
	{
		if ( _scene != scene )
		{
			if ( _scene is not null )
				ByScene.Remove( _scene );
			_scene = scene;
			if ( scene.IsValid() )
				ByScene.AddOrUpdate( scene, this );
		}

		if ( Commands is null )
			return;

		if ( _frame++ % ScanInterval == 0 )
			Scan( scene );

		if ( _renderers.Count == 0 )
		{
			ClearCommands();
			if ( _hadDraws )
			{
				_steps.Clear();
				var activeDraws = DrawsFor( scene );
				if ( activeDraws is not null && activeDraws.Keep() )
					activeDraws.Update( _steps );
				_hadDraws = false;
			}
			return;
		}

		if ( !_commandsRecorded )
			RecordCommands();

		// With a live scene camera the flares draw after every transparent thing, right after a grab of the frame they add to (halo2_lens_flare.shader adds in gamma space); without one they stay in the game layer.
		var draws = DrawsFor( scene );
		var list = draws is not null && draws.Keep();

		Array.Clear( _data );
		_steps.Clear();
		var scale = Halo2Mount.WorldScale;
		foreach ( var (renderer, flares, firstPerson) in _renderers )
		{
			if ( !renderer.IsValid() || !_slots.TryGetValue( renderer, out var slot ) )
				continue;

			renderer.Attributes.Set( SlotAttribute, (float)slot );
			renderer.Attributes.Set( TextureAttribute, _current );

			if ( !renderer.Enabled || !renderer.GameObject.Active )
				continue;

			if ( list && !renderer.RenderOptions.Overlay )
			{
				if ( _steps.Count == 0 )
					_steps.Add( HaloStageDraws.Step.Grab( FrameAttribute, HasFrameAttribute ) );
				_steps.Add( HaloStageDraws.Step.Draw( renderer ) );
			}

			var transform = renderer.WorldTransform;
			for ( var j = 0; j < flares.Count && slot + j < Slots; j++ )
			{
				var flare = flares[j];
				var lens = flare.Lens;
				var sun = flare.Sun || lens.IsSun;
				var kind = (lens.Flags & 2) != 0 ? 3 : sun ? 2 : 1;
				var position = sun ? flare.Position : transform.PointToWorld( flare.Position );
				var forward = transform.Rotation * flare.Forward;
				Write( slot + j, 0, new Vector4( position, kind ) );
				Write( slot + j, 1, new Vector4( forward, lens.OcclusionRadius * scale ) );
				Write( slot + j, 2, new Vector4( Math.Clamp( lens.OcclusionOffsetDirection, 0, 2 ), (lens.Flags & 0x10) != 0 ? 1 : 0, (lens.Flags & 0x20) != 0 ? 1 : 0, firstPerson ? 1 : 0 ) );
			}
		}

		if ( list )
		{
			draws.Update( _steps );
			_hadDraws = _steps.Count > 0;
		}

		_params.Update( new ReadOnlySpan<float>( _data ), 0, 0, Slots, 3 );
	}

	HaloStageDraws DrawsFor( Scene scene )
	{
		if ( _drawsScene != scene )
		{
			_draws?.Delete();
			_drawsScene = scene;
			_draws = scene.IsValid() ? HaloStageDraws.For( scene, "halo2 flares", Stage.AfterTransparent ) : null;
		}

		return _draws;
	}

	void Write( int slot, int row, Vector4 value )
	{
		var at = (row * Slots + slot) * 4;
		_data[at] = value.x;
		_data[at + 1] = value.y;
		_data[at + 2] = value.z;
		_data[at + 3] = value.w;
	}

	/// <summary>
	/// Finds the scene's lens flare renderers; each keeps its slots while it lives (a slot's visibility is its history).
	/// </summary>
	void Scan( Scene scene )
	{
		_renderers.Clear();
		_seen.Clear();
		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			if ( LensFlareModels.FlaresOf( renderer.Model ) is not { Count: > 0 } flares )
				continue;

			if ( !_slots.ContainsKey( renderer ) )
			{
				if ( _nextSlot + flares.Count > Slots )
					Compact( _seen );
				if ( _nextSlot + flares.Count > Slots )
					continue;

				_slots[renderer] = _nextSlot;
				_nextSlot += flares.Count;
			}

			_seen.Add( renderer );
			_renderers.Add( (renderer, flares, OnViewModel( renderer )) );
		}

		if ( _slots.Count > _seen.Count )
		{
			_goneSlots.Clear();
			foreach ( var r in _slots.Keys )
			{
				if ( !_seen.Contains( r ) && !r.IsValid() )
					_goneSlots.Add( r );
			}
			for ( var i = 0; i < _goneSlots.Count; i++ )
				_slots.Remove( _goneSlots[i] );
			_goneSlots.Clear();
		}
		_seen.Clear();
	}

	// Whether a flare rides a renderer drawn in the overlay layer: a first person view model, whose own flares Halo 2
	// tests in its occlusion pass before it draws that weapon, so the weapon never hides them.
	static bool OnViewModel( ModelRenderer renderer )
	{
		for ( var go = renderer.GameObject.Parent; go.IsValid(); go = go.Parent )
			if ( go.GetComponent<ModelRenderer>() is { } holder && holder.RenderOptions.Overlay )
				return true;

		return false;
	}

	/// <summary>
	/// Hands out the slots again from 0 when they've run out (renderers come and go): their histories restart.
	/// </summary>
	void Compact( HashSet<ModelRenderer> keep )
	{
		_slots.Clear();
		_nextSlot = 0;
		foreach ( var renderer in keep )
		{
			var count = LensFlareModels.FlaresOf( renderer.Model )?.Count ?? 0;
			_slots[renderer] = _nextSlot;
			_nextSlot += count;
		}
	}

	public void Delete()
	{
		if ( _scene is not null )
		{
			ByScene.Remove( _scene );
			_scene = null;
		}
		_commands?.Reset();
		_commandsRecorded = false;
		_hadDraws = false;
		_draws?.Delete();
		_draws = null;
		_drawsScene = null;
		_steps.Clear();
		_params?.Dispose();
		_current?.Dispose();
		_previous?.Dispose();
	}
}
