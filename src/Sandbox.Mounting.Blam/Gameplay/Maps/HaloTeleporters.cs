using System;
using Blam.Vehicles;
using Halo.Vehicles;
using HaloShared;
using Sandbox.Mounting.Blam;

namespace HaloWeapons;

// Runs Halo CE, Halo 2 and Halo 3 multiplayer teleporters for loaded Halo scenes in play mode:
// players, vehicles, projectiles/grenades (when Passability.Projectiles is set), and entry/exit sounds + effects.
public sealed class HaloTeleporters : GameObjectSystem<HaloTeleporters> {
	enum TeleporterGame { Halo1, Halo2, Gen3 }
	enum BoundaryShape { Sphere = 1, Cylinder = 2, Box = 3 }

	[Flags]
	enum Passability : byte {
		None = 0,
		DisallowPlayers = 1 << 0,
		LightLandVehicles = 1 << 1,
		HeavyLandVehicles = 1 << 2,
		FlyingVehicles = 1 << 3,
		AllVehicles = LightLandVehicles | HeavyLandVehicles | FlyingVehicles,
		Projectiles = 1 << 4,
	}

	sealed class Node {
		public GameObject Object;
		public TeleporterGame Game;
		// The mount ident of the map it came with.
		public string Ident;
		public int Channel;
		public bool IsSender;
		public bool IsReceiver;
		public BoundaryShape Shape;
		public float Width;
		public float Length;
		public float PositiveHeight;
		public float NegativeHeight;
		public Passability Passability;
		public float RechargeSeconds;
		public TimeUntil ReadyAt;
		public float LastProjectileFxAt;

		public bool CanPassPlayers => (Passability & Passability.DisallowPlayers) == 0;
		public bool CanPassProjectiles => (Passability & Passability.Projectiles) != 0;
		public bool CanPassVehicle( Passability kind ) => (Passability & kind) != 0;
	}

	sealed class PlayerState {
		public bool JustTeleported;
		public GameObject CeLatchedSender;
		public Vector3 PendingArrivalPosition;
		public float PendingArrivalUntil;
	}

	// Halo CE and Halo 2 use a 0.5 wu trigger sphere; CE keeps arrival latched until 1.0 wu away.
	static readonly float CeH2Radius = WorldUnits.ToInches( 0.5f );
	static readonly float CeClearRadius = WorldUnits.ToInches( 1.0f );
	static readonly float HalfWu = WorldUnits.ToInches( 0.5f );
	static readonly float OneWu = WorldUnits.ToInches( 1.0f );
	static readonly float RemoteArrivalRadius = WorldUnits.ToInches( 2.0f );

	// Small lift above exit flags and pads so feet, wheels or projectiles never clip into sloped floors.
	const float PlayerExitLift = 8f;
	const float VehicleExitLift = 16f;
	const float ProjectileExitLift = 20f;
	const float ProjectileExitOffset = 14f;
	const float ProjectileCooldownSeconds = 0.25f;
	const float ProjectileFxThrottleSeconds = 0.15f;
	const float RemoteArrivalGraceSeconds = 0.5f;
	const float ScanIntervalSeconds = 2.0f;

	// Standard teleporter sound and visual effect tag paths per game (resolved lazily when mounted).
	static string SoundPath( string ident ) => ident == "haloce"
		? "mount://haloce/sound/sfx/ui/teleporter_activate.sound"
		: $"mount://{ident}/sound/game_sfx/multiplayer/teleporter_activate.sound";
	const string Halo1EffectTag = "effects/coop teleport";
	const string Halo2EffectTag = "effects/gameplay/coop_teleport";
	static string Gen3EffectPrefabPath( string ident ) => string.Equals( ident, "haloreach", StringComparison.OrdinalIgnoreCase )
		? $"mount://{ident}/objects/characters/spartans/fx/coop_teleport/coop_teleport.prefab"
		: $"mount://{ident}/objects/characters/masterchief/fx/coop_teleport.prefab";

	// Looked up once per game ident; null when that game's file isn't mounted.
	static readonly Dictionary<string, SoundEvent> CachedSounds = new( StringComparer.OrdinalIgnoreCase );
	static readonly Dictionary<string, PrefabFile> CachedEffects = new( StringComparer.OrdinalIgnoreCase );

	readonly List<Node> _senders = new();
	readonly List<Node> _receivers = new();
	readonly Dictionary<GameObject, Node> _byObject = new();
	readonly Dictionary<GameObject, TimeUntil> _previousReady = new();
	readonly Dictionary<PlayerController, PlayerState> _players = new();
	readonly HashSet<Component> _teleportedVehicles = new();
	readonly Dictionary<object, float> _teleportedProjectiles = new();
	readonly List<Node> _candidates = new();
	bool _anyVehicleSender;
	bool _anyProjectileSender;
	TimeUntil _nextScan;

