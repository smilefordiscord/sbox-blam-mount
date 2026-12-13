using System;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Matrix4x4 = System.Numerics.Matrix4x4;

public readonly record struct VehicleTraceHit( bool Hit, float Fraction, float Distance, Vector3 Position,
	Vector3 Normal, Vector3 ContactVelocity, bool IsDynamicBody );

// Fraction measures travel along the segment, using the sphere center for sweeps. Exclude the vehicle itself.
public interface IVehiclePhysicsWorld
{
	VehicleTraceHit Raycast( Vector3 start, Vector3 end );
	VehicleTraceHit Spherecast( Vector3 start, Vector3 end, float radius );
}

// Position is the model origin. Velocities are world space at the center of mass.
public struct HavokVehicleBodyState
{
	public Vector3 Position;
	public Quaternion Rotation;
	public Vector3 LinearVelocity;
	public Vector3 AngularVelocity;

	public HavokVehicleBodyState() => Rotation = Quaternion.Identity;
}

public readonly record struct HavokVehiclePointState( float Compression, bool Grounded, bool Sliding, float NormalForce );

internal struct VehicleDrive
{
	public Vector3 Force, Torque;
	public float Steering, LeftSpeed, RightSpeed, Stop, Power, GravityAdjust, Lift;
	public Vector2 Throttle;
	public bool Brake, EBrake;
}

public sealed class HavokVehiclePhysics
{
	public const float Gravity = 4.1712594f;
	readonly HavokVehicleDefinition definition;
	readonly Contact[] contacts;
	readonly float inverseMass;
	Matrix4x4 inverseInertia;
	Matrix4x4 inertia;
	int count;

	public HavokVehiclePointState[] FrictionPoints { get; }
	public HavokVehiclePointState[] AntiGravityPoints { get; }
	public bool Grounded => count > 0;
	public Vector3 GroundNormal { get; private set; } = Vector3.UnitZ;
	public float LoadTorque { get; private set; }

	struct Contact
	{
		public int Index;
		public bool Hover, Driven, Locked, Sliding;
		public Vector3 Arm, Normal, Forward, Side, Surface;
		public float Compression, Bias, Softness, NormalImpulse, Speed, Grip;
		public Vector2 TangentImpulse;
	}

	public HavokVehiclePhysics( HavokVehicleDefinition definition )
	{
		this.definition = definition;
		inverseMass = 1f / Math.Max( definition.Mass, 0.001f );
		FrictionPoints = new HavokVehiclePointState[definition.FrictionPoints.Count];
		AntiGravityPoints = new HavokVehiclePointState[definition.AntiGravityPoints.Count];
		contacts = new Contact[FrictionPoints.Length + AntiGravityPoints.Length];
	}

	internal void Orient( Quaternion rotation )
	{
		var principal = rotation * definition.InertiaRotation;
		var axes = Matrix4x4.CreateFromQuaternion( principal.LengthSquared() > 0f ? Quaternion.Normalize( principal ) : rotation );
		var diagonal = Vector3.Max( definition.InertiaDiagonal, new Vector3( 0.001f ) );
		inertia = Matrix4x4.Transpose( axes ) * Matrix4x4.CreateScale( diagonal ) * axes;
		inverseInertia = Matrix4x4.Transpose( axes ) * Matrix4x4.CreateScale( Vector3.One / diagonal ) * axes;
	}

	internal Vector3 Torque( Vector3 acceleration ) => Vector3.TransformNormal( acceleration, inertia );
	Vector3 Acceleration( Vector3 torque ) => Vector3.TransformNormal( torque, inverseInertia );

	static float Ramp( float x, float a, float b ) =>
		a == b ? (x >= a ? 1f : 0f) : Math.Clamp( (x - a) / (b - a), 0f, 1f );

	// Linearize F(x - v*dt, v) at the current compression. Solve for end-of-step velocity.
	static void Spring( ref Contact c, float force, float stiffness, float damping, float dt )
	{
		var resistance = Math.Max( 0.0001f, damping + dt * stiffness );
		c.Bias = force / resistance;
		c.Softness = 1f / (dt * resistance);
	}

