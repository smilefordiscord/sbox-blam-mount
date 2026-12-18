using System;
using System.Runtime.CompilerServices;
using Halo;
using Halo.Data;
using Halo.Vehicles;

namespace HaloWeapons;

// The level for Halo's vehicle physics in any Sandbox map, from traces: everything static or keyframed (the map, frozen props),
// never the vehicle itself, players, ragdolls, debris or loose props, which the hull shoves instead. Other Halo vehicles aren't level either: as in Halo their mass points push ours (HaloVehicle.Collide).
// From halo1sbox's SceneVehicleWorld. Halo world units at the interface, inches inside.
public sealed class SandboxVehicleWorld : IMassPointWorld {
	readonly Scene _scene;
	readonly GameObject _self;
	readonly List<PhysicsBody> _bodies = new();
	MassPointBody _body;
	bool _gathered;

	public SandboxVehicleWorld( Scene scene, GameObject self ) {
		_scene = scene;
		_self = self;
	}

	// Halo 3's walk-through collision isn't level either (WalkThroughCollision): the tag list is full, so its hits are dropped after the trace.
	SceneTrace Level( SceneTrace trace ) => trace.IgnoreGameObjectHierarchy( _self )
		.WithoutTags( "player", "playercontroller", "trigger", "projectile", "debris", "ragdoll", "viewmodel", HaloVehicle.Tag );

	static float Scale => HaloUnits.WorldScale;

	// A body that doesn't move on its own: the map, frozen props, keyframed hulls.
	static bool IsLevel( PhysicsBody body ) => body.IsValid() && body.BodyType != PhysicsBodyType.Dynamic;

	public void Begin( MassPointBody body ) {
		_body = body;
		_gathered = false;
	}

	void Gather() {
		_gathered = true;
		_bodies.Clear();
		var body = _body;
		if ( body is null ) return;

		var model = body.Model;
		var reach = 0f;
		foreach ( var point in model.Points )
			reach = MathF.Max( reach, (point.Position - model.CenterOfMass).Length + point.Radius );
		reach += body.Velocity.Length + body.AngularVelocity.Length * reach + 0.1f;

		var center = body.Position * Scale;
		foreach ( var hit in Level( _scene.Trace.Sphere( reach * Scale, center, center ) ).RunAll() ) {
			if ( hit.Body is { } found && IsLevel( found ) && !Sandbox.Mounting.Blam.WalkThroughCollision.IsWalkThrough( hit ) && !_bodies.Contains( found ) )
				_bodies.Add( found );
		}
	}

	public bool GroundPlane( Vector3 center, float radius, out GroundContact contact ) {
		contact = default;
		if ( !_gathered ) Gather();
		var found = false;
		var c = center * Scale;
		var r = radius * Scale;

		foreach ( var body in _bodies ) {
			if ( !body.IsValid() ) continue;

			var p = body.FindClosestPoint( c );
			var offset = c - p;
			var distance = offset.Length;
			if ( distance >= r ) continue;

			var depth = (r - distance) / Scale;
			if ( found && depth <= contact.Depth ) continue;

			// A short ray at the closest point gives the face's side and material.
			var direction = distance > 0.01f ? -offset / distance : Vector3.Down;
			var tr = Sandbox.Mounting.Blam.WalkThroughCollision.Run( Level( _scene.Trace.Ray( c, p + direction * 2 ) ) );
			if ( tr.Hit && !tr.StartedSolid && distance > 0.01f && Vector3.Dot( tr.Normal, offset ) < 0 )
				continue;

			var normal = distance > 0.01f ? offset / distance : (tr.Hit ? tr.Normal : Vector3.Up);
			contact = new GroundContact {
				Normal = normal,
				Depth = depth,
				Material = tr.Hit ? HaloSurfaces.MaterialOf( tr.Surface ) : -1,
			};
			found = true;
		}

		return found;
	}

	public bool TestVector( Vector3 start, Vector3 delta, out float t, out Vector3 normal ) {
		t = 1;
		normal = Vector3.Up;
		var s = start * Scale;
		var tr = Sandbox.Mounting.Blam.WalkThroughCollision.Run( Level( _scene.Trace.Ray( s, s + delta * Scale ) ) );
		if ( !tr.Hit || tr.StartedSolid || !IsLevel( tr.Body ) || Vector3.Dot( tr.Normal, delta ) >= 0 ) return false;

		t = tr.Fraction;
		normal = tr.Normal;
		return true;
	}

	// The Halo mount's water volumes (a trigger box per water fog plane, its top at the surface) on Halo maps; none elsewhere.
	public const string WaterTag = "halo_water";

	readonly record struct WaterBox( Transform WorldTransform, Vector3 Center, Vector3 Half, BBox WorldBounds );

	sealed class WaterCache {
		public readonly List<WaterBox> Boxes = new();
		public bool Initialized;
		public RealTimeUntil NextRefresh;
	}

	static readonly ConditionalWeakTable<Scene, WaterCache> WaterCaches = new();
	const float WaterRefreshSeconds = 1f;

	List<WaterBox> GetWaterBoxes() {
		var cache = WaterCaches.GetOrCreateValue( _scene );
		if ( cache.Initialized && cache.NextRefresh > 0 ) return cache.Boxes;
		cache.Initialized = true;
		cache.NextRefresh = WaterRefreshSeconds;
		cache.Boxes.Clear();

		HashSet<BoxCollider> seen = null;
		foreach ( var go in _scene.FindAllWithTag( WaterTag ) ) {
			if ( !go.IsValid() || !go.Active ) continue;
			foreach ( var box in go.Components.GetAll<BoxCollider>( FindMode.EnabledInSelfAndDescendants ) ) {
				if ( !box.IsValid() || !box.Active ) continue;
				if ( !(seen ??= new()).Add( box ) ) continue;
				var transform = box.WorldTransform;
				var half = box.Scale * 0.5f;
				var localBounds = new BBox( box.Center - half, box.Center + half );
				var worldBounds = localBounds.Transform( transform ).Grow( 0.5f );
				cache.Boxes.Add( new WaterBox( transform, box.Center, half, worldBounds ) );
			}
		}
		return cache.Boxes;
	}

	public float WaterDepth( Vector3 point ) {
		var boxes = GetWaterBoxes();
		if ( boxes.Count == 0 ) return 0f;

		var p = point * Scale;
		var deepest = 0f;
		for ( var i = 0; i < boxes.Count; i++ ) {
			var box = boxes[i];
			if ( !box.WorldBounds.Contains( p ) ) continue;
			var local = box.WorldTransform.PointToLocal( p ) - box.Center;
			var half = box.Half;
			if ( MathF.Abs( local.x ) > half.x || MathF.Abs( local.y ) > half.y || local.z > half.z || local.z < -half.z ) continue;

			var top = box.WorldTransform.PointToWorld( box.Center + new Vector3( local.x, local.y, half.z ) );
			deepest = MathF.Max( deepest, (top.z - p.z) / Scale );
		}
		return deepest;
	}

	public float VehicleFloor => 0;
	public float VehicleCeiling => 0;

	public MaterialPhysics Material( int material ) {
		var m = HaloDataStore.Game?.Globals?.Material( material );
		if ( m is null ) return default;
		return new MaterialPhysics {
			GroundFrictionScale = m.GroundFrictionScale,
			GroundFrictionNormalK1Scale = m.GroundFrictionNormalK1Scale,
			GroundFrictionNormalK0Scale = m.GroundFrictionNormalK0Scale,
			GroundDepthScale = m.GroundDepthScale,
			GroundDampFractionScale = m.GroundDampFractionScale,
		};
	}
}