	public HaloTeleporters( Scene scene ) : base( scene ) {
		// Apply teleports after PlayerController finishes resolving movement during PhysicsStep.
		Listen( Stage.FinishFixedUpdate, 0, Tick, "Halo.Teleporters" );
	}

	void Tick() {
		if ( !Game.IsPlaying || Scene.IsEditor || !Networking.IsHost ) return;
		if ( _nextScan <= 0 || NeedsRescan() ) {
			_nextScan = ScanIntervalSeconds;
			Scan();
		}
		if ( _senders.Count == 0 ) return;

		UpdatePlayers();
		if ( _anyVehicleSender ) UpdateVehicles();
		if ( _anyProjectileSender ) UpdateProjectiles();
	}

	bool NeedsRescan() {
		for ( var i = 0; i < _senders.Count; i++ )
			if ( !_senders[i].Object.IsValid() || !_senders[i].Object.Active ) return true;
		for ( var i = 0; i < _receivers.Count; i++ )
			if ( !_receivers[i].Object.IsValid() || !_receivers[i].Object.Active ) return true;
		return false;
	}

	// Discovers CE, Halo 2 and Halo 3 teleporters by tag while preserving active recharge timers.
	void Scan() {
		_previousReady.Clear();
		foreach ( var (go, node) in _byObject )
			if ( go.IsValid() && node.ReadyAt > 0 ) _previousReady[go] = node.ReadyAt;

		_senders.Clear();
		_receivers.Clear();
		_byObject.Clear();
		_anyVehicleSender = false;
		_anyProjectileSender = false;

		ScanTagged( "netgame_flag" );
		ScanTagged( "halo3_mp" );
		_previousReady.Clear();
	}

	void ScanTagged( string tag ) {
		foreach ( var go in Scene.FindAllWithTag( tag ) ) {
			if ( !go.IsValid() || !go.Active || _byObject.ContainsKey( go ) ) continue;
			var node = TryParse( go );
			if ( node is null ) continue;

			if ( _previousReady.TryGetValue( go, out var readyAt ) ) node.ReadyAt = readyAt;
			_byObject[go] = node;
			if ( node.IsSender ) {
				_senders.Add( node );
				if ( node.CanPassVehicle( Passability.AllVehicles ) ) _anyVehicleSender = true;
				if ( node.CanPassProjectiles ) _anyProjectileSender = true;
			}
			if ( node.IsReceiver ) _receivers.Add( node );
		}
	}

	static Node TryParse( GameObject go ) {
		if ( go.Tags.Has( "netgame_flag", false ) ) {
			var ceFrom = go.Tags.Has( "teleport_from", false );
			var ceTo = go.Tags.Has( "teleport_to", false );
			if ( ceFrom || ceTo ) {
				if ( IntTag( go, "channel_" ) is not int channel ) return null;
				return new Node {
					Object = go,
					Game = TeleporterGame.Halo1,
					Ident = "haloce",
					Channel = channel,
					IsSender = ceFrom,
					IsReceiver = ceTo,
					Shape = BoundaryShape.Sphere,
					Width = CeH2Radius,
				};
			}

			var h2Src = go.Tags.Has( "teleporter_source", false );
			var h2Dst = go.Tags.Has( "teleporter_destination", false );
			if ( h2Src || h2Dst ) {
				if ( IntTag( go, "id_" ) is not int id ) return null;
				return new Node {
					Object = go,
					Game = TeleporterGame.Halo2,
					Ident = "halo2",
					Channel = id,
					IsSender = h2Src,
					IsReceiver = h2Dst,
					// Halo 2's netgame flags have no per-class vehicle restrictions.
					Passability = Passability.AllVehicles,
					Shape = BoundaryShape.Sphere,
					Width = CeH2Radius,
					RechargeSeconds = (IntTag( go, "tp_cd_" ) ?? 0) * 0.001f,
				};
			}
		}

		if ( go.Tags.Has( "halo3_mp", false ) ) {
			var twoWay = go.Tags.Has( "halo3_mp_teleporter_2way", false );
			var sender = twoWay || go.Tags.Has( "halo3_mp_teleporter_sender", false );
			var receiver = twoWay || go.Tags.Has( "halo3_mp_teleporter_receiver", false );
			if ( !sender && !receiver ) return null;
			if ( HaloSceneMarkers.GameAt( go ) is not { } ident ) return null;

			var shape = go.Tags.Has( "shape_sphere", false ) ? BoundaryShape.Sphere
				: go.Tags.Has( "shape_box", false ) ? BoundaryShape.Box
				: BoundaryShape.Cylinder;

			return new Node {
				Object = go,
				Game = TeleporterGame.Gen3,
				Ident = ident,
				Channel = IntTag( go, "channel_" ) ?? 0,
				IsSender = sender,
				IsReceiver = receiver,
				Shape = shape,
				Width = MilliWuToInches( go, "tp_w_", 0.4f ),
				Length = MilliWuToInches( go, "tp_l_", 0f ),
				PositiveHeight = MilliWuToInches( go, "tp_h_", 1.0f ),
				NegativeHeight = MilliWuToInches( go, "tp_n_", 0.25f ),
				Passability = (Passability)(IntTag( go, "tp_pass_" ) ?? 0),
				RechargeSeconds = (IntTag( go, "tp_cd_" ) ?? 0) * 0.001f,
			};
		}

		return null;
	}

