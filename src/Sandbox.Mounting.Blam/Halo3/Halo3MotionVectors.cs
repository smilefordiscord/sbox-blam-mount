using System.Reflection;

namespace Sandbox.Mounting.Blam.Halo3;

// Asks s&box for objects' own motion while the per pixel motion blur is on: Borealis resolves it only for a camera whose post-processing says it reads it (internal to the engine, so by reflection), and Halo3PostFx is a command list, not a post-process.
sealed class Halo3MotionVectors : BasePostProcess<Halo3MotionVectors>
{
	static readonly PropertyInfo PostProcess = typeof( CameraComponent ).GetProperty( "PostProcess", BindingFlags.Instance | BindingFlags.NonPublic );
	static MethodInfo _readsMotion;

	public static Halo3MotionVectors AddTo( CameraComponent camera )
	{
		if ( PostProcess is null || !camera.IsValid() )
			return null;
		var component = camera.GameObject.AddComponent<Halo3MotionVectors>();
		component.Flags |= ComponentFlags.NotSaved | ComponentFlags.Hidden;
		return component;
	}

	public override void Render()
	{
		if ( !Halo3SceneUpkeep.PostFxEnabled || !Halo3SceneUpkeep.MotionBlurEnabled || Halo3SceneUpkeep.MotionBlurClassic )
			return;
		if ( PostProcess?.GetValue( Camera ) is not { } layers )
			return;
		_readsMotion ??= layers.GetType().GetMethod( "LastLayerReadsMotion", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic );
		_readsMotion?.Invoke( layers, null );
	}
}
