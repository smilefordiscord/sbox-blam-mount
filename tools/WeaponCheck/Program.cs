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

// Usage: WeaponCheck [ident] [--table]. Every check runs for every weapon; --table prints each weapon's results over all maps.
var table = args.Contains( "--table" );
return CheckMaps( args.FirstOrDefault( a => !a.StartsWith( "--" ) ) ?? "halo3", table );

// Install the resolver before the JIT encounters any engine types.
[System.Runtime.CompilerServices.MethodImpl( System.Runtime.CompilerServices.MethodImplOptions.NoInlining )]
static int CheckMaps( string ident, bool table )
{
	var maps = 0;
	var results = new Dictionary<string, (int Passed, int Maps, SortedSet<string> Failures)>();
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
		var failed = new List<string>();
		foreach ( var entry in profile.Weapons )
		{
			var failures = Check( data, entry.Tag );
			var result = results.TryGetValue( entry.Tag, out var seen ) ? seen : (Passed: 0, Maps: 0, Failures: new SortedSet<string>());
			result.Failures.UnionWith( failures );
			results[entry.Tag] = (result.Passed + (failures.Count == 0 ? 1 : 0), result.Maps + 1, result.Failures);
			if ( failures.Count > 0 ) failed.Add( $"  {entry.Tag}: {string.Join( ", ", failures )}" );
		}
		Console.WriteLine( failed.Count == 0 ? $"{map.Name}: {profile.Weapons.Length} weapons passed"
			: $"{map.Name}: {profile.Weapons.Length - failed.Count} of {profile.Weapons.Length} weapons passed" );
		foreach ( var line in failed ) Console.WriteLine( line );
		maps++;
	}
	if ( maps == 0 ) throw new Exception( $"No {profile.Title} sandbox source maps found." );
	if ( table )
	{
		Console.WriteLine();
		Console.WriteLine( "| weapon | maps passed | result | failures |" );
		Console.WriteLine( "|---|---:|---|---|" );
		foreach ( var (weapon, (passed, count, failures)) in results )
			Console.WriteLine( $"| {weapon} | {passed}/{count} | {(passed == count ? "pass" : "FAIL")} | {string.Join( ", ", failures )} |" );
	}
	return results.Values.All( r => r.Passed == r.Maps ) ? 0 : 1;
}

