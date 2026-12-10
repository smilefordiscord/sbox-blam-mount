namespace Sandbox.Mounting.Blam;

// Collision for an object a level places, the same in every game.
static class ObjectColliders
{
	// Collision for an object whose model has physics: fixed where the level puts it, or for a crate whose physics model Halo simulates (cones, bins, boxes) a body that falls and can be pushed or picked up, with the mass and damping the model's bodies carry; an object attached to a crate joins its body.
	// fixedBones and worldJoints: what holds a simulated crate's bodies to the world (HeldBodies).
	public static void Add( GameObject go, bool simulated = false, bool attached = false, bool world = false, List<string> fixedBones = null, List<WorldJoint> worldJoints = null )
	{
		var renderer = go.GetComponent<ModelRenderer>();
		if ( renderer?.Model is not { Physics.Parts.Count: > 0 } model )
			return;

		if ( simulated && renderer is not SkinnedModelRenderer { Sequence.Name.Length: > 0 } )
			AddSimulated( go, renderer, model, attached, fixedBones, worldJoints );
		else
			AddFixed( go, renderer, model, world );
	}

	// Static, or for one playing an animation keyframed to its bones, as Halo tests each collision BSP where its node is (Zanzibar's wheel blades, an open door).
	static void AddFixed( GameObject go, ModelRenderer renderer, Model model, bool world )
	{
		if ( renderer is SkinnedModelRenderer { Sequence.Name.Length: > 0 } animated )
		{
			var physics = go.AddComponent<ModelPhysics>();
			physics.Model = model;
			physics.Renderer = animated;
			physics.MotionEnabled = false;
			return;
		}

		if ( world )
			go.Tags.Add( "world" );
		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Static = true;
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
				AddHeld( go, fixedBones, worldJoints );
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
