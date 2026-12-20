using System.Reflection;
using System.Runtime.Loader;
using Blam.Halo3;
using Blam.Tests.Support;
using Halo2.Combat;
using HaloShared;
using HaloWeapons;
using Sandbox.Mounting.Blam.Halo3;

// The mount leaves s&box assemblies in the engine directory.
var managed = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
	.Single( x => x.Key == "ManagedDirectory" ).Value;
AssemblyLoadContext.Default.Resolving += (context, name) => {
	var file = Path.Combine( managed, name.Name + ".dll" );
	return File.Exists( file ) ? context.LoadFromAssemblyPath( file ) : null;
};

CheckMaps( args.FirstOrDefault() ?? "halo3" );

// Install the resolver before the JIT encounters any engine types.
[System.Runtime.CompilerServices.MethodImpl( System.Runtime.CompilerServices.MethodImplOptions.NoInlining )]
static void CheckMaps( string ident )
{
	var maps = 0;
	var profile = ident switch { "halo3" => Gen3Profile.Halo3, "halo3odst" => Gen3Profile.Halo3Odst, "haloreach" => Gen3Profile.HaloReach, _ => throw new ArgumentException( $"No sandbox profile for {ident}." ) };
	using var store = new ResourceStore();
	foreach ( var file in Directory.EnumerateFiles( Mcc.Directory is { } mcc ? Path.Combine( mcc, profile.GameFolder, "maps" ) : throw new Exception( "Set BLAM_MCC_DIR to the MCC install." ), "*.map" ) )
	{
		if ( !profile.MapFile( file ) ) continue;
		using var map = CacheFile.Open( file, profile.Game, store );
		if ( !map.HasTags || !profile.SandboxSource( map ) ) continue;
		var views = new FirstPersonViews( profile.Ident, profile.Weapons );
		views.Collect( map );
		var data = new Halo3CombatData( views, profile.Ident );
		data.Collect( map );
		foreach ( var entry in profile.Weapons ) Check( map.Name, data, entry.Tag );
		Console.WriteLine( $"{map.Name}: {profile.Weapons.Length} weapons passed" );
		maps++;
	}
	if ( maps == 0 ) throw new Exception( $"No {profile.Title} sandbox source maps found." );
}