	static int? IntTag( GameObject go, string prefix ) {
		foreach ( var tag in go.Tags.TryGetAll() ) {
			if ( tag.StartsWith( prefix, StringComparison.Ordinal ) && int.TryParse( tag[prefix.Length..], out var value ) )
				return value;
		}
		return null;
	}

	static float MilliWuToInches( GameObject go, string prefix, float fallbackWu ) =>
		WorldUnits.ToInches( IntTag( go, prefix ) is int milli ? milli * 0.001f : fallbackWu );

	void UpdatePlayers() {
		PrunePlayers();

		foreach ( var player in Scene.GetAllComponents<PlayerController>() ) {
			if ( !player.IsValid() || !player.Active || player.IsSeated || player.Health <= 0 ) continue;
			var state = StateFor( player );

			// Remote owners need a brief round-trip before their proxy position reflects the teleport.
			if ( state.PendingArrivalUntil > 0 ) {
				var arrived = player.WorldPosition.Distance( state.PendingArrivalPosition ) <= RemoteArrivalRadius;
				if ( arrived || Time.Now >= state.PendingArrivalUntil ) state.PendingArrivalUntil = 0;
				else continue;
			}

			if ( state.CeLatchedSender is { } latched ) {
				if ( !latched.IsValid() || player.WorldPosition.Distance( latched.WorldPosition ) > CeClearRadius )
					state.CeLatchedSender = null;
			}

			var inH2OrH3Zone = false;
			for ( var i = 0; i < _senders.Count; i++ ) {
				var s = _senders[i];
				if ( s.Game == TeleporterGame.Halo1 ) continue;
				if ( s.Game == TeleporterGame.Halo2 && s.ReadyAt > 0 ) continue;
				if ( ContainsPlayer( s, player, expanded: s.Game == TeleporterGame.Gen3 ) ) {
					inH2OrH3Zone = true;
					break;
				}
			}
			if ( !inH2OrH3Zone ) state.JustTeleported = false;

			for ( var i = 0; i < _senders.Count; i++ ) {
				var sender = _senders[i];
				if ( !sender.CanPassPlayers || sender.ReadyAt > 0 ) continue;
				if ( !ContainsPlayer( sender, player, expanded: false ) ) continue;

				if ( sender.Game == TeleporterGame.Halo1 ) {
					if ( sender.Object == state.CeLatchedSender ) continue;
				}
				else if ( state.JustTeleported ) continue;

				var receiver = ChooseReceiver( sender, vehicleKind: null );
				if ( receiver is null ) continue;

				TeleportPlayer( sender, receiver, player, state );
				break;
			}
		}
	}

	void TeleportPlayer( Node sender, Node receiver, PlayerController player, PlayerState state ) {
		var entryFxPos = player.WorldPosition + Vector3.Up * (player.CurrentHeight * 0.5f);
		var exitPos = receiver.Object.WorldPosition;
		var lift = sender.Game == TeleporterGame.Gen3
			? MathF.Max( PlayerExitLift, MathF.Abs( player.WorldPosition.z - sender.Object.WorldPosition.z ) )
			: PlayerExitLift;
		var destination = exitPos + Vector3.Up * lift;

		var absoluteFacing = sender.Game == TeleporterGame.Gen3;
		Vector3 exitForward;
		float yaw;
		if ( absoluteFacing ) {
			exitForward = receiver.Object.WorldRotation.Forward.Normal;
			yaw = HorizontalYaw( exitForward );
		}
		else {
			exitForward = Vector3.Forward;
			yaw = receiver.Object.WorldRotation.Yaw() - sender.Object.WorldRotation.Yaw();
		}

		if ( sender.Game == TeleporterGame.Halo1 ) {
			state.CeLatchedSender = FindCeSenderNear( destination );
		}
		else {
			state.JustTeleported = true;
		}

		if ( player.IsProxy ) {
			state.PendingArrivalPosition = destination;
			state.PendingArrivalUntil = Time.Now + RemoteArrivalGraceSeconds;
		}

		if ( sender.RechargeSeconds > 0 ) sender.ReadyAt = sender.RechargeSeconds;

		RelocatePlayer( player, destination, absoluteFacing, yaw, exitForward );
		BroadcastTeleportEffect( (int)sender.Game, sender.Ident, entryFxPos, destination + Vector3.Up * (player.CurrentHeight * 0.5f), isProjectile: false, player.GameObject );
	}

