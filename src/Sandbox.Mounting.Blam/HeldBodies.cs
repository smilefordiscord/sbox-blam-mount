namespace Sandbox.Mounting.Blam;

// Holds a simulated object's bodies to the world where it's placed: the ones Halo fixes in place (a crane's base, an awning's mount) stay still, so the parts jointed to them swing from them instead of the whole object falling, and the ones Halo joints to the world (a hanging light, Headlong's hanging beam) hang from there.
sealed class HeldBodies : Component
{
	[Property] public List<string> FixedBones { get; set; } = [];
	[Property] public List<WorldJoint> Joints { get; set; } = [];

	protected override void OnStart()
	{
		if ( IsProxy )
			return;

		var physics = GetComponent<ModelPhysics>();
		var bones = physics?.Model?.Bones;
		Rigidbody BodyOn( string bone )
		{
			if ( physics is null )
				return GetComponent<Rigidbody>();

			var index = bones?.GetBone( bone )?.Index ?? -1;
			return physics.Bodies.FirstOrDefault( b => b.Bone == index && b.Component.IsValid() ).Component;
		}

		foreach ( var bone in FixedBones )
		{
			if ( BodyOn( bone ) is { } body )
				body.MotionEnabled = false;
		}

		foreach ( var joint in Joints )
		{
			if ( BodyOn( joint.Bone ) is { } body )
				joint.Create( body.GameObject, WorldTransform );
		}
	}
}

// A joint from a simulated object's body to the world: Frame is its frame on the body in the model's space, Anchor the world's in the object's, both as the object is placed.
// A hinge turns about their z axes; a ball joint's swing limit holds their z axes within that angle of each other. Angles are degrees, no twist limit where its bounds are equal.
public sealed class WorldJoint
{
	public string Bone { get; set; }
	public bool Hinge { get; set; }
	public Transform Frame { get; set; }
	public Transform Anchor { get; set; }
	public Vector2 TwistLimit { get; set; }
	public float SwingLimit { get; set; }

	public void Create( GameObject body, Transform objectTransform )
	{
		Joint joint;
		var limited = TwistLimit.x != TwistLimit.y;
		if ( Hinge )
		{
			var hinge = body.AddComponent<HingeJoint>( false );
			hinge.LimitEnabled = limited;
			hinge.MinAngle = TwistLimit.x;
			hinge.MaxAngle = TwistLimit.y;
			joint = hinge;
		}
		else
		{
			var ball = body.AddComponent<BallJoint>( false );
			ball.SwingLimitEnabled = SwingLimit > 0;
			ball.SwingLimit = new Vector2( 0, SwingLimit );
			ball.TwistLimitEnabled = limited;
			ball.TwistLimit = TwistLimit;
			joint = ball;
		}

		joint.Attachment = Joint.AttachmentMode.LocalFrames;
		joint.LocalFrame1 = Joint.GetBodyLocalFrame( body, objectTransform.ToWorld( Frame ) );
		joint.LocalFrame2 = Joint.GetBodyLocalFrame( body.Scene, objectTransform.ToWorld( Anchor ) );
		joint.Enabled = true;
	}
}