static void Check( string map, Halo3CombatData data, string path )
{
	void Require( bool ok, string action )
	{
		if ( !ok ) throw new InvalidOperationException( $"{map} / {path} / {action}" );
	}

	var tag = data.Weapon( path );
	Require( tag is not null, "missing tag" );
	var mag = tag.Magazine( 0 );
	var capacity = mag?.RoundsLoadedMaximum ?? 0;
	var reserve = Math.Max( 0, (mag?.RoundsTotalInitial ?? 0) - capacity );
	var sim = new CombatSim { Data = data };
	var s = CombatState.Empty;
	var events = new Events();
	var tick = 0;
	void Run( int count, ushort buttons = 0 )
	{
		for ( var i = 0; i < count; i++ )
			sim.Tick( ref s, buttons, new CombatEnvironment { CommandTick = ++tick, MeleeEta = -1 }, events );
	}
	void Reset()
	{
		s = CombatState.Empty;
		s.Slot0 = WeaponSlotState.For( path, capacity, reserve, 0 );
		events = new();
		Run( 60 );
	}

	Reset();
	if ( tag.MeleeOnly )
	{
		Run( 1, HaloButtons.Fire );
		Require( s.Melee == MeleeAnimation.Lunge && s.MeleeDamageTick > 0, "unaimed lunge" );
		Run( 80 );
		Require( events.Hits == 1, "lunge hit" );
	}
	else
	{
		foreach ( var barrel in tag.Barrels )
		{
			Require( data.Projectile( barrel.Projectile ) is not null, "projectile" );
			var firingDamage = barrel.FiringEffects?.FirstOrDefault()?.FiringDamage;
			if ( firingDamage is not null && firingDamage.EndsWith( ".drdf", StringComparison.OrdinalIgnoreCase )
				&& !firingDamage.Contains( "turret", StringComparison.OrdinalIgnoreCase )
				&& data.CameraResponse( firingDamage ) is { TemporaryCameraImpulseDuration: > 0 } response )
			{
				Require( response.TemporaryCameraImpulseFadeFunction == "very early"
					&& Halo3Game.FadeFunction( response.TemporaryCameraImpulseFadeFunction, 0.5f ) < 0.1f,
					$"firing impulse fade ({firingDamage}: {response.TemporaryCameraImpulseFadeFunction})" );
			}
		}
		Run( 1, HaloButtons.Zoom );
		var canZoom = tag.MagnificationLevels > 0 || (!tag.HasFlag( "forces no binoculars" ) && (data.Player?.BinocularsZoomCount ?? 0) > 0);
		Require( (s.ZoomLevel >= 0) == canZoom, "zoom" );
		Run( 4 );
		Run( 30, HaloButtons.Fire );
		Run( 60 );
		Require( events.Primary + events.Secondary > 0, "no shots" );
		if ( tag.Trigger( 0 ).Behavior is "latch" or "latch-zoom" )
			Require( events.Primary + events.Secondary == Math.Max( 1, tag.Barrel( 0 ).ShotsPerFireMinimum ), "burst length" );
		if ( capacity > 0 && s.Slot0.Reserve > 0 )
		{
			var total = s.Slot0.Loaded + s.Slot0.Reserve;
			Run( 1, HaloButtons.Reload );
			Run( 200 );
			Require( s.Slot0.Loaded == Math.Min( total, capacity ) && s.Slot0.Loaded + s.Slot0.Reserve == total, "reload" );
		}
		if ( tag.Trigger( 0 ).Behavior == "spew-charge" )
		{
			Require( events.Secondary == 0 && s.Slot0.Age == 0, "early release" );
			for ( int k = 1; k <= 5; k++ )
			{
				Run( 84, HaloButtons.Fire );
				Require( s.Slot0.Overheated, "beam cooldown" );
				Run( 90 );
				Require( events.Secondary == 5 * k && Math.Abs( s.Slot0.Age - 0.2f * k ) < 0.0001f, "laser discharge" );
			}
			Run( 90, HaloButtons.Fire );
			Require( events.Secondary == 25, "empty laser" );
		}
		if ( tag.WeaponType == "plasma pistol" )
		{
			Require( events.Secondary == 1 && s.Slot0.Age > 0.15f, "held charge" );
			Reset();
			Run( 1, HaloButtons.Fire );
			Run( 20 );
			Require( events.Primary == 1 && events.Secondary == 0, "tap" );
		}
	}

	if ( !tag.HasFlag( "support weapon" ) )
	{
		Reset();
		Run( 1, HaloButtons.Melee );
		Require( s.Meleeing && s.MeleeDamageTick > 0, "strike keyframe" );
		Run( 1, HaloButtons.Reload );
		Run( 70 );
		Require( events.Hits == 1, "reload interrupted melee" );
	}
	Reset();
	s.Frags = s.Plasmas = s.Spikes = s.Firebombs = 1;
	for ( int k = 0; k < 4; k++ )
	{
		Run( 1, HaloButtons.Grenade );
		Run( 100 );
	}
	Require( events.Grenades.SequenceEqual( new[] { 0, 1, 2, 3 } ), "grenade selection or release" );
	if ( !tag.CanDualWield ) return;
	Reset();
	s.Slot1 = WeaponSlotState.For( path, capacity, reserve, 0 );
	s.DesiredLeft = 1;
	Run( 100 );
	Run( 36, CombatButtons.Fire | CombatButtons.FireLeft );
	Run( 60 );
	Require( events.Primary + events.Secondary > 0 && events.Left > 0, "dual fire" );
	Run( 1, CombatButtons.Reload );
	Run( 150 );
	Require( s.Slot0.Loaded == capacity && s.Slot1.Loaded == capacity, "dual reload" );
}

sealed class Events : ICombatEvents
{
	public int Primary, Secondary, Left, Hits;
	public List<int> Grenades = new();

	public void Fired( Hand hand, int slot, int barrel, int shotCount, float error, float dual, float recoil )
	{
		if ( hand == Hand.Left ) Left++;
		else if ( barrel == 0 ) Primary++;
		else Secondary++;
	}

	public void MeleeStruck( MeleeAnimation animation ) => Hits++;
	public void GrenadeReleased( int type ) => Grenades.Add( type );
	public void DryFired( Hand hand, int slot, int barrel ) { }
	public void Overheated( Hand hand, int slot, bool superRecoil ) { }
	public void ReloadStarted( Hand hand, int slot, MagazineState state, bool empty ) { }
	public void ReloadEnded( Hand hand, bool full ) { }
	public void Chambered( Hand hand, int slot ) { }
	public void Readied( Hand hand, string weapon ) { }
	public void PutAway( Hand hand, string weapon ) { }
	public void LeftDropped( int slot, WeaponSlotState weapon ) { }
	public void MeleeStarted( MeleeAnimation animation, int strike ) { }
	public void ThrowStarted( int type ) { }
	public void GrenadeToHand( int type ) { }
	public void ThrowEnded() { }
	public void Swap() { }
	public void DualPickup() { }
}
