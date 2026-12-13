namespace Sandbox.Mounting.Blam;

// Collision for an object a level places, the same in every game.
static class ObjectColliders
{
	// Collision for an object whose model has physics: fixed where the level puts it, or for a crate whose physics model Halo simulates (cones, bins, boxes) a body that falls and can be pushed or picked up, with the mass and damping the model's bodies carry; an object attached to a crate joins its body.
	// fixedBones and worldJoints: what holds a simulated crate's bodies to the world (HeldBodies).
	public static void Add( GameObject go, bool simulated = false, bool attached = false, bool world = false, List<string> fixedBones = null, List<WorldJoint> worldJoints = null, bool animated = false )
	{
		var renderer = go.GetComponent<ModelRenderer>();
		if ( renderer?.Model is not { Physics.Parts.Count: > 0 } model )
			return;

		var moves = renderer is SkinnedModelRenderer skinned && (animated || skinned is { Sequence.Name.Length: > 0 });
		if ( simulated && !moves )
			AddSimulated( go, renderer, model, attached, fixedBones, worldJoints );
		else
			AddFixed( go, renderer, model, world, animated );
	}

	// Static, or for one playing/driven by an animation keyframed to its bones by MovingGeometry in play mode (Zanzibar's wheel and blades, doors, platforms, switches).
	// Never attaches ModelPhysics/Rigidbody here: MovingGeometry creates direct keyframed PhysicsBodies (Component = renderer) so Sandbox's Physgun can never hover, grab or unfreeze map machinery, while static ModelCollider serves editor scenes and frame-0 fallback.
	static void AddFixed( GameObject go, ModelRenderer renderer, Model model, bool world, bool animated )
	{
		if ( world )
			go.Tags.Add( "world" );

		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Static = true;

		if ( renderer is SkinnedModelRenderer skinned && (animated || skinned is { Sequence.Name.Length: > 0 }) )
			go.Tags.Add( MovingGeometry.Tag );
	}

	// As s&box's Prop: one body is a collider with a rigidbody, several (jointed as in their default pose) a ModelPhysics.
	// A single body with a fixed part stays where it is.
	static void AddSimulated( GameObject go, ModelRenderer renderer, Model model, bool attached, List<string> fixedBones, List<WorldJoint> worldJoints )
	{
		var held = !attached && (fixedBones is { Count: > 0 } || worldJoints is { Count: > 0 });
		if ( model.Physics.Parts.Count > 1 && !attached && renderer is SkinnedModelRenderer skinned )
		{
			var physics = go.AddComponent<ModelPhysics>();
			physics.Model = model;
			physics.Renderer = skinned;
			if ( held )
			{
				// Anchored/fixed-base multi-body props (Zanzibar's bridge/awnings, Icebox's bridge, High Ground's hatch)
				// must keep their root GameObject transform stationary when hinged child bodies swing down.
				physics.IgnoreRoot = true;
				AddHeld( go, fixedBones, worldJoints );
			}
			return;
		}

		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Static = false;
		if ( attached )
			return;

		var part = model.Physics.Parts[0];
		var body = go.AddComponent<Rigidbody>();
		body.MassOverride = model.Physics.Parts.Sum( p => p.Mass );
		body.LinearDamping = part.LinearDamping;
		body.AngularDamping = part.AngularDamping;
		if ( fixedBones is { Count: > 0 } )
			body.MotionEnabled = false;
		else if ( held )
			AddHeld( go, null, worldJoints );
	}

	static void AddHeld( GameObject go, List<string> fixedBones, List<WorldJoint> worldJoints )
	{
		var held = go.AddComponent<HeldBodies>();
		held.FixedBones = fixedBones ?? [];
		held.Joints = worldJoints ?? [];
	}
}
