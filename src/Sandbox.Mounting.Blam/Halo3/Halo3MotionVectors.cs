namespace Sandbox.Mounting.Blam.Halo3;

// Asks s&box for objects' own motion while the per pixel motion blur is on: Borealis resolves it only for a camera whose post-processing says it reads it (internal to the engine, see EngineInternals), and Halo3PostFx is a command list, not a post-process.
sealed class Halo3MotionVectors : BasePostProcess<Halo3MotionVectors>
{
	public static Halo3MotionVectors AddTo( CameraComponent camera )
	{
		if ( !EngineInternals.CanReadMotion || !camera.IsValid() )
			return null;
		var component = camera.GameObject.AddComponent<Halo3MotionVectors>();
		component.Flags |= ComponentFlags.NotSaved | ComponentFlags.Hidden;
		return component;
	}

	public override void Render()
	{
		if ( Halo3SceneUpkeep.MotionBlurScale <= 0 )
			return;
		EngineInternals.LastLayerReadsMotion( Camera );
	}
}
