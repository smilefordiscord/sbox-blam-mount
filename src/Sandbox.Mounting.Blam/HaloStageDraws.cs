using System.Runtime.CompilerServices;
using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam;

// One of Halo's ordered groups as a command list on the scene's camera at one render stage: frame grabs, blits and renderers drawn in Halo's order, the renderers taken out of the game layer while the list draws them.
// The editor's viewport runs the scene camera's lists too, and a list's grabs are per view, so every view draws the group from its own eye in the same order.
sealed class HaloStageDraws
{
	public enum StepKind { Grab, Draw, Blit }

	public readonly record struct Step( StepKind Kind, Renderer Renderer, string Name, string HasName, Material Material, RenderAttributes Attributes )
	{
		// A copy of the frame so far as Name for the steps after it, with HasName set true for them.
		public static Step Grab( string name, string hasName = null ) => new( StepKind.Grab, null, name, hasName, null, null );

		// The renderer's scene object, with its own materials and object attributes (which win over the list's).
		public static Step Draw( Renderer renderer ) => new( StepKind.Draw, renderer, null, null, null, null );

		public static Step Blit( Material material, RenderAttributes attributes = null ) => new( StepKind.Blit, null, null, null, material, attributes );
	}

	static readonly ConditionalWeakTable<Scene, List<HaloStageDraws>> _byScene = new();
	static long _attachCount;

	public readonly string Name;
	public readonly Stage Stage;
	public readonly int Order;
	public readonly CommandList Commands;

	readonly Scene _scene;
	CameraComponent _camera;
	long _attachedAt;

	readonly List<Step> _built = new();
	readonly List<bool> _builtActive = new();
	bool _everBuilt;

	// Each renderer taken out of the game layer, with the RenderOptions.Game it had.
	readonly Dictionary<Renderer, bool> _excluded = new();
	readonly HashSet<Renderer> _drawing = new();
	readonly List<Renderer> _release = new();

	HaloStageDraws( Scene scene, string name, Stage stage, int order )
	{
		_scene = scene;
		Name = name;
		Stage = stage;
		Order = order;
		Commands = new CommandList( name );
	}

	// The scene's list of this name, made the first time it's asked for.
	public static HaloStageDraws For( Scene scene, string name, Stage stage, int order = 0 )
	{
		var holders = _byScene.GetOrCreateValue( scene );
		foreach ( var holder in holders )
		{
			if ( holder.Name == name )
				return holder;
		}

		var made = new HaloStageDraws( scene, name, stage, order );
		holders.Add( made );
		return made;
	}

	// A list never attached by itself, for Without to run in place of the attached ones; it excludes nothing from the game layer.
	public static HaloStageDraws Unattached( string name, Stage stage, int order = 0 ) => new( null, name, stage, order );

	public CameraComponent Camera => _camera;

	public bool Attached => _camera.IsValid();

	// The camera Halo's lists live on: the scene's own camera while it's enabled, on Borealis only; the editor's viewport runs only that camera's lists.
	public static CameraComponent LiveCamera( Scene scene )
	{
		if ( !Borealis.Active || !scene.IsValid() )
			return null;

		var camera = scene.Camera;
		return camera.IsValid() && camera.Active ? camera : null;
	}

	// Keeps the list on the scene's live camera and says whether it's on one; when there's none every renderer goes back to the game layer.
	public bool Keep()
	{
		if ( _scene is null )
			return false;

		var camera = LiveCamera( _scene );
		if ( camera != _camera )
		{
			Detach();
			if ( camera is not null )
			{
				camera.AddCommandList( Commands, Stage, Order );
				_camera = camera;
				_attachedAt = ++_attachCount;
			}
		}

		if ( _camera is null )
			ReleaseAll();

		return _camera is not null;
	}

	// Takes the renderer out of the game layer while the list is on a live camera; false means the caller keeps drawing it its old way.
	public bool Exclusive( Renderer renderer )
	{
		if ( !renderer.IsValid() || !Keep() )
		{
			Release( renderer );
			return false;
		}

		if ( !_excluded.ContainsKey( renderer ) )
		{
			_excluded[renderer] = renderer.RenderOptions.Game;
			renderer.RenderOptions.Game = false;
		}

		return true;
	}

	// Puts the renderer back in the game layer as it was before Exclusive.
	public void Release( Renderer renderer )
	{
		if ( renderer is null || !_excluded.Remove( renderer, out var game ) )
			return;

		if ( renderer.IsValid() )
			renderer.RenderOptions.Game = game;
	}

