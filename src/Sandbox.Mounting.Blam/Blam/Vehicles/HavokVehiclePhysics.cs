using System;
using System.Collections.Generic;

namespace Blam.Vehicles;

using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// One friction point as Halo's physics instance holds it for a tick, and what the tick found.
public sealed class FrictionPointState
{
	internal FrictionPointState( HavokFrictionPointDefinition definition ) => Definition = definition;

	public HavokFrictionPointDefinition Definition { get; }

	// Set by the vehicle type before the forces are computed.
	public Quaternion Frame { get; internal set; } = Quaternion.Identity;
	public float CurrentRadius { get; internal set; }
	public float WheelSpeed { get; internal set; }
	public bool Braking { get; internal set; }
	public bool EBraked { get; internal set; }
	public bool Destroyed { get; internal set; }

	public Vector3 Position { get; internal set; }
	public bool Grounded { get; internal set; }
	public bool Sliding { get; internal set; }
	public float Compression { get; internal set; }
	public float NormalForce { get; internal set; }
	public Vector3 Normal { get; internal set; }
	public Vector3 ContactPosition { get; internal set; }
	public Vector3 Force { get; internal set; }
	public float LateralSpeed { get; internal set; }
	public float RollingSpeed { get; internal set; }

	// Halo plays impact effects with max(lateral speed - threshold, 0).
	public float SlipVolume => MathF.Max( LateralSpeed - Definition.MovingFrictionVelocityDiff, 0f );

	public bool HasGround { get; internal set; }
	public string GroundMaterial { get; internal set; }
	internal Vector3 PlanePoint, PlaneNormal, PlaneVelocity;
	internal bool PlaneMoving;
	internal float QueryDistance;
	internal object PlaneBody;
}

public sealed class AntiGravityPointState
{
	internal AntiGravityPointState( HavokAntiGravityPointDefinition definition ) => Definition = definition;

	public HavokAntiGravityPointDefinition Definition { get; }
	public float Strength { get; internal set; }
	public float Oscillation { get; internal set; }
	public Vector3 Position { get; internal set; }
	public bool Active { get; internal set; }
	public float Compression { get; internal set; }
	public float Force { get; internal set; }
	public string GroundMaterial { get; internal set; }
}

// Halo's havok_vehicle_physics instance: friction-point and anti-gravity forces summed once per tick and applied as a velocity change.
public sealed class HavokVehiclePhysics
{
	public const float Gravity = HavokVehicleRules.Gravity;

	readonly HavokVehicleDefinition definition;
	readonly HavokVehicleRules rules;
	float Dt => rules.TickLength;
	readonly VehicleInertia inertia;
	int? lastGroundUpdate;

	// The object's ground-query stagger slot: Halo also re-queries on ticks where (game tick + slot) is a multiple of the period.
	public int? GroundQuerySlot { get; set; }

	public HavokVehiclePhysics( HavokVehicleDefinition definition, HavokVehicleRules rules )
	{
		this.definition = definition;
		this.rules = rules;
		inertia = new VehicleInertia( definition.InertiaDiagonal, definition.InertiaRotation );
		FrictionPoints = new FrictionPointState[definition.FrictionPoints.Count];
		for ( var i = 0; i < FrictionPoints.Length; i++ )
			FrictionPoints[i] = new FrictionPointState( definition.FrictionPoints[i] ) { CurrentRadius = definition.FrictionPoints[i].Radius };
		AntiGravityPoints = new AntiGravityPointState[definition.AntiGravityPoints.Count];
		for ( var i = 0; i < AntiGravityPoints.Length; i++ )
			AntiGravityPoints[i] = new AntiGravityPointState( definition.AntiGravityPoints[i] );
	}

	public FrictionPointState[] FrictionPoints { get; }
	public AntiGravityPointState[] AntiGravityPoints { get; }
	public VehicleInertia Inertia => inertia;