	void HoverContacts( in HavokVehicleBodyState body, IVehiclePhysicsWorld world, in VehicleDrive drive, float dt )
	{
		if ( drive.Power <= 0f ) return;
		var steer = Math.Clamp( definition.SteeringBankReactionScale * drive.Steering / MathF.PI, -1f, 1f );
		var bank = -steer * MathF.Abs( steer ) * (drive.Throttle.X < 0f ? -1f : 1f);
		if ( MathF.Abs( drive.Throttle.Y ) > MathF.Abs( bank ) ) bank = -drive.Throttle.Y;

		for ( var i = 0; i < AntiGravityPoints.Length; i++ )
		{
			var p = definition.AntiGravityPoints[i];
			var modulation = bank * p.LocalPosition.Y;
			modulation -= Math.Clamp( modulation, -0.1f, 0.1f );
			var scale = 1f + Math.Clamp( modulation, -1f, 1f ) * definition.AntiGravityBankLift;
			var height = p.Height * scale;
			var reach = p.Offset + p.Radius * scale + height;
			if ( height <= 0f || reach <= 0f ) continue;

			var start = body.Position + Vector3.Transform( p.LocalPosition, body.Rotation );
			var hit = world.Raycast( start, start - Vector3.UnitZ * reach );
			if ( !hit.Hit || hit.Normal.Z <= 0f ) continue;
			// The slope gate uses chassis up. Marker orientations often point sideways or down.
			var up = Vector3.Transform( Vector3.UnitZ, body.Rotation );
			var strength = drive.Power * p.Strength * Ramp( up.Z, p.NormalK0, p.NormalK1 ) / inverseMass;
			if ( strength <= 0f ) continue;
			var x = Math.Clamp( reach * (1f - hit.Fraction) / height, 0f, 1f );
			ref var c = ref contacts[count++];
			c = new Contact
			{
				Index = i, Hover = true, Compression = x, Normal = hit.Normal, Surface = hit.ContactVelocity,
				Arm = Vector3.Transform( p.LocalPosition - definition.CenterOfMass, body.Rotation )
			};
			Spring( ref c, strength * Gravity * x * x, strength * Gravity * 2f * x / height, strength * p.DampFactor, dt );
		}
	}