	GameObject FindCeSenderNear( Vector3 position ) {
		for ( var i = 0; i < _senders.Count; i++ ) {
			var s = _senders[i];
			if ( s.Game == TeleporterGame.Halo1 && s.Object.WorldPosition.Distance( position ) <= CeClearRadius )
				return s.Object;
		}
		return null;
	}

	void UpdateVehicles() {
		_teleportedVehicles.RemoveWhere( v => !v.IsValid() || !v.Active );

		foreach ( var vehicle in Scene.GetAllComponents<HaloVehicle>() ) {
			if ( !vehicle.IsValid() || !vehicle.Active ) continue;
			var kind = vehicle.Definition?.Kind switch {
				VehicleKind.Jeep or VehicleKind.Scout => Passability.LightLandVehicles,
				VehicleKind.Tank => Passability.HeavyLandVehicles,
				VehicleKind.Fighter or VehicleKind.Plane => Passability.FlyingVehicles,
				_ => Passability.None,
			};
			UpdateVehicle( vehicle, kind, !vehicle.Frozen && vehicle.Driver.IsValid() );
		}

		foreach ( var vehicle in Scene.GetAllComponents<HavokVehicle>() ) {
			if ( !vehicle.IsValid() || !vehicle.Active || vehicle.IsAttachedTurret ) continue;
			var kind = vehicle.Definition?.Kind switch {
				HavokVehicleKind.HumanJeep or HavokVehicleKind.AlienScout or HavokVehicleKind.Chopper => Passability.LightLandVehicles,
				HavokVehicleKind.HumanTank => Passability.HeavyLandVehicles,
				HavokVehicleKind.AlienFighter or HavokVehicleKind.Vtol or HavokVehicleKind.HumanPlane or HavokVehicleKind.SpaceFighter => Passability.FlyingVehicles,
				_ => Passability.None,
			};
			UpdateVehicle( vehicle, kind, !vehicle.Frozen && vehicle.Driver.IsValid() );
		}
	}

	void UpdateVehicle( Component vehicle, Passability kind, bool canTeleport ) {
		if ( kind == Passability.None ) return;
		if ( _teleportedVehicles.Contains( vehicle ) ) {
			foreach ( var sender in _senders )
				if ( sender.CanPassVehicle( kind ) && ContainsPoint( sender, vehicle.WorldPosition, expanded: true ) ) return;
			_teleportedVehicles.Remove( vehicle );
		}
		if ( !canTeleport ) return;

		foreach ( var sender in _senders ) {
			if ( sender.ReadyAt > 0 || !sender.CanPassVehicle( kind ) ) continue;
			if ( !ContainsPoint( sender, vehicle.WorldPosition, expanded: false ) ) continue;

			var receiver = ChooseReceiver( sender, kind );
			if ( receiver is null ) continue;

			TeleportVehicle( sender, receiver, vehicle );
			break;
		}
	}

	void TeleportVehicle( Node sender, Node receiver, Component vehicle ) {
		var entryPos = vehicle.WorldPosition;
		var exitRot = receiver.Object.WorldRotation;
		var exitForward = exitRot.Forward.Normal;
		var lift = MathF.Max( VehicleExitLift, MathF.Abs( entryPos.z - sender.Object.WorldPosition.z ) );
		var destination = receiver.Object.WorldPosition + Vector3.Up * lift;
		var exitYaw = HorizontalYaw( exitForward );

		_teleportedVehicles.Add( vehicle );
		if ( sender.RechargeSeconds > 0 ) sender.ReadyAt = sender.RechargeSeconds;

		if ( vehicle is HaloVehicle ce )
			ce.Teleport( destination, exitRot, exitForward * ce.SimVelocity.Length );
		else if ( vehicle is HavokVehicle havok )
			havok.Teleport( destination, exitRot, exitForward * havok.SimVelocity.Length );

		// Include passengers on child turrets.
		foreach ( var seat in vehicle.GameObject.GetComponentsInChildren<BaseChair>() ) {
			if ( !seat.IsValid() || seat.GetOccupant() is not { IsValid: true } rider ) continue;
			StateFor( rider ).JustTeleported = true;
			TurnSeatedRider( rider, exitYaw );
		}

		BroadcastTeleportEffect( (int)sender.Game, sender.Ident, entryPos, destination, isProjectile: false );
	}

