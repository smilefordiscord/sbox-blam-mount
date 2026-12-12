using System;
using Halo.Combat;
using Halo.Data;

namespace HaloWeapons;

// A player's Halo grenades, thrown from any Halo weapon. Added the first time they hold one, with Halo's multiplayer two frags.
public sealed class HaloGrenades : Component {
	public const int Maximum = 4;

	// Off by default: the mount's weapons don't throw grenades until enabled with halo_grenades 1.
	[ConVar( "halo_grenades", ConVarFlags.Replicated | ConVarFlags.Saved, Help = "Throwing Halo grenades from Halo weapons (middle mouse): 0 off, 1 on." )]
	public static bool Throwable { get; set; } = false;

	[Sync] public int Frags { get; set; } = 2;
	[Sync] public int Plasmas { get; set; }
	[Sync] public int Spikes { get; set; }
	[Sync] public int Firebombs { get; set; }
	public int Halo3Selection { get; set; }

	public bool CanAddHalo3( int type ) => Throwable && type switch {
		0 => Frags < 2, 1 => Plasmas < 2, 2 => Spikes < 2, 3 => Firebombs < 2, _ => false
	};

	[Rpc.Owner( NetFlags.HostOnly )]
	public void AddHalo3( int type ) {
		if ( !CanAddHalo3( type ) ) return;
		switch ( type ) {
			case 0: Frags++; break;
			case 1: Plasmas++; break;
			case 2: Spikes++; break;
			case 3: Firebombs++; break;
		}
	}

	public static HaloGrenades For( PlayerController player ) {
		if ( player is null ) return null;
		var grenades = player.GetComponent<HaloGrenades>();
		if ( grenades is not null || player.IsProxy ) return grenades;
		return player.AddComponent<HaloGrenades>();
	}

	public void Set( int frags, int plasmas ) {
		Frags = Math.Clamp( frags, 0, Maximum );
		Plasmas = Math.Clamp( plasmas, 0, Maximum );
	}

	public bool Add( int frags, int plasmas ) {
		var nextFrags = Math.Clamp( Frags + frags, 0, Maximum );
		var nextPlasmas = Math.Clamp( Plasmas + plasmas, 0, Maximum );
		if ( nextFrags == Frags && nextPlasmas == Plasmas ) return false;
		Frags = nextFrags;
		Plasmas = nextPlasmas;
		return true;
	}
}
