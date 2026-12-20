using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam;

static class SceneCameras
{
	// The scene's live camera: its main one when that's on, else the first camera that is; null for none.
	public static CameraComponent Main( Scene scene ) => scene.Camera is { } main && main.IsValid() && main.Enabled
		? main
		: scene.GetAllComponents<CameraComponent>().FirstOrDefault( c => c.IsValid() && c.Enabled );

	// The field of view the camera renders this frame, with its modifiers' zoom; FieldOfView is only the unzoomed base.
	public static float ViewFieldOfView( this CameraComponent camera ) =>
		camera.View.FieldOfView is var fov && fov > 0 && float.IsFinite( fov ) ? fov : camera.FieldOfView;

	// That field of view as a vertical angle in degrees.
	public static float ViewVerticalFieldOfView( this CameraComponent camera )
	{
		var fov = camera.ViewFieldOfView();
		return camera.FovAxis == CameraComponent.Axis.Vertical ? fov
			: 2 * MathF.Atan( MathF.Tan( fov.DegreeToRadian() / 2 ) * Screen.Height / MathF.Max( 1, Screen.Width ) ).RadianToDegree();
	}
}

// Command lists a scene keeps on one camera at a time (which the editor's view runs too): added once to the camera, taken off it again when the camera or what's on it changes.
sealed class CameraLists
{
	readonly List<(CommandList List, Stage Stage)> _added = new();

	public CameraComponent Camera { get; private set; }

	// Starts on a camera, with nothing on it yet.
	public void Attach( CameraComponent camera )
	{
		Detach();
		Camera = camera;
	}

	public void Add( CommandList list, Stage stage, int order = 0 )
	{
		Camera.AddCommandList( list, stage, order );
		_added.Add( (list, stage) );
	}

	public void Detach()
	{
		if ( Camera.IsValid() )
		{
			foreach ( var (list, stage) in _added )
				Camera.RemoveCommandList( list, stage );
		}

		_added.Clear();
		Camera = null;
	}
}

// The object a scene loader leaves in a map's scene, named after the map (Prefix and its name), since a game can load the map into a scene of its own.
sealed class MapMarker( string tag, string prefix )
{
	public string Tag => tag;

	public GameObject Leave( string map )
	{
		var go = new GameObject( true, prefix + map );
		go.Tags.Add( tag );
		return go;
	}

	public GameObject Find( Scene scene ) =>
		scene.FindAllWithTag( tag ).FirstOrDefault( g => g.Name.StartsWith( prefix, StringComparison.Ordinal ) );

	public string MapOf( GameObject marker ) => marker.Name[prefix.Length..];

	// The map a scene shows: its marker's, else the scene's own (mount://<game>/maps/<map>.scene); null for none.
	public string MapOf( Scene scene ) => Find( scene ) is { } marker ? MapOf( marker ) : SourceMap( scene );

	static string SourceMap( Scene scene )
	{
		var path = scene.Source?.ResourcePath;
		return path is not null && path.Contains( "maps/", StringComparison.OrdinalIgnoreCase ) ? System.IO.Path.GetFileNameWithoutExtension( path ) : null;
	}
}