	void UpdateProjectiles() {
		PruneProjectiles();

		// 1. Halo CE projectiles & grenades.
		if ( global::Halo.Combat.ProjectileSimulation.Get( Scene ) is { Active.Count: > 0 } ceSim ) {
			for ( var i = 0; i < ceSim.Active.Count; i++ ) {
				var p = ceSim.Active[i];
				if ( p.Dead || p.Stuck || p.AttachedTo is not null || !p.Authoritative ) continue;
				if ( IsProjectileOnCooldown( p ) ) continue;

				if ( !TryFindProjectileSenderAndReceiver( p.PreviousPosition, p.Position, out var sender, out var receiver ) )
					continue;

				var entryPos = p.Position;
				var (dest, vel) = ComputeProjectileExit( sender, receiver, entryPos, p.Velocity );
				ApplyCeProjectileTeleport( p, dest, vel );
				_teleportedProjectiles[p] = Time.Now + ProjectileCooldownSeconds;

				if ( p.Launch.Key.Valid )
					RemoteTeleportCeProjectile( p.Launch.Key.Shooter, p.Launch.Key.Tick, p.Launch.Key.Index, dest, vel );
				EmitProjectileEffect( sender, entryPos, dest );
			}
		}

		// 2. Halo 2 projectiles & grenades.
		if ( global::Halo2.Combat.ProjectileSimulation.Get( Scene ) is { Active.Count: > 0 } h2Sim ) {
			for ( var i = 0; i < h2Sim.Active.Count; i++ ) {
				var p = h2Sim.Active[i];
				if ( p.Dead || p.Stuck || p.AttachedTo is not null || !p.Authoritative ) continue;
				if ( IsProjectileOnCooldown( p ) ) continue;

				if ( !TryFindProjectileSenderAndReceiver( p.PreviousPosition, p.Position, out var sender, out var receiver ) )
					continue;

				var entryPos = p.Position;
				var (dest, vel) = ComputeProjectileExit( sender, receiver, entryPos, p.Velocity );
				ApplyH2ProjectileTeleport( p, dest, vel );
				_teleportedProjectiles[p] = Time.Now + ProjectileCooldownSeconds;

				if ( p.Launch.Key.Valid )
					RemoteTeleportH2Projectile( p.Launch.Key.Shooter, p.Launch.Key.Tick, p.Launch.Key.Index, dest, vel );
				EmitProjectileEffect( sender, entryPos, dest );
			}
		}

		// 3. Sandbox physical projectiles, bolts and grenades (Rigidbodies tagged projectile/grenade/bolt).
		foreach ( var body in Scene.GetAllComponents<Rigidbody>() ) {
			if ( !body.IsValid() || !body.Active || body.IsProxy || !body.MotionEnabled ) continue;
			var go = body.GameObject;
			if ( !IsPhysicalProjectile( go ) ) continue;
			if ( IsProjectileOnCooldown( go ) ) continue;

			var pos = body.WorldPosition;
			var prev = pos - body.Velocity * MathF.Min( Time.Delta, 0.05f );
			if ( !TryFindProjectileSenderAndReceiver( prev, pos, out var sender, out var receiver ) )
				continue;

			var (dest, vel) = ComputeProjectileExit( sender, receiver, pos, body.Velocity );
			body.WorldPosition = dest;
			body.Velocity = vel;
			body.Transform.ClearInterpolation();
			_teleportedProjectiles[go] = Time.Now + ProjectileCooldownSeconds;

			EmitProjectileEffect( sender, pos, dest );
		}
	}

	bool TryFindProjectileSenderAndReceiver( Vector3 prevPos, Vector3 curPos, out Node sender, out Node receiver ) {
		for ( var i = 0; i < _senders.Count; i++ ) {
			var s = _senders[i];
			if ( !s.CanPassProjectiles || s.ReadyAt > 0 ) continue;
			if ( !IntersectsSegment( s, prevPos, curPos ) ) continue;

			var r = ChooseProjectileReceiver( s );
			if ( r is null ) continue;

			sender = s;
			receiver = r;
			return true;
		}
		sender = null;
		receiver = null;
		return false;
	}

	Node ChooseProjectileReceiver( Node sender ) {
		_candidates.Clear();
		for ( var i = 0; i < _receivers.Count; i++ ) {
			var r = _receivers[i];
			if ( r.Game != sender.Game || r.Channel != sender.Channel || r.Object == sender.Object ) continue;
			_candidates.Add( r );
		}
		if ( _candidates.Count == 0 ) return null;
		return sender.Game == TeleporterGame.Gen3 ? Game.Random.FromList( _candidates ) : _candidates[0];
	}

