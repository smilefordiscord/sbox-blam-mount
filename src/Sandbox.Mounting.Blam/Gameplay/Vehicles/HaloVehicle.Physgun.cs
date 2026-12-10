using System;
using System.Reflection;
using Halo;

namespace HaloWeapons;

// Sandbox's physgun: while one holds the vehicle its hull is a dynamic body the physgun moves and Halo's physics waits. Let go, Halo's
// physics carries on from there with the throw's velocity; frozen (the physgun's right click) it stays put until unfrozen.
public sealed partial class HaloVehicle {
	bool _physgunHeld;

	// Frozen in place by a physgun: Halo's physics waits until it's unfrozen.
	[Sync( SyncFlags.FromHost )] public bool Frozen { get; set; }

	// Host, each frame: true while Halo's physics should wait.
	bool UpdatePhysgun() {
		var body = GetComponent<Rigidbody>();
		if ( !body.IsValid() ) return false;

		if ( PhysgunHolds( Scene, GameObject ) ) {
			_physgunHeld = true;
			Frozen = false;
			Follow();
			return true;
		}

		// Let go: frozen if the physgun turned its body static, else thrown.
		if ( _physgunHeld ) {
			_physgunHeld = false;
			if ( !body.MotionEnabled ) {
				Frozen = true;
				return true;
			}
			Release( body );
			return false;
		}

		// The physgun's unfreeze makes the body dynamic again.
		if ( Frozen ) {
			if ( !body.MotionEnabled ) return true;
			Frozen = false;
			Release( body );
		}
		return false;
	}

	// Halo's physics picks up wherever the body is, still.
	void Follow() {
		_previous = _current = WorldTransform;
		if ( _sim is null ) return;
		var rotation = WorldRotation;
		_sim.Body.SetOrigin( WorldPosition / HaloUnits.WorldScale, rotation.Forward, rotation.Up );
		_sim.Body.Velocity = Vector3.Zero;
		_sim.Body.AngularVelocity = Vector3.Zero;
	}

	// Back to Halo's physics with the body's velocity, the hull keyframed again.
	void Release( Rigidbody body ) {
		var velocity = body.Velocity;
		var angular = body.AngularVelocity;
		body.MotionEnabled = false;
		Follow();
		if ( _sim is null ) return;
		_sim.Body.Velocity = velocity / (HaloUnits.WorldScale * HaloUnits.TicksPerSecond);
		_sim.Body.AngularVelocity = angular / HaloUnits.TicksPerSecond;
		_sim.Body.AtRest = false;
	}

	static readonly Dictionary<Type, MethodInfo> GrabTests = new();

	// Sandbox's Physgun is a game type the mount can't reference, so each player's held one is asked by name: IsGrabbing( root ).
	static bool PhysgunHolds( Scene scene, GameObject root ) {
		foreach ( var player in scene.GetAllComponents<PlayerController>() ) {
			foreach ( var weapon in player.GameObject.GetComponentsInChildren<BaseCombatWeapon>() ) {
				var type = weapon.GetType();
				if ( type.Name != "Physgun" ) continue;
				if ( !GrabTests.TryGetValue( type, out var test ) )
					GrabTests[type] = test = type.GetMethod( "IsGrabbing", BindingFlags.Instance | BindingFlags.Public, [typeof( GameObject )] );
				if ( test?.Invoke( weapon, [root] ) is true ) return true;
			}
		}
		return false;
	}
}
