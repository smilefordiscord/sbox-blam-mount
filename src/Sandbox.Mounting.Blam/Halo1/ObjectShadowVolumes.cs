using Sandbox.Internal;
using Blam.Halo1;

namespace Sandbox.Mounting.Blam.Halo1;

// Hands halo1_environment.shader the nearest shadow casters' bounding spheres each frame, so their shadows stop where Halo's did instead of falling through floors.
// Added to live scenes of a Halo CE level the way MirrorReflections is.
sealed class ObjectShadowVolumes : Component, Component.ExecuteInEditor, IPreRenderSubscriber
{
	// A Halo model's casting sphere is its object's lighting shape; a game's own model's is its bounds'. A culled renderer casts no shadow.
	readonly ShadowCasters<ObjectLightingShape> _casters = new( "halo shadow casters", null, MovingObjectLights.ShapeOf, ( renderer, shape ) =>
	{
		if ( RenderCulling.IsCulled( renderer ) )
			return null;
		if ( shape is not null )
			return new Vector4( MovingObjectLights.Center( renderer, shape ), shape.Radius * HaloCeMount.WorldScale * renderer.WorldScale.x );

		var bounds = renderer.Bounds;
		return new Vector4( bounds.Center, bounds.Size.Length * 0.5f );
	} );

	protected override void OnDisabled() => _casters.Clear( Scene );

	// IPreRenderSubscriber is what gets OnPreRender called (see MirrorReflections).
	protected override void OnPreRender() => _casters.Upload( Scene, SceneCameras.Main( Scene )?.WorldPosition ?? Vector3.Zero );

	// Watching for scenes of a Halo CE level.
	static readonly SceneFeature Feature = SceneFeature.Of<ObjectShadowVolumes>( "halo object shadow volumes", typeof( HaloCeMount ), scene => MovingObjectLights.MapOf( scene ) is not null, "Couldn't add Halo object shadow volumes" );

	public static void Watch() => SceneWatcher.Watch( Feature );
}
