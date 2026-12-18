using Sandbox.Internal;

namespace Sandbox.Mounting.Blam;

// Drives animated solid Halo geometry (Zanzibar's wheels and blades, Terminal's train, Ivory Tower's elevator, Waterworks' crusher, campaign doors and platforms) in exact lockstep with physics steps instead of render-rate ModelPhysics updates, and resolves player carrying, anti-tunneling sweeps and penetration against moving bodies.
// ModelPhysics (MotionEnabled = false) updates bone transforms in OnUpdate (render rate) while PhysicsBody.Move runs in PrePhysicsStep (fixed rate): whenever render FPS differs from physics Hz or multiple fixed steps run in one frame, keyframed velocity jitters, spikes 2x+, or drops to 0, letting fast-moving or thin blades tunnel straight through a PlayerController (which has EnhancedCcd = false).
// MovingGeometry takes over tagged objects in play mode: it creates one direct keyframed PhysicsBody per physics bone (without a Rigidbody component, so Sandbox's Physgun cannot grab or unfreeze map machinery), advances self-playing animations from the synchronized Time.NowDouble clock in OnFixedUpdate (and smoothly interpolates visuals in OnUpdate), injects exact rigid surface velocity for grounded players, and runs a relative-frame sweep + penetration recovery in PostPhysicsStep so players cannot phase through moving geometry.
sealed class MovingGeometry : Component, IFixedUpdateSubscriber, IUpdateSubscriber, IScenePhysicsEvents
{
	public const string Tag = "halo_moving_geometry";

	[ConVar( "halo_moving_debug", Help = "Draws Halo moving geometry bounds, velocities and player push-out corrections in play." )]
	public static bool DebugDraw { get; set; }

	const float ScanInterval = 1.0f;
	const float PendingScanInterval = 0.25f;
	const float SeparationSkin = 0.25f;
	const float MaxStandableAngle = 46.0f;

	sealed class BoneBody
	{
		public MovingObject Owner;
		public int BoneIndex;
		public PhysicsBody PhysicsBody;
		public BBox LocalBounds;
		public Transform PrevTransform;
		public Transform TargetTransform;
		public Vector3 LinearVelocity;
		public Vector3 AngularVelocity;
		public BBox SweptBounds;
		public bool Moved;

		// Exact rigid-body velocity of a world point moving with this bone from PrevTransform to TargetTransform over dt.
		public Vector3 VelocityAt( Vector3 worldPoint, float dt )
		{
			if ( !Moved || dt <= 0 )
				return Vector3.Zero;

			var moved = TargetTransform.PointToWorld( PrevTransform.PointToLocal( worldPoint ) );
			return (moved - worldPoint) / dt;
		}
	}

	sealed class MovingObject
	{
		public GameObject GameObject;
		public SkinnedModelRenderer Renderer;
		public ModelCollider DisabledModelCollider;
		public bool OwnedPlayback;
		public float OwnedRate;
		public bool OwnedLooping;
		public double StartTime;
		public bool ActiveBodies = true;
		public List<BoneBody> Bodies = [];
		public bool HasCachedState;
		public SceneModel LastSceneModel;
		public string LastSequenceName;
		public float LastSequenceTime;
		public Transform LastWorldTransform;
		public bool AnyBodyMoved;

		public float AnimTimeAt( double time, float duration )
		{
			if ( duration <= 0 )
				return 0;

			var elapsed = (time - StartTime) * OwnedRate;
			if ( OwnedLooping )
			{
				var wrapped = elapsed % duration;
				if ( wrapped < 0 ) wrapped += duration;
				return (float)wrapped;
			}

			return (float)Math.Clamp( elapsed, 0, duration );
		}
	}

	readonly record struct PlayerSnapshot( PlayerController Player, Vector3 StartPosition, Vector3 StartVelocity, bool WasGrounded, BoneBody GroundBody );

	readonly List<MovingObject> _objects = [];
	readonly HashSet<GameObject> _tracked = [];
	readonly Dictionary<GameObject, MovingObject> _byOwnerObject = [];
	readonly Dictionary<PhysicsBody, BoneBody> _byPhysicsBody = [];
	readonly List<PlayerSnapshot> _players = [];
	readonly List<GameObject> _candidates = [];
	RealTimeSince _sinceScan = ScanInterval;
	bool _hasPending;

	protected override void OnStart()
	{
		Scan();
	}

	protected override void OnDestroy()
	{
		foreach ( var obj in _objects )
			Release( obj, restore: true );
		_objects.Clear();
		_tracked.Clear();
		_byOwnerObject.Clear();
		_byPhysicsBody.Clear();
	}

