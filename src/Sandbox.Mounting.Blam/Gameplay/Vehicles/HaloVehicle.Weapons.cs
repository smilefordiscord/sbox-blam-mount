using System;
using Halo;
using Halo.Combat;
using Halo.Data;
using Halo.Vehicles;

using HaloShared;

namespace HaloWeapons;

// The vehicle's own weapon (the Warthog's chaingun, the Ghost's and Banshee's bolts, the Scorpion's cannon), fired by whoever
// sits in its gunner seat. The host runs the gun in Halo's combat step (CombatSim's gun: rate of fire ramp, heat, chambering)
// from the gunner's attack keys, fires Halo projectiles from the trigger markers toward what the gunner's view is over,
// and every other machine fires the same projectiles from the same seed.
public sealed partial class HaloVehicle {
	// The vehicle gun's HUD state synced from the host, for HaloWeaponHud's overheat and chambering/reload indicators.
	[Sync( SyncFlags.FromHost )] public float GunHeat { get; set; }
	[Sync( SyncFlags.FromHost )] public bool GunOverheated { get; set; }
	[Sync( SyncFlags.FromHost )] public bool GunReloading { get; set; }

	CombatState _gun = CombatState.Empty;
	readonly CombatSim _gunSim = new() { Data = GameCombatData.Instance };
	GunEvents _gunEvents;
	ushort _gunButtons;
	Vector3 _gunLook;
	PlayerController _gunner;
	readonly FiringEffectCycle[] _gunEffects = { new(), new() };

	// The gunner seat's occupant, who fires the vehicle's weapon.
	public PlayerController Gunner {
		get {
			var seat = Definition?.GunnerSeat ?? -1;
			return seat >= 0 && seat < _seats.Count && _seats[seat].IsValid() ? _seats[seat].GetOccupant() : null;
		}
	}

	static ushort _testGun;
	static RealTimeUntil _testGunFor;

	// Holds the gunner's triggers (CombatButtons bits, fire and secondary fire) as if pressed, for testing without a keyboard; the mount's halo_hold does it for hand-held weapons.
	[ConCmd( "halo_gun_hold" )]
	public static void TestGun( int buttons, float seconds ) {
		_testGun = (ushort)(buttons & (CombatButtons.Fire | CombatButtons.SecondaryFire));
		_testGunFor = seconds;
	}

	// Host, from ReadControls: the gunner's triggers and look.
	void ControlGun( PlayerController player, Connection input ) {
		var buttons = _testGunFor > 0 ? _testGun : (ushort)0;
		if ( input.Down( "attack1" ) ) buttons |= CombatButtons.Fire;
		if ( input.Down( "attack2" ) ) buttons |= CombatButtons.SecondaryFire;
		_gunButtons = buttons;
		_gunLook = player.EyeTransform.Forward;
		GunAimDirection = _gunLook;
	}

	// Host, each Halo tick.
	void TickGun() {
		var def = Definition;
		if ( def?.Weapon is null ) return;

		_gunner = Gunner;
		_gunEvents ??= new GunEvents( this );
		var environment = new CombatEnvironment { InVehicle = true, SeatAllowsWeapons = false, Gun = def.WeaponPath, GunBusy = _gunner is null };
		_gunSim.Tick( ref _gun, _gunner is null || !Gunned && !Driven ? (ushort)0 : _gunButtons, environment, _gunEvents );
		GunHeat = _gun.Gun.Heat;
		GunOverheated = _gun.Gun.Overheated;
		GunReloading = _gun.Gun.Chamber > 0;
	}

	static string TriggerMarker( VehicleDefinition def, int trigger ) =>
		trigger == 1 && def.MarkerCount( "secondary trigger" ) > 0 ? "secondary trigger" : "primary trigger";

	// With "projectiles use weapon origin", every trigger marker fires at once, as on the Ghost's twin guns. Otherwise only the first.
	int GunBarrels( int trigger ) {
		var tag = Definition?.Weapon?.Triggers.ElementAtOrDefault( trigger );
		if ( tag is null || !tag.HasFlag( "projectiles use weapon origin" ) ) return 1;
		return Math.Max( 1, Definition.MarkerCount( TriggerMarker( Definition, trigger ) ) );
	}