	public void ReleaseAll()
	{
		foreach ( var (renderer, game) in _excluded )
		{
			if ( renderer.IsValid() )
				renderer.RenderOptions.Game = game;
		}

		_excluded.Clear();
	}

	// Records the steps when they differ from the last ones; renderers drawn are made exclusive, those no longer drawn are released. False when the list isn't on a camera (the steps aren't recorded then).
	public bool Update( IReadOnlyList<Step> steps )
	{
		if ( _scene is not null && !Keep() )
			return false;

		_drawing.Clear();
		foreach ( var step in steps )
		{
			if ( step.Kind == StepKind.Draw && step.Renderer.IsValid() )
				_drawing.Add( step.Renderer );
		}

		if ( _scene is not null )
		{
			_release.Clear();
			foreach ( var renderer in _excluded.Keys )
			{
				if ( !_drawing.Contains( renderer ) )
					_release.Add( renderer );
			}

			foreach ( var renderer in _release )
				Release( renderer );

			foreach ( var renderer in _drawing )
				Exclusive( renderer );
		}

		if ( !Changed( steps ) )
			return true;

		Record( steps );
		return true;
	}

	bool Changed( IReadOnlyList<Step> steps )
	{
		if ( !_everBuilt || steps.Count != _built.Count )
			return true;

		for ( int i = 0; i < steps.Count; i++ )
		{
			if ( steps[i] != _built[i] || _builtActive[i] != IsActive( steps[i] ) )
				return true;
		}

		return false;
	}

	static bool IsActive( in Step step ) => step.Renderer is null || step.Renderer.IsValid() && step.Renderer.Active;

	void Record( IReadOnlyList<Step> steps )
	{
		_built.Clear();
		_builtActive.Clear();
		_everBuilt = true;
		Commands.Reset();

		foreach ( var step in steps )
		{
			_built.Add( step );
			_builtActive.Add( IsActive( step ) );

			switch ( step.Kind )
			{
				case StepKind.Grab:
					Commands.Attributes.GrabFrameTexture( step.Name );
					if ( step.HasName is not null )
						Commands.Attributes.Set( step.HasName, true );
					break;

				case StepKind.Draw:
					if ( IsActive( step ) )
						Commands.DrawRenderer( step.Renderer );
					break;

				case StepKind.Blit:
					if ( step.Material is not null )
						Commands.Blit( step.Material, step.Attributes );
					break;
			}
		}
	}

	void Detach()
	{
		if ( _camera.IsValid() )
			_camera.RemoveCommandList( Commands, Stage );
		_camera = null;
	}

	// Takes the list off its camera, gives every renderer back to the game layer and forgets the list.
	public void Delete()
	{
		Detach();
		ReleaseAll();
		_built.Clear();
		_builtActive.Clear();
		_everBuilt = false;

		if ( _scene is not null && _byScene.TryGetValue( _scene, out var holders ) )
			holders.Remove( this );
	}

	// Renders with every Halo list off the camera and the given lists on it instead, then puts them back as they were: for main-thread RenderToTexture views of the scene camera, which run its lists whatever their render tags say.
	public static void Without( CameraComponent camera, Action render, IEnumerable<HaloStageDraws> instead = null, IEnumerable<(CommandList List, Stage Stage, int Order)> others = null )
	{
		if ( !camera.IsValid() )
		{
			render();
			return;
		}

		var removed = new List<HaloStageDraws>();
		if ( camera.Scene is { } scene && _byScene.TryGetValue( scene, out var holders ) )
		{
			foreach ( var holder in holders )
			{
				if ( holder._camera == camera )
					removed.Add( holder );
			}
		}

		var otherList = others?.ToList() ?? [];
		var insteadList = instead?.ToList() ?? [];

		foreach ( var holder in removed )
			camera.RemoveCommandList( holder.Commands, holder.Stage );
		foreach ( var other in otherList )
			camera.RemoveCommandList( other.List, other.Stage );
		foreach ( var holder in insteadList )
			camera.AddCommandList( holder.Commands, holder.Stage, holder.Order );

		try
		{
			render();
		}
		finally
		{
			foreach ( var holder in insteadList )
				camera.RemoveCommandList( holder.Commands, holder.Stage );

			// Back in the order they were first attached, so lists of equal order keep their places among each other.
			foreach ( var holder in removed.OrderBy( h => h._attachedAt ) )
				camera.AddCommandList( holder.Commands, holder.Stage, holder.Order );
			foreach ( var other in otherList )
				camera.AddCommandList( other.List, other.Stage, other.Order );
		}
	}
}