	// Immediately binds a newly tagged moving object (and creates the hidden controller in play mode if SceneWatcher has not ticked yet).
	public static void EnsureBound( GameObject go )
	{
		if ( !go.IsValid() || go.Scene is not { IsValid: true, IsEditor: false } scene )
			return;

		var controller = scene.GetAllComponents<MovingGeometry>().FirstOrDefault();
		if ( !controller.IsValid() )
		{
			using ( scene.Push() )
			{
				var holder = scene.Children.FirstOrDefault( g => g.Name == Feature.ObjectName );
				if ( !holder.IsValid() )
				{
					holder = new GameObject( true, Feature.ObjectName );
					holder.Flags |= GameObjectFlags.Hidden | GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				}
				controller = holder.Components.Get<MovingGeometry>() ?? SceneWatcher.AddHidden<MovingGeometry>( holder );
			}
		}

		if ( controller.IsValid() && !controller.TryBind( go ) )
			controller._hasPending = true;
	}

	// Finds newly placed or enabled halo_moving_geometry objects and binds keyframed bone bodies to them.
	void Scan()
	{
		if ( Scene.IsEditor )
			return;

		_sinceScan = 0;
		_hasPending = false;
		_candidates.Clear();
		_candidates.AddRange( Scene.FindAllWithTag( Tag ) );
		for ( var i = 0; i < _candidates.Count; i++ )
		{
			if ( !TryBind( _candidates[i] ) )
				_hasPending = true;
		}
		_candidates.Clear();
	}

	// Returns true if go is bound, permanently ineligible, inactive, or invalid; false only when an active object's SceneModel is not ready yet so Scan retries.
	bool TryBind( GameObject go )
	{
		if ( !go.IsValid() || _tracked.Contains( go ) )
			return true;

		if ( go.GetComponent<SkinnedModelRenderer>() is not { } renderer || !renderer.IsValid() )
			return true;

		var modelPhysics = go.GetComponent<ModelPhysics>();
		var modelCollider = go.GetComponent<ModelCollider>();
		var physicsModel = modelCollider?.Model ?? modelPhysics?.Model ?? renderer.Model;
		if ( physicsModel is not { Physics.Parts.Count: > 0 } )
			return true;

		if ( !Application.IsHeadless && !renderer.SceneModel.IsValid() )
			return !(go.Active && renderer.Active);

		Bind( go, renderer, physicsModel, modelPhysics, modelCollider );
		return true;
	}

	// Disables any legacy ModelPhysics and any PhysicsBone child Rigidbodies/Colliders so Physgun can never select map machinery.
	public static void StripLegacyModelPhysics( GameObject go )
	{
		if ( !go.IsValid() )
			return;

		if ( go.GetComponent<ModelPhysics>() is { IsValid: true } mp )
			mp.Enabled = false;

		foreach ( var collider in go.GetComponentsInChildren<Collider>( true ) )
		{
			if ( collider.IsValid() && collider.GameObject != go && collider.GameObject.Flags.Contains( GameObjectFlags.PhysicsBone ) )
				collider.Enabled = false;
		}

		foreach ( var body in go.GetComponentsInChildren<Rigidbody>( true ) )
		{
			if ( body.IsValid() && body.GameObject != go && body.GameObject.Flags.Contains( GameObjectFlags.PhysicsBone ) )
				body.Enabled = false;
		}
	}