	// A marker of the posed model in the world.
	Transform MarkerWorld( string name, int instance = 0 ) {
		var def = Definition;
		var marker = def?.Marker( name, instance );
		var root = WorldTransform;
		if ( marker is null ) return root;
		return root.ToWorld( VehicleDefinition.MarkerTransform( marker, CurrentPose ) );
	}

	// What the gunner's crosshair is over: along their look from the seat's camera, offset by its camera track as the following camera is.
	Vector3 GunAimPoint( HaloSeat seat, Vector3 look ) {
		var start = CameraPoint( seat );
		if ( seat.Tag?.HasFlag( "third person camera" ) ?? false ) {
			var heading = Rotation.FromYaw( MathF.Atan2( look.y, look.x ).RadianToDegree() );
			var track = CameraTracks.Splut( CameraTracks.ForSeat( seat.Tag ), MathF.Asin( Math.Clamp( look.z, -1, 1 ) ) );
			var offset = heading * (HaloUnits.ToInches( 1 ) * track);
			start += offset - look * Vector3.Dot( offset, look );
		}

		var trace = Scene.Trace.Ray( start, start + look * HaloUnits.ToInches( 1000 ) ).IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "trigger", "projectile", "debris", "ragdoll", "viewmodel" );
		if ( seat.GetOccupant() is { } rider ) trace = trace.IgnoreGameObjectHierarchy( rider.GameObject );
		var hit = trace.Run();
		return hit.Hit ? hit.HitPosition : hit.EndPosition;
	}

	// Converges on the crosshair's point, falling back to the look when that's over 60 degrees off it from the muzzle.
	Vector3 GunAim( Vector3 look, Vector3 origin ) {
		var seatIndex = Definition?.GunnerSeat ?? -1;
		if ( seatIndex < 0 || seatIndex >= _seats.Count ) return look;
		var point = GunAimPoint( _seats[seatIndex], look );
		if ( point.Distance( origin ) <= HaloUnits.ToInches( 1 ) ) return look;
		var toPoint = (point - origin).Normal;
		return Vector3.Dot( toPoint, look ) > 0.5f ? toPoint : look;
	}

	int GunShooter => Math.Abs( GameObject.Id.GetHashCode() ) % 4096;

	void GunFired( int index, int shotCount, float error ) {
		var def = Definition;
		var trigger = def?.Weapon?.Triggers.ElementAtOrDefault( index );
		if ( trigger is null ) return;

		var gunnerId = _gunner?.GameObject.Id ?? Guid.Empty;
		var tick = (int)HaloTick.Count;
		for ( var barrel = 0; barrel < GunBarrels( index ); barrel++ ) {
			var origin = MarkerWorld( TriggerMarker( def, index ), barrel ).Position;
			var aim = GunAim( _gunLook.LengthSquared > 0.5f ? _gunLook : WorldRotation.Forward, origin );
			var seed = CombatSim.ShotSeed( tick, GunShooter, index ) + barrel * 7919;
			FireGunShot( index, barrel, origin, aim, SimVelocity, seed, error, gunnerId, tick, true );
			BroadcastGunShot( index, barrel, origin, aim, SimVelocity, seed, error, gunnerId, tick );
		}
	}

	[Rpc.Broadcast( NetFlags.Unreliable )]
	void BroadcastGunShot( int index, int barrel, Vector3 origin, Vector3 aim, Vector3 inherit, int seed, float error, Guid gunner, int tick ) {
		if ( Rpc.Caller is not { IsHost: true } || Networking.IsHost ) return;
		FireGunShot( index, barrel, origin, aim, inherit, seed, error, gunner, tick, false );
	}

	void FireGunShot( int index, int barrel, Vector3 origin, Vector3 aim, Vector3 inherit, int seed, float error, Guid gunner, int tick, bool authority ) {
		var def = Definition;
		var weapon = def?.Weapon;
		var trigger = weapon?.Triggers.ElementAtOrDefault( index );
		if ( trigger is null ) return;

		var key = ProjectileKey.Gun( GunShooter, tick, index ).Nth( barrel * Math.Max( 1, trigger.ProjectilesPerShot ) );
		var sim = ProjectileSimulation.Get( Scene );
		foreach ( var launch in ShotLaunches.Build( weapon, trigger, origin, aim.Normal, seed, Math.Clamp( error, 0, 1 ), inherit, Guid.Empty, gunner, def.WeaponPath, key ) ) {
			var l = launch;
			l.Vehicle = GameObject.Id;
			sim?.Spawn( l, authority );
		}

		if ( barrel != 0 ) return;
		AnimateGunShot( index );
		var effect = _gunEffects[Math.Clamp( index, 0, 1 )].Next( trigger );
		if ( effect is null ) return;

		// The gunner's own fire plays unspatialized, as MCC plays your own weapon's.
		var own = gunner != Guid.Empty && PlayerController.FindLocalPlayer()?.Controller?.GameObject.Id == gunner;
		var played = HaloEffects.PlayObject( effect, origin, aim, source: (GameObject.Id, "gun"), own: own );

		// Halo's firing effect rides on the gun, so its sounds move with the vehicle; left in place, a moving vehicle's next shot counted as farther than the last and lost its one weapon fire channel.
		if ( played.IsValid() ) CarryOnGun( played, TriggerMarker( def, index ) );
	}

	// Halo plays a gun's effect with each location on the gun marker it names (flash down the barrel, casings out the ejection port), riding the trigger marker's bone as the gun aims.
	void CarryOnGun( GameObject effect, string trigger ) {
		var def = Definition;
		var node = def?.Marker( trigger )?.Node ?? -1;
		effect.SetParent( node >= 0 && node < _bones.Length && _bones[node] is { } bone && bone.IsValid() ? bone : GameObject, true );
		effect.Transform.ClearInterpolation();
		if ( def is null ) return;
		foreach ( var location in effect.Children ) {
			if ( !location.Tags.Has( "halo_effect_location" ) || def.MarkerCount( location.Name ) == 0 ) continue;
			var at = PosedMarker( location.Name );
			location.WorldPosition = at.Position;
			location.WorldRotation = at.Rotation;
			location.Transform.ClearInterpolation();
		}
	}

	// The unit the vehicle gun's autoaim is fully on (level 1), which turns Halo's gunner reticle red.
	public IHaloUnit GunAimTarget( CameraComponent camera ) {
		var weapon = Definition?.Weapon;
		if ( weapon is null || !camera.IsValid() ) return null;
		var target = AutoAim.FindTarget( Scene, this, weapon, false, 1f, camera.WorldPosition, camera.WorldRotation.Forward, out _, out var level );
		return level >= 1 ? target : null;
	}

	// Halo's own weapon HUD draws the gunner's reticle (HaloWeaponHud); this plain one only stands in when the mount's HUD data can't be read.
	void DrawGunHud() {
		var local = PlayerController.FindLocalPlayer();
		if ( local is null || Gunner != local.Controller || Definition?.Weapon is null ) return;
		Halo.UI.HaloWeaponHud.Ensure( Scene );
		if ( Halo.UI.HaloWeaponHud.DrawsCrosshair ) return;
		var camera = Scene.Camera;
		if ( !camera.IsValid() || camera.RenderExcludeTags.Has( "ui" ) ) return;

		var center = new Vector2( Screen.Width, Screen.Height ) * 0.5f;
		var color = new Color( 0.45f, 0.75f, 1f, 0.9f );
		using var hud = camera.BeginHud();
		hud.Stroke = Stroke.Solid( color, 2 );
		hud.Circle( center, new Vector2( 28, 28 ) );
		hud.Fill = Fill.Solid( color );
		hud.Circle( center, new Vector2( 3, 3 ) );
	}

	// The combat step's events for the gun; only its shots matter here.
	sealed class GunEvents( HaloVehicle vehicle ) : ICombatEvents {
		public void GunFired( int trigger, int shotCount, float error ) => vehicle.GunFired( trigger, shotCount, error );
		public void Fired( int slot, int trigger, int shotCount, float error ) { }
		public void DryFired( int slot, int trigger ) { }
		public void Overheated( bool superRecoil ) { }
		public void ReloadStarted( int slot, bool inHand, bool empty, bool firstShell ) { }
		public void ReloadEnded( bool full ) { }
		public void Chambered( int slot, bool inHand ) { }
		public void Readied( string weapon ) { }
		public void MeleeStarted() { }
		public void MeleeStruck() { }
		public void ThrowStarted( int type ) { }
		public void GrenadeToHand( int type ) { }
		public void GrenadeReleased( int type ) { }
		public void ThrowEnded() { }
		public void DropObjective() { }
		public void Action() { }
		public void Swap() { }
		public void FlashlightRefused() { }
	}
}