	readonly List<VehicleReaction> reactions = new();
	public IReadOnlyList<VehicleReaction> Reactions => reactions;

	// Inputs Halo copies into the instance.
	public Vector3 Throttle { get; set; }
	public float Steering { get; set; }

	// Results of the last Compute/Apply.
	public Vector3 Force { get; private set; }
	public Vector3 Torque { get; private set; }
	public float LoadTorque { get; private set; }
	public bool GroundedForDamping { get; private set; }
	public int GroundedCount { get; private set; }
	public int GripCount { get; private set; }
	public int ActiveAntiGravityCount { get; private set; }
	public int NotFirmlyGroundedMask { get; private set; }
	public float MeanAntiGravityCompression { get; private set; }

	// Points whose contact is firm (grounded and not sliding), as the object's mask counts them.
	public int FirmlyGroundedCount
	{
		get
		{
			var count = 0;
			for ( var i = 0; i < FrictionPoints.Length; i++ )
				if ( (NotFirmlyGroundedMask & (1 << i)) == 0 ) count++;
			return count;
		}
	}

	public bool AnyFrictionPointGrounded
	{
		get
		{
			foreach ( var point in FrictionPoints )
				if ( point.Grounded ) return true;
			return false;
		}
	}

	// Fresh instance for the tick: frames, radii and flags back to the tag's, before the type writes its own.
	public void Begin( in HavokVehicleBodyState body, bool eBrake )
	{
		Steering = 0f;
		foreach ( var point in FrictionPoints )
		{
			var d = point.Definition;
			// Both games steer the wheel heading from the vehicle's frame; the markers' own rotations (the H2 Warthog's are yawed 90 degrees) play no part.
			point.Frame = body.Rotation;
			point.Position = body.Position + Vector3.Transform( d.LocalPosition, body.Rotation );
			point.CurrentRadius = d.Radius;
			point.EBraked = (d.Flags & HavokFrictionPointFlags.AttachedToEBrake) != 0 && eBrake;
			point.Braking = false;
			point.WheelSpeed = 0f;
		}
		foreach ( var point in AntiGravityPoints )
			point.Position = body.Position + Vector3.Transform( point.Definition.LocalPosition, body.Rotation );
	}

	// Steering rotation about the vehicle's up axis for front (+angle) and rear (-angle) turning points.
	public void SteerPoints( in HavokVehicleBodyState body, float angle )
	{
		foreach ( var point in FrictionPoints )
		{
			var flags = point.Definition.Flags;
			var turn = (flags & HavokFrictionPointFlags.FrontTurning) != 0 ? angle : (flags & HavokFrictionPointFlags.RearTurning) != 0 ? -angle : 0f;
			if ( turn != 0f ) point.Frame = Quaternion.Normalize( point.Frame * Quaternion.CreateFromAxisAngle( Vector3.UnitZ, turn ) );
		}
	}

	// havok_vehicle_physics_compute: returns whether the friction points hold the vehicle firmly enough for parked damping.
	// How far a point's ground query reaches: hits come out to Havok's collision tolerance past the sphere, and Halo 3's phantom spheres keep the tag radius while a lean shrinks the point.
	float QueryRadius( FrictionPointState point ) => (rules.GroundPhantom ? point.Definition.Radius : point.CurrentRadius) + rules.GroundQueryTolerance;