	void Bind( GameObject go, SkinnedModelRenderer renderer, Model physicsModel, ModelPhysics modelPhysics, ModelCollider modelCollider )
	{
		var physics = physicsModel.Physics;
		var bones = renderer.Model?.Bones ?? physicsModel.Bones;
		if ( bones is null )
			return;

		// Disable static ModelCollider and any legacy ModelPhysics/PhysicsBone rigidbodies so they never fight our keyframed bodies or expose a Rigidbody to Sandbox's Physgun.
		if ( modelCollider.IsValid() && modelCollider.Enabled )
			modelCollider.Enabled = false;
		else
			modelCollider = null;

		if ( modelPhysics.IsValid() )
			StripLegacyModelPhysics( go );

		var moving = new MovingObject
		{
			GameObject = go,
			Renderer = renderer,
			DisabledModelCollider = modelCollider,
		};

		if ( !string.IsNullOrEmpty( renderer.Sequence.Name ) && renderer.PlaybackRate != 0 )
		{
			moving.OwnedPlayback = true;
			moving.OwnedRate = renderer.PlaybackRate;
			moving.OwnedLooping = renderer.Sequence.Looping;
			// Looping gears (Zanzibar's big_wheel and blades, flywheels, trains) lock to Time.NowDouble = 0 so paired machines stay perfectly in phase.
			moving.StartTime = moving.OwnedLooping ? 0 : Time.NowDouble - renderer.Sequence.Time / MathF.Max( MathF.Abs( moving.OwnedRate ), 1e-6f );
			renderer.PlaybackRate = 0;
		}

		var so = renderer.SceneModel;
		if ( so.IsValid() )
		{
			if ( moving.OwnedPlayback )
			{
				var duration = so.CurrentSequence.Duration;
				if ( duration > 0 )
					so.CurrentSequence.Time = moving.AnimTimeAt( Time.NowDouble, duration );
			}
			so.Update( 0 );
		}

		var world = go.WorldTransform;
		var scale = world.Scale;
		var uniformScale = MathF.Abs( world.UniformScale );
		var shapeTransform = new Transform( Vector3.Zero, Rotation.Identity, scale );
		var active = go.Active && renderer.Active;

		for ( var i = 0; i < physics.Parts.Count; i++ )
		{
			var part = physics.Parts[i];
			var bone = string.IsNullOrEmpty( part.BoneName ) ? (bones.AllBones.Count > 0 ? bones.AllBones[0] : null) : bones.GetBone( part.BoneName );
			if ( bone is null )
				continue;

			if ( part.Spheres.Count == 0 && part.Capsules.Count == 0 && part.Hulls.Count == 0 && part.Meshes.Count == 0 )
				continue;

			var boneTransform = SampleBoneTransform( moving, bone.Index, part.Transform ).WithScale( 1 );
			var phys = new PhysicsBody( Scene.PhysicsWorld )
			{
				BodyType = PhysicsBodyType.Keyframed,
				UseController = true,
				Transform = boneTransform,
				GameObject = go,
				Component = renderer,
				Enabled = active,
			};

			var localBounds = default( BBox? );
			void Include( BBox box ) => localBounds = localBounds is { } b ? b.AddBBox( box ) : box;
			void FinishShape( PhysicsShape shape, Surface surface )
			{
				if ( !shape.IsValid() )
					return;
				if ( surface is not null )
					shape.Surface = surface;
				shape.Tags.SetFrom( go.Tags );
			}

			var shapeCount = 0;
			foreach ( var sphere in part.Spheres )
			{
				var radius = sphere.Sphere.Radius * uniformScale;
				if ( radius <= 1e-4f )
					continue;
				var center = sphere.Sphere.Center * scale;
				var shape = phys.AddSphereShape( center, radius, rebuildMass: false );
				if ( !shape.IsValid() )
					continue;
				FinishShape( shape, sphere.Surface );
				Include( BBox.FromPositionAndSize( center, radius * 2f ) );
				shapeCount++;
			}

			foreach ( var capsule in part.Capsules )
			{
				var radius = capsule.Capsule.Radius * uniformScale;
				if ( radius <= 1e-4f )
					continue;
				var a = capsule.Capsule.CenterA * scale;
				var b = capsule.Capsule.CenterB * scale;
				var shape = a.DistanceSquared( b ) <= 1e-6f
					? phys.AddSphereShape( a, radius, rebuildMass: false )
					: phys.AddCapsuleShape( a, b, radius, rebuildMass: false );
				if ( !shape.IsValid() )
					continue;
				FinishShape( shape, capsule.Surface );
				Include( BBox.FromPoints( [a, b] ).Grow( radius ) );
				shapeCount++;
			}

			foreach ( var hull in part.Hulls )
			{
				var points = hull.GetPoints().ToArray();
				if ( points.Length < 4 )
					continue;
				var shape = phys.AddShape( hull, shapeTransform, rebuildMass: false );
				if ( !shape.IsValid() )
					continue;
				FinishShape( shape, hull.Surface );
				Include( BBox.FromPoints( points.Select( p => p * scale ) ) );
				shapeCount++;
			}

			foreach ( var mesh in part.Meshes )
			{
				var shape = phys.AddShape( mesh, shapeTransform, convertToHull: false, rebuildMass: false );
				if ( !shape.IsValid() )
					continue;
				FinishShape( shape, mesh.Surface );
				var bounds = mesh.Bounds;
				Include( new BBox( bounds.Mins * scale, bounds.Maxs * scale ) );
				shapeCount++;
			}

			if ( shapeCount == 0 )
			{
				phys.Remove();
				continue;
			}

			var body = new BoneBody
			{
				Owner = moving,
				BoneIndex = bone.Index,
				PhysicsBody = phys,
				LocalBounds = localBounds ?? new BBox( Vector3.Zero, Vector3.Zero ),
				PrevTransform = boneTransform,
				TargetTransform = boneTransform,
				SweptBounds = (localBounds ?? new BBox( Vector3.Zero, Vector3.Zero )).Transform( boneTransform ),
			};
			moving.Bodies.Add( body );
			_byPhysicsBody[phys] = body;
		}

		if ( moving.Bodies.Count == 0 )
		{
			Release( moving, restore: true );
			return;
		}

		moving.ActiveBodies = active;
		_tracked.Add( go );
		_byOwnerObject[go] = moving;
		_objects.Add( moving );
	}