	static (Vector3 Position, Vector3 Velocity) ComputeProjectileExit( Node sender, Node receiver, Vector3 entryPos, Vector3 velocity ) {
		var exitForward = receiver.Object.WorldRotation.Forward.Normal;
		var flatForward = exitForward.WithZ( 0 );
		flatForward = flatForward.LengthSquared > 1e-4f ? flatForward.Normal : Vector3.Forward;

		var lift = MathF.Max( ProjectileExitLift, Math.Clamp( entryPos.z - sender.Object.WorldPosition.z, 8f, 64f ) );
		var destination = receiver.Object.WorldPosition + Vector3.Up * lift + flatForward * ProjectileExitOffset;

		var horizSpeed = velocity.WithZ( 0 ).Length;
		var newVelocity = horizSpeed > 1f
			? flatForward * horizSpeed + Vector3.Up * velocity.z
			: flatForward * 80f + Vector3.Up * MathF.Max( velocity.z, 40f );

		return (destination, newVelocity);
	}

	static bool IsPhysicalProjectile( GameObject go ) {
		if ( !go.IsValid() ) return false;
		if ( !(go.Tags.Has( "projectile", false ) || go.Tags.Has( "grenade", false ) || go.Tags.Has( "bolt", false )) )
			return false;
		return go.GetComponent<PlayerController>() is null && go.GetComponent<HaloVehicle>() is null && go.GetComponent<HavokVehicle>() is null;
	}

	bool IsProjectileOnCooldown( object key ) =>
		_teleportedProjectiles.TryGetValue( key, out var until ) && Time.Now < until;

	void PruneProjectiles() {
		if ( _teleportedProjectiles.Count == 0 ) return;
		List<object> expired = null;
		foreach ( var (key, until) in _teleportedProjectiles ) {
			if ( Time.Now >= until || (key is GameObject go && !go.IsValid()) )
				(expired ??= new()).Add( key );
		}
		if ( expired is null ) return;
		foreach ( var key in expired ) _teleportedProjectiles.Remove( key );
	}

	void EmitProjectileEffect( Node sender, Vector3 entryPos, Vector3 exitPos ) {
		if ( Time.Now - sender.LastProjectileFxAt < ProjectileFxThrottleSeconds ) return;
		sender.LastProjectileFxAt = Time.Now;
		BroadcastTeleportEffect( (int)sender.Game, sender.Ident, entryPos, exitPos, isProjectile: true );
	}

	Node ChooseReceiver( Node sender, Passability? vehicleKind ) {
		_candidates.Clear();
		for ( var i = 0; i < _receivers.Count; i++ ) {
			var r = _receivers[i];
			if ( r.Game != sender.Game || r.Channel != sender.Channel || r.Object == sender.Object ) continue;
			if ( vehicleKind is { } kind ? !r.CanPassVehicle( kind ) : !r.CanPassPlayers ) continue;
			_candidates.Add( r );
		}

		if ( _candidates.Count == 0 ) return null;
		// CE and Halo 2 take the first matching destination in scenario order; Halo 3 picks randomly.
		return sender.Game == TeleporterGame.Gen3 ? Game.Random.FromList( _candidates ) : _candidates[0];
	}

	static bool ContainsPlayer( Node node, PlayerController player, bool expanded ) {
		var feet = player.WorldPosition;
		if ( ContainsPoint( node, feet, expanded ) ) return true;
		return node.Game == TeleporterGame.Gen3
			&& ContainsPoint( node, feet + Vector3.Up * (player.CurrentHeight * 0.5f), expanded );
	}

	static bool IntersectsSegment( Node node, Vector3 a, Vector3 b ) {
		if ( ContainsPoint( node, b, expanded: false ) || ContainsPoint( node, a, expanded: false ) )
			return true;

		var ab = b - a;
		var lenSq = ab.LengthSquared;
		if ( lenSq < 1e-4f ) return false;

		var center = node.Object.WorldPosition + Vector3.Up * (node.PositiveHeight * 0.5f);
		var t = Math.Clamp( (center - a).Dot( ab ) / lenSq, 0f, 1f );
		return ContainsPoint( node, a + ab * t, expanded: false );
	}

	static bool ContainsPoint( Node node, Vector3 point, bool expanded ) {
		var local = node.Object.WorldTransform.WithScale( 1 ).PointToLocal( point );
		var growRadius = expanded && node.Game == TeleporterGame.Gen3 ? HalfWu : 0f;
		var growBox = expanded && node.Game == TeleporterGame.Gen3 ? OneWu : 0f;
		var growHeight = expanded && node.Game == TeleporterGame.Gen3 ? HalfWu : 0f;

		switch ( node.Shape ) {
			case BoundaryShape.Sphere: {
				var radius = node.Width + growRadius;
				return radius > 0.01f && local.LengthSquared <= radius * radius;
			}
			case BoundaryShape.Cylinder: {
				var radius = node.Width + growRadius;
				var posH = node.PositiveHeight + growHeight;
				var negH = node.NegativeHeight + growHeight;
				return radius > 0.01f && posH + negH > 0.01f
					&& local.z >= -negH && local.z <= posH
					&& local.x * local.x + local.y * local.y <= radius * radius;
			}
			case BoundaryShape.Box: {
				var width = node.Width + growBox;
				var length = node.Length + growBox;
				var posH = node.PositiveHeight + growHeight;
				var negH = node.NegativeHeight + growHeight;
				return width > 0.01f && length > 0.01f && posH + negH > 0.01f
					&& MathF.Abs( local.x ) <= width * 0.5f
					&& MathF.Abs( local.y ) <= length * 0.5f
					&& local.z >= -negH && local.z <= posH;
			}
			default:
				return false;
		}
	}