	public bool Compute( in HavokVehicleBodyState body, IVehiclePhysicsWorld world, int gameTick, bool localDriver )
	{
		reactions.Clear();
		var force = Vector3.Zero;
		var torque = Vector3.Zero;
		var load = 0f;
		var mass = definition.Mass;
		var com = body.CenterOfMass( definition );
		var up = body.Up;
		var minK = definition.MinimumSlopeK;
		var maxK = definition.MaximumSlopeK;

		AntiGravity( body, world, com, up, gameTick, ref force, ref torque );

		var period = localDriver ? definition.MaximumUpdatePeriod : definition.MaximumRemoteUpdatePeriod;
		var ticks = Math.Max( 1, (int)MathF.Round( period * rules.TicksPerSecond ) );
		var update = lastGroundUpdate is not { } last || gameTick - last >= ticks || (GroundQuerySlot is { } slot && (gameTick + slot) % ticks == 0);
		if ( update ) lastGroundUpdate = gameTick;
		// Both games query 8-sphere multispheres, and a hit lands in the slot of its sphere index whichever multisphere it came from: a later point's sphere stands in for point i mod 8 when closer.
		var slots = rules.FrictionSphereLimit < int.MaxValue ? rules.FrictionSphereLimit : 0;

		var onMoving = false;
		var grounded = 0;
		var grip = 0;
		var active = 0;
		var mask = 0;
		for ( var i = 0; i < FrictionPoints.Length; i++ )
		{
			var point = FrictionPoints[i];
			var d = point.Definition;
			point.Grounded = point.Sliding = false;
			point.Compression = point.NormalForce = point.LateralSpeed = point.RollingSpeed = 0f;
			point.Force = Vector3.Zero;
			if ( i < 32 ) mask |= 1 << i;
			if ( point.Destroyed ) continue;
			active++;

			var offset = point.Position - com;
			var velocity = body.LinearVelocity + Vector3.Cross( body.AngularVelocity, offset );
			if ( i >= rules.FrictionSphereLimit )
			{
				point.HasGround = false;
				continue;
			}
			if ( update )
			{
				var hit = world.ClosestPoint( point.Position, QueryRadius( point ), minK );
				var from = point.Position;
				for ( var j = i + slots; slots > 0 && j < FrictionPoints.Length; j += slots )
				{
					var other = FrictionPoints[j];
					if ( other.Destroyed ) continue;
					var alternative = world.ClosestPoint( other.Position, QueryRadius( other ), minK );
					if ( alternative.Hit && alternative.Normal.Z > minK && (!hit.Hit || hit.Normal.Z <= minK || alternative.Distance < hit.Distance) )
					{
						hit = alternative;
						from = other.Position;
					}
				}
				point.HasGround = hit.Hit && hit.Normal.Z > minK;
				point.QueryDistance = hit.Distance;
				if ( point.HasGround )
				{
					point.PlaneNormal = Vector3.Normalize( hit.Normal );
					point.PlanePoint = from - point.PlaneNormal * hit.Distance;
					point.PlaneVelocity = hit.ContactVelocity;
					point.PlaneMoving = hit.Moving;
					point.PlaneBody = hit.Body;
					point.GroundMaterial = hit.Material;
				}
			}
			if ( !point.HasGround ) continue;

			var normal = point.PlaneNormal;
			var distance = update && slots > 0 ? point.QueryDistance : Vector3.Dot( point.Position - point.PlanePoint, normal );
			if ( distance > QueryRadius( point ) && !(rules.GroundPhantom && !update) ) continue;
			var compression = Math.Clamp( point.CurrentRadius - distance, 0.001f, MathF.Max( point.CurrentRadius, 0.001f ) );
			if ( compression <= 0.0001f || point.CurrentRadius <= 0.0001f ) continue;
			if ( point.PlaneMoving )
			{
				velocity -= point.PlaneVelocity;
				onMoving = true;
			}

			var depth = rules.IsHalo3 && d.Radius > 0.0001f ? definition.GroundDepth * point.CurrentRadius / d.Radius : definition.GroundDepth;
			var normalForce = MathF.Abs( depth ) >= 0.0001f ? mass * (Gravity * compression / depth - definition.GroundDampFactor * Vector3.Dot( velocity, normal )) : 0f;
			var pointForce = normal * normalForce;
			point.Normal = normal;
			point.Compression = compression;
			point.NormalForce = normalForce;
			point.ContactPosition = point.Position - normal * distance;
			point.Grounded = true;
			grounded++;

			var frameForward = Vector3.Transform( Vector3.UnitX, point.Frame );
			var heading = frameForward - normal * Vector3.Dot( frameForward, normal );
			var friction = Vector3.Zero;
			if ( heading.LengthSquared() > 1e-12f )
			{
				heading = Vector3.Normalize( heading );
				var tangent = velocity - normal * Vector3.Dot( velocity, normal );
				var powered = (d.Flags & HavokFrictionPointFlags.Powered) != 0;
				var rolling = Vector3.Dot( tangent, heading );
				point.RollingSpeed = powered ? point.WheelSpeed : rolling;
				var side = powered ? tangent - heading * point.WheelSpeed : tangent - heading * rolling;
				point.LateralSpeed = side.Length();

				var allAxes = point.EBraked || point.Braking;
				var dynamic = point.EBraked ? d.EBrakeMovingFriction : definition.GroundMovingFriction;
				var threshold = point.EBraked ? d.EBrakeMovingFrictionVelocityDiff : d.MovingFrictionVelocityDiff;
				var stat = point.EBraked ? d.EBrakeFriction : definition.GroundFriction;
				var slip = allAxes ? tangent : side;
				var speed = slip.Length();
				var slope = maxK - minK != 0f ? 1f - Math.Clamp( (maxK - normal.Z) / (maxK - minK), 0f, 1f ) : (normal.Z >= maxK ? 1f : 0f);
				var fraction = d.FractionOfTotalMass;
				if ( speed > threshold )
				{
					friction = -rules.SlidingFrictionGain * MathF.Sqrt( 0.9f * MathF.Max( dynamic, 0f ) ) * fraction * normalForce * slope * (slip / speed);
					point.Sliding = true;
				}
				else
				{
					var clamped = normalForce;
					if ( rules.ClampGripNormalForce && definition.MaximumFrictionAcceleration > 0f )
					{
						var cap = definition.MaximumFrictionAcceleration * mass;
						clamped = Math.Clamp( normalForce, -cap, cap );
					}
					friction = -rules.GripGain * MathF.Sqrt( 0.9f * MathF.Max( stat, 0f ) ) * fraction * clamped * slope * slip;
					grip++;
				}
				if ( powered ) load -= Vector3.Dot( friction, frameForward );
			}

			pointForce += friction;
			point.Force = pointForce;
			if ( point.PlaneBody is not null ) reactions.Add( new VehicleReaction( point.PlaneBody, point.ContactPosition, -pointForce * Dt ) );
			force += pointForce;
			torque += Vector3.Cross( offset, pointForce );
			if ( point.Grounded && !point.Sliding && i < 32 ) mask &= ~(1 << i);
		}

		Force = force;
		Torque = torque;
		LoadTorque = load;
		GroundedCount = grounded;
		GripCount = grip;
		NotFirmlyGroundedMask = mask;
		GroundedForDamping = !onMoving && FrictionPoints.Length > 0 && grip > active / 2 && up.Z > minK;
		return GroundedForDamping;
	}