	void Release( MovingObject obj, bool restore )
	{
		if ( obj.GameObject is not null )
			_byOwnerObject.Remove( obj.GameObject );

		foreach ( var body in obj.Bodies )
		{
			if ( body.PhysicsBody is not null )
			{
				_byPhysicsBody.Remove( body.PhysicsBody );
				if ( body.PhysicsBody.IsValid() )
					body.PhysicsBody.Remove();
			}
		}
		obj.Bodies.Clear();

		if ( restore )
		{
			if ( obj.OwnedPlayback && obj.Renderer.IsValid() )
				obj.Renderer.PlaybackRate = obj.OwnedRate;
			if ( obj.DisabledModelCollider.IsValid() )
				obj.DisabledModelCollider.Enabled = true;
		}
	}

	static Transform SampleBoneTransform( MovingObject obj, int boneIndex, Transform fallbackLocal )
	{
		var world = obj.GameObject.WorldTransform;
		var so = obj.Renderer.SceneModel;
		if ( so.IsValid() )
		{
			var local = so.Transform.ToLocal( so.GetBoneWorldTransform( boneIndex ) );
			return world.ToWorld( local );
		}

		return world.ToWorld( fallbackLocal );
	}

	BoneBody FindGroundBody( PlayerController player, MovingObject owner )
	{
		if ( owner.Bodies.Count == 1 )
			return owner.Bodies[0];

		var up = player.WorldRotation.Up;
		var scale = MathF.Abs( player.WorldTransform.UniformScale );
		var rawBox = player.BodyBox();
		var box = new BBox( rawBox.Mins * scale, rawBox.Maxs * scale );
		var pos = player.Body.PhysicsBody.Position;
		foreach ( var hit in Scene.Trace.Box( box, pos + up * (2f * scale), pos - up * (6f * scale) )
			.IgnoreGameObjectHierarchy( player.GameObject )
			.WithCollisionRules( player.Tags )
			.RunAll() )
		{
			if ( hit.Body is not null && _byPhysicsBody.TryGetValue( hit.Body, out var body ) && body.Owner == owner )
				return body;
		}

		return owner.Bodies[0];
	}

	// Advances moving geometry by exact physics dt before PrePhysicsStep/world.Step so Box3D sweeps every keyframed body smoothly with exact linear & angular velocity.
	protected override void OnFixedUpdate()
	{
		if ( Scene.IsEditor )
			return;

		if ( (_hasPending && _sinceScan >= PendingScanInterval) || _sinceScan >= ScanInterval )
			Scan();

		var dt = Time.Delta;
		if ( dt <= 0 || _objects.Count == 0 )
			return;

		// Snapshot every active local player before the physics step.
		_players.Clear();
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			if ( !IsSolidLocalPlayer( player ) )
				continue;

			var groundBody = player.GroundObject is { } g && _byOwnerObject.TryGetValue( g, out var owner ) ? FindGroundBody( player, owner ) : null;
			_players.Add( new PlayerSnapshot( player, player.Body.PhysicsBody.Position, player.Body.Velocity, player.IsOnGround, groundBody ) );
		}