	static float HorizontalYaw( Vector3 forward ) {
		var flat = forward.WithZ( 0 );
		return (flat.LengthSquared > 1e-6f ? flat.Normal : Vector3.Forward).EulerAngles.yaw;
	}

	PlayerState StateFor( PlayerController player ) {
		if ( !_players.TryGetValue( player, out var state ) ) _players[player] = state = new PlayerState();
		return state;
	}

	void PrunePlayers() {
		if ( _players.Count == 0 ) return;
		List<PlayerController> dead = null;
		foreach ( var player in _players.Keys ) {
			if ( !player.IsValid() ) (dead ??= new()).Add( player );
		}
		if ( dead is null ) return;
		foreach ( var player in dead ) _players.Remove( player );
	}

	static void RelocatePlayer( PlayerController player, Vector3 position, bool absoluteFacing, float yaw, Vector3 exitForward ) {
		if ( player.IsProxy && player.Network.Owner is { } owner ) {
			using ( Rpc.FilterInclude( owner ) ) RemoteMovePlayer( player.GameObject, position, absoluteFacing, yaw, exitForward );
		}
		else {
			MovePlayer( player, position, absoluteFacing, yaw, exitForward );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	static void RemoteMovePlayer( GameObject actor, Vector3 position, bool absoluteFacing, float yaw, Vector3 exitForward ) {
		if ( actor.IsValid() && !actor.IsProxy && actor.GetComponent<PlayerController>() is { IsValid: true } player )
			MovePlayer( player, position, absoluteFacing, yaw, exitForward );
	}

	static void MovePlayer( PlayerController player, Vector3 position, bool absoluteFacing, float yaw, Vector3 exitForward ) {
		player.WorldPosition = position;
		player.EyeAngles = absoluteFacing
			? player.EyeAngles.WithYaw( yaw )
			: player.EyeAngles.WithYaw( player.EyeAngles.yaw + yaw );
		player.PreventGrounding( MathF.Max( Time.Delta, player.Scene.FixedDelta ) );
		if ( player.Body.IsValid() ) {
			player.Body.Velocity = absoluteFacing
				? exitForward * player.Body.Velocity.Length
				: Rotation.FromYaw( yaw ) * player.Body.Velocity;
		}
		player.Transform.ClearInterpolation();
	}

	static void TurnSeatedRider( PlayerController rider, float yaw ) {
		if ( rider.IsProxy && rider.Network.Owner is { } owner ) {
			using ( Rpc.FilterInclude( owner ) ) RemoteTurnRider( rider.GameObject, yaw );
		}
		else {
			rider.EyeAngles = rider.EyeAngles.WithYaw( yaw );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	static void RemoteTurnRider( GameObject actor, float yaw ) {
		if ( actor.IsValid() && !actor.IsProxy && actor.GetComponent<PlayerController>() is { IsValid: true } rider )
			rider.EyeAngles = rider.EyeAngles.WithYaw( yaw );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	static void RemoteTeleportCeProjectile( int shooter, int tick, int index, Vector3 position, Vector3 velocity ) {
		if ( Networking.IsHost ) return;
		var sim = global::Halo.Combat.ProjectileSimulation.Get( Game.ActiveScene );
		if ( sim is null ) return;
		var key = new global::Halo.Combat.ProjectileKey( shooter, tick, index );
		for ( var i = 0; i < sim.Active.Count; i++ ) {
			var p = sim.Active[i];
			if ( !p.Dead && p.Launch.Key == key ) {
				ApplyCeProjectileTeleport( p, position, velocity );
				break;
			}
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	static void RemoteTeleportH2Projectile( int shooter, int tick, int index, Vector3 position, Vector3 velocity ) {
		if ( Networking.IsHost ) return;
		var sim = global::Halo2.Combat.ProjectileSimulation.Get( Game.ActiveScene );
		if ( sim is null ) return;
		var key = new global::Halo2.Combat.ProjectileKey( shooter, tick, index );
		for ( var i = 0; i < sim.Active.Count; i++ ) {
			var p = sim.Active[i];
			if ( !p.Dead && p.Launch.Key == key ) {
				ApplyH2ProjectileTeleport( p, position, velocity );
				break;
			}
		}
	}

	static void ApplyCeProjectileTeleport( global::Halo.Combat.Projectile p, Vector3 position, Vector3 velocity ) {
		p.Position = position;
		p.PreviousPosition = position;
		p.Velocity = velocity;
		if ( velocity.LengthSquared > 1f ) {
			p.Orientation = Rotation.LookAt( velocity.Normal );
			p.PreviousOrientation = p.Orientation;
		}
	}

	static void ApplyH2ProjectileTeleport( global::Halo2.Combat.Projectile p, Vector3 position, Vector3 velocity ) {
		p.Position = position;
		p.PreviousPosition = position;
		p.Velocity = velocity;
		if ( velocity.LengthSquared > 1f ) {
			p.Orientation = Rotation.LookAt( velocity.Normal );
			p.PreviousOrientation = p.Orientation;
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void BroadcastTeleportEffect( int gameId, string ident, Vector3 entryPos, Vector3 exitPos, bool isProjectile, GameObject subject = null ) {
		if ( gameId < 0 || gameId > (int)TeleporterGame.Gen3 || string.IsNullOrEmpty( ident ) ) return;

		if ( GetTeleporterSound( ident ) is { } sound ) {
			var entryHandle = Sound.Play( sound, entryPos );
			var exitHandle = Sound.Play( sound, exitPos );
			if ( isProjectile ) {
				if ( entryHandle is not null ) entryHandle.Volume *= 0.6f;
				if ( exitHandle is not null ) exitHandle.Volume *= 0.6f;
			}
		}

		SpawnTeleporterVisual( (TeleporterGame)gameId, ident, entryPos, isProjectile, null );
		SpawnTeleporterVisual( (TeleporterGame)gameId, ident, exitPos, isProjectile, subject );
	}

	static SoundEvent GetTeleporterSound( string ident ) {
		if ( CachedSounds.TryGetValue( ident, out var cached ) ) return cached;

		var path = SoundPath( ident );
		var sound = Sandbox.Mounting.Directory.Get( ident )?.GetByPath( path ) is not null ? GameResource.Load<SoundEvent>( path ) : null;
		CachedSounds[ident] = sound;
		return sound;
	}

	static void SpawnTeleporterVisual( TeleporterGame game, string ident, Vector3 position, bool isProjectile, GameObject subject ) {
		GameObject spawned = null;
		switch ( game ) {
			case TeleporterGame.Halo1:
				spawned = global::Halo.Combat.HaloEffects.SpawnEffect( Halo1EffectTag, position, Vector3.Up );
				break;
			case TeleporterGame.Halo2:
				spawned = global::Halo2.Combat.HaloEffects.SpawnEffect( Halo2EffectTag, position, Vector3.Up );
				break;
			case TeleporterGame.Gen3:
				spawned = SpawnGen3TeleporterEffect( ident, position, subject );
				break;
		}

		if ( spawned.IsValid() ) return;

		// Clean fallback flash light when a game's teleport effect prefab isn't mounted.
		var scene = Game.ActiveScene;
		if ( scene is null ) return;

		var go = new GameObject( true, "teleporter_flash" ) {
			NetworkMode = NetworkMode.Never,
			WorldPosition = position,
		};
		go.Tags.Add( LocalObjects.Tag );
		var light = go.AddComponent<PointLight>();
		light.Radius = isProjectile ? 96f : 192f;
		light.LightColor = new Color( 0.45f, 0.85f, 1.0f ) * (isProjectile ? 2.5f : 5.0f);
		light.Shadows = false;
		go.AddComponent<global::Halo.Combat.TimedDestroy>().Seconds = isProjectile ? 0.12f : 0.22f;
	}

	static GameObject SpawnGen3TeleporterEffect( string ident, Vector3 position, GameObject subject ) {
		if ( !CachedEffects.TryGetValue( ident, out var prefab ) ) {
			var path = Gen3EffectPrefabPath( ident );
			prefab = Sandbox.Mounting.Directory.Get( ident )?.GetByPath( path ) is not null ? PrefabFile.Load( path ) : null;
			CachedEffects[ident] = prefab;
		}
		if ( prefab is null || !prefab.IsValid ) return null;

		var go = GameObject.Clone( prefab, new Transform( position, Rotation.Identity ), null, false );
		if ( !go.IsValid() ) return null;
		go.NetworkMode = NetworkMode.Never;
		go.Tags.Add( LocalObjects.Tag );
		go.Tags.Add( Sandbox.Mounting.Blam.Gen3.Gen3ParticleEffects.MuteSoundsTag );
		if ( subject.IsValid() && subject.Components.Get<PlayerController>() is { } owner )
			Sandbox.Mounting.Blam.Gen3.Gen3ParticleEffects.SetOwner( go, owner );
		go.Enabled = true;
		return go;
	}
}