	void AntiGravity( in HavokVehicleBodyState body, IVehiclePhysicsWorld world, Vector3 com, Vector3 up, int gameTick, ref Vector3 force, ref Vector3 torque )
	{
		var count = AntiGravityPoints.Length;
		ActiveAntiGravityCount = 0;
		MeanAntiGravityCompression = 0f;
		if ( count == 0 ) return;

		var steer = Math.Clamp( definition.SteeringBankReactionScale * Steering / MathF.PI, -1f, 1f );
		steer *= Throttle.X >= 0f ? -1f : 1f;
		var compressionSum = 0f;
		for ( var i = 0; i < count; i++ )
		{
			var point = AntiGravityPoints[i];
			var d = point.Definition;
			point.Active = false;
			point.Compression = 0f;
			point.Force = 0f;

			var lateral = d.LocalPosition.Y;
			var byThrottle = -Throttle.Y * lateral;
			var bySteering = MathF.Sign( steer ) * steer * steer * lateral;
			var m = MathF.Abs( byThrottle ) > MathF.Abs( bySteering ) ? byThrottle : bySteering;
			m = m > 0f ? Math.Clamp( m - 0.1f, 0f, 1f ) : Math.Clamp( m + 0.1f, -1f, 0f );
			var scale = 1f + m * definition.AntiGravityBankLift;
			var radius = d.Radius * scale;
			var height = d.Height * scale;
			// Reach's water-only points query water alone, which a sandbox level doesn't have.
			if ( d.NodeIndex != 0 || height <= 0f || d.OnlyActiveOnWater ) continue;

			var length = radius + height;
			var hit = world.Raycast( point.Position, point.Position - Vector3.UnitZ * length );
			if ( !hit.Hit ) continue;

			var distance = length * hit.Fraction - radius;
			var c = distance > 0f ? 1f - distance / height : 1f;
			var slope = Pin( up.Z, d.NormalK0, d.NormalK1 );
			var offset = point.Position - com;
			var velocity = body.LinearVelocity + Vector3.Cross( body.AngularVelocity, offset ) - hit.ContactVelocity;
			var normal = Vector3.Normalize( hit.Normal );
			var closing = Vector3.Dot( velocity, normal );
			var damp = d.ExtensionDampFactor is { } extension && closing >= 0f ? extension : d.DampFactor;
			var magnitude = point.Strength * d.Strength * slope * definition.Mass * (Gravity * c * c - damp * closing);
			if ( point.Oscillation > 0f )
			{
				var frequency = 0.1f * ((i + 1) / count) + 0.9f;
				var phase = frequency * 0.3f * gameTick * Dt + 42f * i;
				var wave = rules.NoiseOscillation ? Noise( phase ) : MathF.Sin( MathF.Tau * phase );
				magnitude *= 1f - point.Oscillation * (0.45f + 0.55f * wave);
			}

			point.Active = true;
			point.Compression = c;
			point.Force = magnitude;
			point.GroundMaterial = hit.Material;
			if ( hit.Body is not null ) reactions.Add( new VehicleReaction( hit.Body, hit.Position, -normal * magnitude * Dt ) );
			ActiveAntiGravityCount++;
			compressionSum += c;
			force += normal * magnitude;
			torque += Vector3.Cross( offset, normal * magnitude );
		}
		MeanAntiGravityCompression = compressionSum / count;
	}