// Runs every check on one weapon, so one failure doesn't hide the others; returns the failed actions.
static List<string> Check( Halo3CombatData data, string path )
{
	var failures = new List<string>();
	var tag = data.Weapon( path );
	if ( tag is null ) return ["missing tag"];
	var mag = tag.Magazine( 0 );
	var capacity = mag?.RoundsLoadedMaximum ?? 0;
	var reserve = Math.Max( 0, (mag?.RoundsTotalInitial ?? 0) - capacity );
	var sim = new CombatSim { Data = data };
	var s = CombatState.Empty;
	var events = new Events();
	var tick = 0;
	// A failure names the action and the state it left, so one run says what went wrong.
	void Require( bool ok, string action )
	{
		if ( ok || failures.Any( f => f.StartsWith( action + " (" ) ) ) return;
		failures.Add( $"{action} (shots {events.Primary}+{events.Secondary}, hits {events.Hits}, loaded {s.Slot0.Loaded}, age {s.Slot0.Age:0.###}, heat {s.Slot0.Heat:0.###}{(s.Slot0.Overheated ? " overheated" : "")})" );
	}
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
		if ( tag.Trigger( 0 ).Behavior is "latch" or "latch-zoom" or "latch-tether" )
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
			// Each discharge is the beam barrel's burst and ages the battery by its rounds; an empty battery fires no more.
			// A beam without a battery (Reach's target designator) cools as its heat loss function says: with no airstrike under way, at once.
			var beam = tag.Barrel( 1 );
			var pulses = Math.Max( 1, beam.ShotsPerFireMinimum );
			var age = pulses * beam.AgeGeneratedPerRound;
			var discharges = age > 0 ? (int)MathF.Ceiling( 1 / age - 0.0001f ) : 2;
			Require( events.Secondary == 0 && s.Slot0.Age == 0, "early release" );
			for ( int k = 1; k <= discharges; k++ )
			{
				Run( 84, HaloButtons.Fire );
				Require( s.Slot0.Overheated || age <= 0, "beam cooldown" );
				Run( 90 );
				Require( events.Secondary == pulses * k && Math.Abs( s.Slot0.Age - MathF.Min( 1, age * k ) ) < 0.0001f, "laser discharge" );
			}
			if ( age > 0 )
			{
				Run( 90, HaloButtons.Fire );
				Require( events.Secondary == pulses * discharges, "empty laser" );
			}
		}
		if ( tag.WeaponType == "plasma pistol" )
		{
			Require( events.Secondary == 1 && s.Slot0.Age >= tag.Barrel( 1 ).AgeGeneratedPerRound - 0.0001f, "held charge" );
			Reset();
			Run( 1, HaloButtons.Fire );
			Run( 20 );
			Require( events.Primary == 1 && events.Secondary == 0, "tap" );
		}
		// Reach's bloom: a barrel with a firing penalty spreads the shots after its first.
		if ( tag.Barrel( 0 ).FiringPenalty( 0 ) > 0 )
		{
			Reset();
			Run( 1, HaloButtons.Fire );
			Run( 2 );
			Require( events.Primary == 1 && events.MaximumError == 0 && s.Slot0.Barrel0.Error > 0, "bloom" );
		}
		// Reach's plasma repeater: heat from a weapon function overheats it under held fire, and the vent cools it.
		if ( tag.Barrel( 0 ).HeatGeneratedPerRoundFunction is { Length: > 0 } )
		{
			Reset();
			Run( 300, HaloButtons.Fire );
			Require( events.Overheats > 0, "function heat" );
			Run( (int)MathF.Ceiling( MathF.Max( tag.HeatVentingTime, 1 ) * 30 ) + 30 );
			Require( !s.Slot0.Overheated, "vent" );
		}
		// Reach's plasma launcher: a full charge releases one shot per fire fraction.
		if ( tag.Trigger( 0 ).FireFractions is { Count: > 0 } fractions )
		{
			Reset();
			Run( (int)MathF.Ceiling( tag.Trigger( 0 ).ChargingTime * 30 ) + 2, HaloButtons.Fire );
			Run( 90 );
			Require( events.Primary == fractions.Count, "charged release" );
		}
	}

	// Reach keeps the melee damage in a block of its own.
	if ( tag.MeleeDamageParameters is [_, ..] )
		Require( tag.DamagePyramidDepth > 0 && data.Damage( tag.PlayerMeleeDamage ) is not null
			&& (tag.LungeMeleeDamage is null || data.Damage( tag.LungeMeleeDamage ) is not null), "melee damage" );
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
	for ( int k = 0; k < data.GrenadeTypes; k++ )
	{
		Run( 1, HaloButtons.Grenade );
		Run( 100 );
	}
	Require( events.Grenades.SequenceEqual( Enumerable.Range( 0, data.GrenadeTypes ) ), "grenade selection or release" );
	if ( !tag.CanDualWield ) return failures;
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
	return failures;
}

sealed class Events : ICombatEvents
{
	public int Primary, Secondary, Left, Hits, Overheats;
	public float MaximumError;
	public List<int> Grenades = new();

	public void Fired( Hand hand, int slot, int barrel, int shotCount, float error, float dual, float recoil )
	{
		MaximumError = MathF.Max( MaximumError, error );
		if ( hand == Hand.Left ) Left++;
		else if ( barrel == 0 ) Primary++;
		else Secondary++;
	}

	public void MeleeStruck( MeleeAnimation animation ) => Hits++;
	public void GrenadeReleased( int type ) => Grenades.Add( type );
	public void DryFired( Hand hand, int slot, int barrel ) { }
	public void Overheated( Hand hand, int slot, bool superRecoil ) => Overheats++;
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
