namespace Sandbox.Mounting.Blam;

// Holds the bodies Halo fixes in place (a crane's base, an awning's mount) still in a simulated object's ModelPhysics, so the parts jointed to them swing from them instead of the whole object falling.
sealed class FixedBodies : Component
{
	[Property] public List<string> Bones { get; set; } = [];

	protected override void OnStart()
	{
		if ( IsProxy || GetComponent<ModelPhysics>() is not { Model: { } model } physics )
			return;

		var fixedBones = Bones.Select( b => model.Bones.GetBone( b )?.Index ?? -1 ).ToHashSet();
		foreach ( var body in physics.Bodies )
		{
			if ( fixedBones.Contains( body.Bone ) && body.Component.IsValid() )
				body.Component.MotionEnabled = false;
		}
	}
}