	void WheelContacts( in HavokVehicleBodyState body, IVehiclePhysicsWorld world, in VehicleDrive drive, float dt )
	{
		for ( var i = 0; i < FrictionPoints.Length; i++ )
		{
			var p = definition.FrictionPoints[i];
			if ( p.Radius <= 0f ) continue;
			var center = body.Position + Vector3.Transform( p.LocalPosition, body.Rotation );
			var sweep = Vector3.UnitZ * p.Radius;
			var hit = world.Spherecast( center + sweep, center, p.Radius );
			if ( !hit.Hit || hit.Normal.Z <= 0f ) continue;

			var depth = Math.Clamp( 1f - hit.Fraction, 0f, 1f ) * hit.Normal.Z * p.Radius;
			var k = Gravity / (inverseMass * Math.Max( 0.001f, definition.GroundDepth ));
			ref var c = ref contacts[count++];
			c = new Contact
			{
				Index = i, Compression = depth / p.Radius, Normal = hit.Normal, Surface = hit.ContactVelocity,
				Arm = Vector3.Transform( p.LocalPosition - definition.CenterOfMass, body.Rotation )
			};
			Spring( ref c, k * depth, k, definition.GroundDampFactor / inverseMass, dt );

			var angle = (p.Flags & HavokFrictionPointFlags.FrontTurning) != 0 ? drive.Steering :
				(p.Flags & HavokFrictionPointFlags.RearTurning) != 0 ? -drive.Steering : 0f;
			var forward = Vector3.Transform( new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0f ), body.Rotation );
			var side = Vector3.Cross( hit.Normal, forward );
			if ( side.LengthSquared() < 1e-8f ) continue;
			c.Side = Vector3.Normalize( side );
			c.Forward = Vector3.Cross( c.Side, c.Normal );
			var handbrake = drive.EBrake && (p.Flags & HavokFrictionPointFlags.AttachedToEBrake) != 0;
			c.Locked = handbrake || drive.Brake;
			c.Driven = !c.Locked && (p.Flags & HavokFrictionPointFlags.Powered) != 0;
			if ( c.Driven ) c.Speed = p.LocalPosition.Y > 0f ? drive.LeftSpeed : drive.RightSpeed;

			var slip = RelativeVelocity( body, c );
			var longitudinal = c.Driven || c.Locked ? Vector3.Dot( slip, c.Forward ) - c.Speed : 0f;
			var lateral = Vector3.Dot( slip, c.Side );
			var threshold = handbrake ? p.EBrakeMovingFrictionVelocityDiff : p.MovingFrictionVelocityDiff;
			var speed = MathF.Sqrt( longitudinal * longitudinal + lateral * lateral );
			c.Sliding = speed > threshold;
			// Blend at breakaway to avoid a discontinuous loss of steering force at high speed.
			var slipFraction = Ramp( speed, threshold, 1.5f * threshold );
			var coefficient = handbrake ? float.Lerp( p.EBrakeFriction, p.EBrakeMovingFriction, slipFraction ) :
				float.Lerp( definition.GroundFriction, definition.GroundMovingFriction, slipFraction );
			var weight = p.FractionOfTotalMass > 0f ? Math.Min( p.FractionOfTotalMass * FrictionPoints.Length, 1f ) : 1f;
			c.Grip = MathF.Sqrt( 0.9f * Math.Max( 0f, coefficient ) ) * weight *
				Ramp( hit.Normal.Z, definition.MinimumSlopeK, definition.MaximumSlopeK );
		}
	}

	static Vector3 RelativeVelocity( in HavokVehicleBodyState body, in Contact c ) =>
		body.LinearVelocity + Vector3.Cross( body.AngularVelocity, c.Arm ) - c.Surface;

	float EffectiveInverseMass( Vector3 arm, Vector3 axis )
	{
		var moment = Vector3.Cross( arm, axis );
		return inverseMass + Vector3.Dot( moment, Acceleration( moment ) );
	}

	void Apply( ref HavokVehicleBodyState body, Vector3 arm, Vector3 impulse )
	{
		body.LinearVelocity += impulse * inverseMass;
		body.AngularVelocity += Acceleration( Vector3.Cross( arm, impulse ) );
	}

	void Solve( ref HavokVehicleBodyState body, ref Contact c, float normalLimit )
	{
		var speed = Vector3.Dot( RelativeVelocity( body, c ), c.Normal );
		var delta = (c.Bias - speed - c.Softness * c.NormalImpulse) / (EffectiveInverseMass( c.Arm, c.Normal ) + c.Softness);
		var normal = Math.Max( 0f, c.NormalImpulse + delta );
		Apply( ref body, c.Arm, (normal - c.NormalImpulse) * c.Normal );
		c.NormalImpulse = normal;
		if ( c.Grip <= 0f ) return;

		var velocity = RelativeVelocity( body, c );
		var tangent = c.TangentImpulse;
		if ( c.Driven || c.Locked )
			tangent.X += (c.Speed - Vector3.Dot( velocity, c.Forward )) / EffectiveInverseMass( c.Arm, c.Forward );
		// Allow lateral scrub at speed, especially for treads pivoting around the hull center.
		var scrub = definition.Kind == HavokVehicleKind.HumanTank ? 12f : Math.Min( 2f, MathF.Abs( c.Speed ) * 0.25f );
		var compliance = scrub * inverseMass;
		tangent.Y -= (Vector3.Dot( velocity, c.Side ) + compliance * tangent.Y) /
			(EffectiveInverseMass( c.Arm, c.Side ) + compliance);
		var limit = c.Grip * Math.Min( normal, normalLimit );
		if ( tangent.LengthSquared() > limit * limit ) tangent *= limit / tangent.Length();
		var change = tangent - c.TangentImpulse;
		Apply( ref body, c.Arm, c.Forward * change.X + c.Side * change.Y );
		c.TangentImpulse = tangent;
	}

	internal void Step( ref HavokVehicleBodyState body, IVehiclePhysicsWorld world, in VehicleDrive drive, float dt )
	{
		count = 0;
		LoadTorque = 0f;
		Array.Clear( AntiGravityPoints );
		Array.Clear( FrictionPoints );
		if ( Vector3.Transform( Vector3.UnitZ, body.Rotation ).Z > 0f )
			HoverContacts( body, world, drive, dt );
		WheelContacts( body, world, drive, dt );

		var normal = Vector3.Zero;
		var surface = Vector3.Zero;
		for ( var i = 0; i < count; i++ )
		{
			normal += contacts[i].Normal;
			surface += contacts[i].Surface;
		}
		GroundNormal = Grounded ? Vector3.Normalize( normal ) : Vector3.UnitZ;
		var gravity = -Vector3.UnitZ * (Gravity * definition.GravityScale * (1f - drive.Lift));
		gravity -= drive.GravityAdjust * (gravity - GroundNormal * Vector3.Dot( gravity, GroundNormal ));
		body.LinearVelocity += (gravity + drive.Force * inverseMass) * dt;
		body.AngularVelocity += Acceleration( drive.Torque ) * dt;
		if ( !Grounded ) return;

		var limit = definition.MaximumNormalForceContribution > 0f ?
			definition.MaximumNormalForceContribution * dt / inverseMass : float.MaxValue;
		for ( var pass = 0; pass < 6; pass++ )
			for ( var i = 0; i < count; i++ )
				Solve( ref body, ref contacts[i], limit );

		for ( var i = 0; i < count; i++ )
		{
			ref var c = ref contacts[i];
			var states = c.Hover ? AntiGravityPoints : FrictionPoints;
			states[c.Index] = new( c.Compression, true, c.Sliding, c.NormalImpulse / dt );
			if ( c.Driven ) LoadTorque -= c.TangentImpulse.X / dt;
		}

		surface /= count;
		var relative = body.LinearVelocity - surface;
		var horizontal = new Vector3( relative.X, relative.Y, 0f );
		body.LinearVelocity -= horizontal * (1f - MathF.Exp( -dt * (definition.LinearDamping + 8f * drive.Stop) ));
		body.AngularVelocity *= MathF.Exp( -dt * definition.AngularDamping );
		body.AngularVelocity.Z *= MathF.Exp( -dt * 6f * drive.Stop );
	}
}