		// Step every tracked moving object to the current fixed-step clock (Time.NowDouble).
		for ( var i = _objects.Count - 1; i >= 0; i-- )
		{
			var obj = _objects[i];
			if ( !obj.GameObject.IsValid() || !obj.Renderer.IsValid() )
			{
				_tracked.Remove( obj.GameObject );
				Release( obj, restore: false );
				_objects.RemoveAt( i );
				continue;
			}

			var active = obj.GameObject.Active && obj.Renderer.Active;
			if ( active != obj.ActiveBodies )
			{
				obj.ActiveBodies = active;
				obj.HasCachedState = false;
				foreach ( var body in obj.Bodies )
				{
					if ( body.PhysicsBody.IsValid() )
						body.PhysicsBody.Enabled = active;
				}
			}

			if ( !active )
				continue;

			var so = obj.Renderer.SceneModel;
			if ( !obj.OwnedPlayback && !string.IsNullOrEmpty( obj.Renderer.Sequence.Name ) && obj.Renderer.PlaybackRate != 0 )
			{
				obj.OwnedPlayback = true;
				obj.OwnedRate = obj.Renderer.PlaybackRate;
				obj.OwnedLooping = obj.Renderer.Sequence.Looping;
				obj.StartTime = obj.OwnedLooping ? 0 : Time.NowDouble - obj.Renderer.Sequence.Time / MathF.Max( MathF.Abs( obj.OwnedRate ), 1e-6f );
				obj.Renderer.PlaybackRate = 0;
			}

			var world = obj.GameObject.WorldTransform;
			if ( obj.OwnedPlayback && so.IsValid() )
			{
				var duration = so.CurrentSequence.Duration;
				if ( duration > 0 )
				{
					so.CurrentSequence.Time = obj.AnimTimeAt( Time.NowDouble, duration );
					so.Update( 0 );
				}
			}
			else if ( !obj.OwnedPlayback )
			{
				var seqName = obj.Renderer.Sequence.Name;
				var seqTime = obj.Renderer.Sequence.Time;
				var unchanged = obj.HasCachedState
					&& obj.LastSceneModel == so
					&& string.Equals( obj.LastSequenceName, seqName, StringComparison.Ordinal )
					&& obj.LastSequenceTime == seqTime
					&& obj.LastWorldTransform.Position.AlmostEqual( world.Position, 1e-4f )
					&& obj.LastWorldTransform.Rotation.AlmostEqual( world.Rotation, 1e-6f )
					&& obj.LastWorldTransform.Scale.AlmostEqual( world.Scale, 1e-4f );
				if ( unchanged && !obj.AnyBodyMoved )
					continue;

				obj.HasCachedState = true;
				obj.LastSceneModel = so;
				obj.LastSequenceName = seqName;
				obj.LastSequenceTime = seqTime;
				obj.LastWorldTransform = world;

				if ( !unchanged && so.IsValid() )
				{
					// Externally driven animations (e.g. Halo3ScriptHost) write Sequence.Time: ensure bone transforms reflect it.
					so.Update( 0 );
				}
			}

			var anyMoved = false;
			for ( var b = 0; b < obj.Bodies.Count; b++ )
			{
				var body = obj.Bodies[b];
				var phys = body.PhysicsBody;
				if ( !phys.IsValid() )
					continue;

				if ( phys.BodyType != PhysicsBodyType.Keyframed )
					phys.BodyType = PhysicsBodyType.Keyframed;

				var prev = phys.Transform.WithScale( 1 );
				var next = (so.IsValid()
					? world.ToWorld( so.Transform.ToLocal( so.GetBoneWorldTransform( body.BoneIndex ) ) )
					: body.TargetTransform).WithScale( 1 );

				body.PrevTransform = prev;
				body.TargetTransform = next;
				body.Moved = !prev.Position.AlmostEqual( next.Position, 1e-4f ) || !prev.Rotation.AlmostEqual( next.Rotation, 1e-6f );

				if ( body.Moved )
				{
					anyMoved = true;
					body.LinearVelocity = (next.Position - prev.Position) / dt;
					body.AngularVelocity = ComputeAngularVelocity( prev.Rotation, next.Rotation, dt );
					body.SweptBounds = body.LocalBounds.Transform( prev ).AddBBox( body.LocalBounds.Transform( next ) ).Grow( 64f );

					phys.UseController = true;
					phys.Move( next, dt );
				}
				else
				{
					body.LinearVelocity = Vector3.Zero;
					body.AngularVelocity = Vector3.Zero;
					body.SweptBounds = body.LocalBounds.Transform( next ).Grow( 16f );
				}
			}
			obj.AnyBodyMoved = anyMoved;
		}

