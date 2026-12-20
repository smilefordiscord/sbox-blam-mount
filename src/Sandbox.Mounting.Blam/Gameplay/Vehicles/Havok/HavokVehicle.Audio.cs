using Blam.Vehicles;
using HaloShared;
using Halo2Sounds = Halo2.Combat.HaloSounds;

namespace HaloWeapons;

// Vehicle sounds as Halo 2 and Halo 3 play them (docs/halo3/vehicles/audio.md, docs/halo2/vehicles/audio.md).
// Each looping sound attachment plays while its primary scale function is active, at the function's value; the gear shift and suspension sounds are one-shots.
public sealed partial class HavokVehicle
{
	sealed record VehicleLoop( HavokVehicleAttachmentDefinition Attachment, LoopingSoundPlayer Player );

	readonly List<VehicleLoop> _loops = new();
	readonly List<SoundHandle> _oneShots = new();
	int _lastGear = -1;
	bool _loopsBuilt;

	void InitAudio()
	{
		CleanupAudio();
		InitFunctions();
	}

	// Built on the first update, and again after the vehicle is disabled and enabled.
	void BuildLoops( HavokVehicleDefinition def )
	{
		_loopsBuilt = true;
		foreach ( var attachment in def.Attachments )
		{
			if ( attachment.Kind != "lsnd" || string.IsNullOrEmpty( attachment.TagPath ) ) continue;
			var player = !IsGen3 ? Halo2Sounds.CreateLoop( attachment.TagPath, this ) : Halo3SoundPlayer.CreateLoop( GameIdent, attachment.TagPath, this );
			if ( player is not null ) _loops.Add( new VehicleLoop( attachment, player ) );
		}
	}

	void PlayVehicleSound( string tag, Vector3 position, float scale )
	{
		if ( string.IsNullOrEmpty( tag ) ) return;
		var handle = !IsGen3
			? Halo2Sounds.Play( tag, position, source: this, scale: scale )
			: Halo3SoundPlayer.Play( GameIdent, tag, position, source: this, scale: scale );
		if ( handle is not null ) _oneShots.Add( handle );
	}

	void UpdateAudio()
	{
		if ( Application.IsHeadless || Definition is not { } def ) return;
		if ( !_loopsBuilt ) BuildLoops( def );
		TickAudioInputs( Time.Delta );

		// The secondary scale isn't read for sounds.
		foreach ( var loop in _loops )
		{
			var (value, active) = FunctionValue( loop.Attachment.PrimaryScale );
			loop.Player.Active = active;
			loop.Player.Scale = value;
			loop.Player.Position = MarkerWorld( loop.Attachment.MarkerName ).Position;
			loop.Player.Velocity = SimVelocity;
		}

		for ( var i = _oneShots.Count - 1; i >= 0; i-- )
		{
			var sound = _oneShots[i];
			if ( !sound.IsValid || sound.IsStopped || sound.Finished ) _oneShots.RemoveAt( i );
			else sound.Position = WorldPosition;
		}

		// The tick the gear changes, at scale 1 from the object's origin.
		if ( _lastGear >= 0 && Gear >= 0 && Gear != _lastGear )
			PlayVehicleSound( (def.Jeep?.Engine ?? def.Tank?.Engine ?? def.Chopper?.Engine)?.GearShiftSoundPath, WorldPosition, 1 );
		_lastGear = Gear;
	}

	// The simulation's suspension sound, which both games play once a vehicle update for the wheel whose suspension rose most, at the object's origin.
	void TickSuspensionSound()
	{
		var scale = _sim?.TakeSuspensionSound() ?? 0;
		if ( scale > 0 ) PlaySuspensionSound( scale );
	}

	[Rpc.Broadcast( NetFlags.Unreliable | NetFlags.HostOnly )]
	void PlaySuspensionSound( float scale )
	{
		if ( Application.IsHeadless || Definition is not { } def ) return;
		PlayVehicleSound( def.SuspensionSoundPath, WorldPosition, scale );
	}

	void CleanupAudio()
	{
		foreach ( var loop in _loops ) loop.Player.Release( fade: false, playEnd: false );
		_loops.Clear();
		_loopsBuilt = false;
		foreach ( var sound in _oneShots ) sound.Stop( 0 );
		_oneShots.Clear();
		_lastGear = -1;
		_tickTime = 0;
		_lastRotation = null;
		_lastAim = null;
		CleanupImpacts();
		CleanupDamage();
	}
}