	// Halo 2's periodic "noise" function: 1024 bytes per 28 units of t, read with linear interpolation.
	static float Noise( float t )
	{
		var x = (t * 36.57143f) % 1024f;
		var fraction = x % 1f;
		var index = (int)(x - fraction) & 1023;
		return (1f - fraction) * (NoiseTable[index] * (1f / 255f)) + fraction * (NoiseTable[(index + 1) & 1023] * (1f / 255f));
	}

	static readonly byte[] NoiseTable = Convert.FromBase64String( "3BQG+ku5NERbqUHagMX1XjGYvE2oEsQxNer6iSE5RTcwHdpQN4Cql1pJIgzmos433gufSKdm0w91RM9uVQVc1w2pIN0YX0oEgiG4R2oDGgxp8NdoKATAB+O8wQaspCaWjVU4QwbFJSBwWYxDNzIiVxCeORqDtTAagXQMENH9wZmSseg3Hlfx1gWQD0j5Mlho1GH62hh1aJyPBtHg9aht2sBBWoGB6gpnZ9aPNeK1TGV9dbg8SXZXOJZ6FF7J9ZApf34b/VKKamX9sUZ7qSO3RZQOcOd9HIrpYFK9BYfksSX61Bydu3W1t3YbTR+FmHLTaFGGlR4BNwP8gZnl6Sx+RyKjsWXoHjKYwoCiuzXlfbIKWsIVm/A0Kb5tWKEwNsfXq0GWbQksx5kYwyh++oz6VE82T0lm7P5UPPOOch4hgvQN9ebjVHsGm+04pCiaxzAC0+m7KPYptdNSYrMj+r7HkoP8JAcAGB7WAqnBEF+Aitf0aPu9xRAcRh59JBSSlNJ0DoYzLUpI5dVWVA4eFlmXxdOeZSdSPZqhA3whODTbBTZyt1+/c4DWeC/p/NEPowqPVmm1mCCDPS+pCs4Ws4PkRjepUzm/bA7xFY/jOiJpuM0onAtXtOSzjfpGNMtnLRnlqGciK3bqT8fV3vsAp2Wd7LX96L2anFCrJ8M/By0vbyvX8UA65g//14LlZFp8B9grMkc1PGAXDc+gi74MYpPYAZc+hyBfHydObiQgGANzrJ+TJz5UmfSEkh8XaLLrFmgmgDM1pzWXdrA1kBWaIYKAMZNBsJzaCvbhnFfSZzArWSvtr+mzwSU81bKUDdc/v92bryugv8BhR/5ZrnsoHPcHdgGBqjZfrHHnBw22WUxqc24qboV85zb9fdf0wokeVvJDnG7hOnBDrWWZTKQ8uHYWEAmLOqXz+kdI3nXssinTwJ5qLlzaWTYuJBAWTDN5jbq2F/L9IopS8Zt57yFgtrE6a9RuS0mBAtdIWqUIgwkJe27hC3XsVxdxCfeWbODB50xfDM5DylZaLU+ophcGZfuZGbsvpRMJVt516xK/GMcfBgUF4j+2SCdZCG88mikQJ3Zpua37uFFP9Rorfu1/zrSeuXY0m3vMgiqUaPma7Q0EmOe2yUYT5ngVg9RpsCBdu22w3T8Zl1q7EWyQ6v7q572q8FC3uG6DeUGUQ9aim3747+96c92hblQkWiiLl0msNXy06KLpKeYwIoAdPkYkwufFUVA1ckGJBB5+tM0Wxuz9ADamqtS106wD0UeM/YM9tLSCKN7EMzG3WkwAFhG1vl9MT3Lf2pkPNdRk7R4TEoVBpQaNuiVI7IrciRU/A/m7Vpyr+0q8cGVBKWt/ybDCtiWjMg==" );