		// Provide exact rigid surface velocity to players standing on a moving body before PlayerController.PrePhysicsStep runs.
		foreach ( var snap in _players )
		{
			if ( snap.GroundBody is { Moved: true } carrier )
				snap.Player.GroundVelocity = carrier.VelocityAt( snap.StartPosition, dt );
		}
	}

	// After Box3D finishes stepping: keep players smoothly seated on moving/descending surfaces and prevent any tunneling/phasing through thin or fast rotating/moving geometry.
	void IScenePhysicsEvents.PostPhysicsStep()
	{
		if ( Scene.IsEditor || _objects.Count == 0 || _players.Count == 0 )
			return;

		var dt = Time.Delta;
		if ( dt <= 0 )
			return;

		foreach ( var snap in _players )
		{
			var player = snap.Player;
			if ( !IsSolidLocalPlayer( player ) )
				continue;

			var playerBody = player.Body.PhysicsBody;
			var up = player.WorldRotation.Up;
			var scale = MathF.Abs( player.WorldTransform.UniformScale );
			var rawBox = player.BodyBox();
			var playerBox = new BBox( rawBox.Mins * scale, rawBox.Maxs * scale );
			var pos = playerBody.Position;
			var adjusted = false;

			// Detect an intentional jump so seat-keeping does not pull a jumping player back down.
			var carrierVel = snap.GroundBody is { Moved: true } cb ? cb.VelocityAt( snap.StartPosition, dt ) : Vector3.Zero;
			var jumped = snap.WasGrounded && !player.IsOnGround && (player.Body.Velocity - carrierVel).Dot( up ) > 90f;

			// 1. Keep grounded players riding smoothly on rotating/descending surfaces (e.g. Zanzibar wheel's descending side, Ivory Tower elevator).
			if ( snap.GroundBody is { Moved: true } carrier && carrier.PhysicsBody.IsValid() && carrier.Owner.GameObject.IsValid() && !jumped )
			{
				var carryEnd = carrier.TargetTransform.PointToWorld( carrier.PrevTransform.PointToLocal( snap.StartPosition ) );
				var carryDelta = carryEnd - snap.StartPosition;
				var surfVel = carryDelta / dt;
				player.GroundVelocity = surfVel;

				if ( !player.IsOnGround && (player.Body.Velocity - surfVel).Dot( up ) <= 60f )
				{
					var drop = MathF.Max( -carryDelta.Dot( up ), 0f ) + 6f * scale;
					var seatHit = TraceOnlyBody( playerBox, pos + up * (2f * scale), pos - up * drop, player, carrier.PhysicsBody );
					if ( seatHit.Hit && !seatHit.StartedSolid && Vector3.GetAngle( up, seatHit.Normal ) <= MaxStandableAngle )
					{
						var targetPos = seatHit.EndPosition + seatHit.Normal * 0.1f;
						if ( TrySafeMove( playerBox, pos, targetPos, player, carrier.Owner.GameObject, out var safePos ) )
						{
							pos = safePos;
							adjusted = true;
							var relUp = (player.Body.Velocity - surfVel).Dot( up );
							if ( relUp < 0 )
								player.Body.Velocity -= up * relUp;
						}
					}
				}
			}

			// 2. Anti-tunneling relative sweep + penetration recovery against every moving bone body whose swept AABB reaches the player.
			var playerBounds = new BBox( pos + playerBox.Mins, pos + playerBox.Maxs ).Grow( 12f );
			for ( var oi = 0; oi < _objects.Count; oi++ )
			{
				var obj = _objects[oi];
				if ( !obj.ActiveBodies || !obj.GameObject.IsValid() )
					continue;

				for ( var bi = 0; bi < obj.Bodies.Count; bi++ )
				{
					var body = obj.Bodies[bi];
					if ( !body.Moved || !body.PhysicsBody.IsValid() )
						continue;

					if ( !body.SweptBounds.Overlaps( playerBounds ) )
						continue;

					// Transform tick-start player position through this bone's rigid motion T0 -> T1:
					// in T1's world frame, W_from -> W_to is the player's exact relative sweep against the body at T1.
					var wFrom = body.TargetTransform.PointToWorld( body.PrevTransform.PointToLocal( snap.StartPosition ) );
					var wTo = pos;
					var sweptThrough = false;

					if ( wFrom.DistanceSquared( wTo ) > 1e-4f )
					{
						var hit = TraceOnlyBody( playerBox, wFrom, wTo, player, body.PhysicsBody );
						if ( hit.Hit && !hit.StartedSolid && hit.Fraction < 0.999f )
						{
							sweptThrough = true;
							var surfVel = body.VelocityAt( hit.HitPosition, dt );
							var desired = hit.EndPosition + hit.Normal * SeparationSkin;

							if ( TrySafeMove( playerBox, pos, desired, player, obj.GameObject, out var safePos ) )
							{
								pos = safePos;
								adjusted = true;
								playerBounds = new BBox( pos + playerBox.Mins, pos + playerBox.Maxs ).Grow( 12f );
							}

							var rel = player.Body.Velocity - surfVel;
							var into = rel.Dot( hit.Normal );
							if ( into < 0 )
								player.Body.Velocity -= hit.Normal * into;

							if ( Vector3.GetAngle( up, hit.Normal ) <= MaxStandableAngle )
								player.GroundVelocity = surfVel;

							if ( DebugDraw )
								DebugOverlaySystem.Get( Scene ).Line( wFrom, hit.EndPosition, Color.Red, 0.25f );
						}
					}

					// If Box3D still left the player overlapping this moving body (e.g. edge pinch or StartedSolid), push cleanly out.
					if ( !sweptThrough && playerBody.ComputePenetration( body.PhysicsBody, out var sepDir, out var sepDist ) && sepDist > 0.05f )
					{
						var surfVel = body.VelocityAt( pos, dt );
						var fromVec = wFrom - pos;

						// If the minimum-translation vector points opposite both the surface motion and the entry side, flip toward the entry side so thin blades never eject the player backward through them.
						if ( fromVec.LengthSquared > 1e-4f && sepDir.Dot( fromVec ) < 0 && sepDir.Dot( surfVel ) < 0 )
						{
							var entryHit = TraceOnlyBody( playerBox, wFrom + fromVec.Normal * 4f, pos, player, body.PhysicsBody );
							if ( entryHit.Hit && !entryHit.StartedSolid )
							{
								sepDir = entryHit.Normal;
								sepDist = (entryHit.EndPosition - pos).Dot( sepDir );
							}
						}

						if ( sepDist > 0.05f )
						{
							var desired = pos + sepDir * (sepDist + SeparationSkin);
							if ( TrySafeMove( playerBox, pos, desired, player, obj.GameObject, out var safePos ) )
							{
								pos = safePos;
								adjusted = true;
								playerBounds = new BBox( pos + playerBox.Mins, pos + playerBox.Maxs ).Grow( 12f );
							}

							var rel = player.Body.Velocity - surfVel;
							var into = rel.Dot( sepDir );
							if ( into < 0 )
								player.Body.Velocity -= sepDir * into;

							if ( Vector3.GetAngle( up, sepDir ) <= MaxStandableAngle )
								player.GroundVelocity = surfVel;

							if ( DebugDraw )
								DebugOverlaySystem.Get( Scene ).Line( pos, pos + sepDir * 24f, Color.Yellow, 0.25f );
						}
					}
				}
			}

			if ( adjusted )
			{
				player.Body.WorldPosition = pos;
				playerBody.Position = pos;
			}
		}
	}

	// Smoothly interpolates visuals for owned looping/playing animations at monitor framerate before Stage.UpdateBones evaluates skinning.
	protected override void OnUpdate()
	{
		if ( Scene.IsEditor )
			return;

		var now = Time.NowDouble;
		for ( var i = 0; i < _objects.Count; i++ )
		{
			var obj = _objects[i];
			if ( !obj.ActiveBodies || !obj.OwnedPlayback || !obj.Renderer.IsValid() )
				continue;

			var so = obj.Renderer.SceneModel;
			if ( !so.IsValid() )
				continue;

			var duration = so.CurrentSequence.Duration;
			if ( duration > 0 )
				so.CurrentSequence.Time = obj.AnimTimeAt( now, duration );
		}

		if ( DebugDraw )
			DrawDebug();
	}

	void DrawDebug()
	{
		var overlay = DebugOverlaySystem.Get( Scene );
		foreach ( var obj in _objects )
		{
			if ( !obj.ActiveBodies )
				continue;
			foreach ( var body in obj.Bodies )
			{
				if ( !body.PhysicsBody.IsValid() )
					continue;
				var tx = body.PhysicsBody.Transform;
				overlay.Box( body.LocalBounds, body.Moved ? Color.Green : Color.Cyan, 0.05f, tx );
				if ( body.Moved )
					overlay.Line( tx.Position, tx.Position + body.LinearVelocity * 0.25f, Color.Yellow, 0.05f );
			}
		}
	}

	// Sweeps a player box from -> to and returns the earliest clean entry hit belonging strictly to targetBody.
	SceneTraceResult TraceOnlyBody( BBox box, Vector3 from, Vector3 to, PlayerController player, PhysicsBody targetBody )
	{
		var best = default( SceneTraceResult );
		var found = false;
		foreach ( var hit in Scene.Trace.Box( box, from, to )
			.IgnoreGameObjectHierarchy( player.GameObject )
			.WithCollisionRules( player.Tags )
			.UseHitPosition()
			.RunAll() )
		{
			if ( hit.Body != targetBody || hit.StartedSolid )
				continue;
			if ( !found || hit.Fraction < best.Fraction )
			{
				best = hit;
				found = true;
			}
		}
		return best;
	}

	// Moves from -> desired without pushing the player into static world geometry (ignoring the pushing moving object itself).
	// If pinched against a static wall/floor, slides the push parallel to the static obstacle's plane so the player escapes cleanly instead of clipping into the level.
	bool TrySafeMove( BBox box, Vector3 from, Vector3 desired, PlayerController player, GameObject ignoredOwnerObject, out Vector3 result )
	{
		result = from;
		var delta = desired - from;
		if ( delta.LengthSquared < 1e-6f )
			return false;

		var activeBox = box;
		var trace = Scene.Trace.Box( activeBox, from, desired )
			.IgnoreGameObjectHierarchy( player.GameObject )
			.IgnoreGameObject( ignoredOwnerObject )
			.WithCollisionRules( player.Tags )
			.Run();

		// A player standing on a static floor or brushing a wall can report StartedSolid from tiny contact overlap;
		// retry with a slightly inset box so static floor contact does not block horizontal push-out by a moving blade.
		if ( trace.StartedSolid )
		{
			var inset = new BBox( box.Mins + 0.5f, box.Maxs - 0.5f );
			if ( inset.Size.x > 1f && inset.Size.y > 1f && inset.Size.z > 1f )
			{
				activeBox = inset;
				trace = Scene.Trace.Box( activeBox, from, desired )
					.IgnoreGameObjectHierarchy( player.GameObject )
					.IgnoreGameObject( ignoredOwnerObject )
					.WithCollisionRules( player.Tags )
					.Run();
			}
		}

		if ( !trace.Hit )
		{
			result = desired;
			return true;
		}

		if ( !trace.StartedSolid && trace.Fraction > 0.01f )
		{
			var partial = trace.EndPosition + trace.Normal * 0.05f;
			// Try sliding the remaining push along the static obstacle's plane.
			var remaining = desired - partial;
			var intoWall = remaining.Dot( trace.Normal );
			if ( intoWall < 0 )
			{
				var slide = remaining - trace.Normal * intoWall;
				if ( slide.LengthSquared > 1e-4f )
				{
					var slideTrace = Scene.Trace.Box( activeBox, partial, partial + slide )
						.IgnoreGameObjectHierarchy( player.GameObject )
						.IgnoreGameObject( ignoredOwnerObject )
						.WithCollisionRules( player.Tags )
						.Run();
					result = slideTrace.Hit ? (slideTrace.StartedSolid ? partial : slideTrace.EndPosition + slideTrace.Normal * 0.05f) : partial + slide;
					return result.DistanceSquared( from ) > 1e-6f;
				}
			}

			result = partial;
			return result.DistanceSquared( from ) > 1e-6f;
		}

		return false;
	}

	static bool IsSolidLocalPlayer( PlayerController player ) =>
		player.IsValid() && player.Active && !player.IsProxy
		&& player.Body.IsValid() && player.Body.MotionEnabled && player.Body.PhysicsBody is { IsValid: true, Enabled: true }
		&& !player.Tags.Has( "noclip" ) && !player.Body.Tags.Has( "noclip" );

	static Vector3 ComputeAngularVelocity( Rotation from, Rotation to, float dt )
	{
		var dq = to * from.Inverse;
		if ( dq.w < 0 )
			dq = new Rotation( -dq.x, -dq.y, -dq.z, -dq.w );

		var sinHalf = MathF.Sqrt( dq.x * dq.x + dq.y * dq.y + dq.z * dq.z );
		if ( sinHalf <= 1e-6f )
			return Vector3.Zero;

		var angle = 2f * MathF.Atan2( sinHalf, dq.w );
		return new Vector3( dq.x, dq.y, dq.z ) * (angle / (sinHalf * dt));
	}

	// Shared across Halo CE, Halo 2 and Halo 3 scenes in play mode.
	static readonly SceneFeature Feature = SceneFeature.Of<MovingGeometry>( "halo moving geometry", null,
		scene => !scene.IsEditor && scene.FindAllWithTag( Tag ).Any(),
		"Couldn't add the Halo moving geometry controller",
		editorScenes: false, prefabScenes: false );

	public static void Watch() => SceneWatcher.Watch( Feature );
}