	// Linear 0..1 between k0 and k1; a degenerate band is a step at k0.
	static float Pin( float value, float k0, float k1 )
	{
		if ( MathF.Abs( k1 - k0 ) < 0.001f ) return value > k0 ? 1f : 0f;
		return Math.Clamp( (value - k0) / (k1 - k0), 0f, 1f );
	}

	// havok_vehicle_physics_update after compute: integrate the forces into the body's velocities, then any parked damping.
	public void Apply( ref HavokVehicleBodyState body, float damping, Vector3 extraForce, Vector3 extraTorque )
	{
		if ( !GroundedForDamping ) damping = 0f;
		var force = Force + extraForce;
		var torque = Torque + extraTorque;
		if ( definition.Mass > 0f ) body.LinearVelocity += force / definition.Mass * Dt;
		body.AngularVelocity += inertia.InverseTimes( body.Rotation, torque ) * Dt;

		if ( damping > 0f )
		{
			var linear = -body.LinearVelocity * (damping / Dt);
			linear.Z = 0f;
			linear = Limit( linear, 270f );
			body.LinearVelocity += linear * Dt;
			var angular = Limit( -body.AngularVelocity * (damping / Dt), 18f );
			if ( rules.ParkedDampingYawOnly ) body.AngularVelocity.Z += angular.Z * Dt;
			else body.AngularVelocity += angular * Dt;
		}
	}

	static Vector3 Limit( Vector3 value, float length )
	{
		var size = value.Length();
		return size > length ? value * (length / size) : value;
	}
}
