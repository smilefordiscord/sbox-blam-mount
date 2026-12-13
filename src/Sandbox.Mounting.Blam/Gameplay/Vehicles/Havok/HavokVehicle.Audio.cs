using Blam.Vehicles;
using HaloShared;
using Halo2Sounds = Halo2.Combat.HaloSounds;

namespace HaloWeapons;

public sealed partial class HavokVehicle
{
	sealed class VehicleLoop( HavokVehicleAttachmentDefinition attachment )
	{
		public readonly HavokVehicleAttachmentDefinition Attachment = attachment;
		public Halo3SoundPlayer.ActiveLoop Halo3;
		public SoundHandle Halo2;
		public string DirectEvent;
		public float Volume, Pitch, Scale;
		public TimeUntil Retry;

		public void Stop( Vector3 position, bool playEnd )
		{
			Halo3?.Stop( position, playEnd );
			Halo3 = null;
			Halo2?.Stop( playEnd ? 0.08f : 0 );
			Halo2 = null;
			Scale = 0;
		}
	}

	sealed class LoopTag
	{
		public Track[] Tracks { get; set; }
		public sealed class Track
		{
			public string[] Flags { get; set; }
			public float FadeInDuration { get; set; }
		}
	}

	static readonly SoundEvents DirectEvents = new();
	readonly List<VehicleLoop> _loops = new();
	readonly List<SoundHandle> _oneShots = new();
	int _lastGear = -1;
	float _lastCompression;
	TimeUntil _suspensionCooldown;

	void InitAudio()
	{
		if ( Application.IsHeadless ) return;
		foreach ( var attachment in Definition.Attachments )
		{
			if ( attachment.Kind != "lsnd" || string.IsNullOrEmpty( attachment.TagPath ) ) continue;
			var loop = new VehicleLoop( attachment );
			if ( GameIdent == "halo2" )
			{
				// HaloSounds defers cold starts without a fade, which would leave an unowned looping handle.
				var track = Halo2.Data.HaloDataStore.Tag<LoopTag>( attachment.TagPath )?.Tracks?.FirstOrDefault();
				if ( track is not { FadeInDuration: > 0 } || track.Flags?.Contains( "fade in at start" ) != true )
					loop.DirectEvent = Halo2.Combat.HaloResources.SoundPath( $"{HaloPaths.WithoutExtension( attachment.TagPath )}__track0" );
			}
			_loops.Add( loop );
		}
	}

	float LoopScale( string function )
	{
		var speed = Math.Clamp( WorldUnits.ToWorldUnits( SimVelocity.Length ) / 6f, 0, 1 );
		return function switch
		{
			"boost" or "audio_boost" or "boost_audio" => BoostFraction,
			"turret_audio" => Math.Clamp( _aimRate.Length / Math.Max( Definition.AimingVelocityMax, 0.1f ), 0, 1 ),
			"audio_treads" => Grounded ? speed : 0,
			"contrail_audio" => speed * SeatPower,
			"destroyed_audio" => 0,
			_ => SeatPower * Math.Clamp( 0.2f + 0.45f * EngineRpm + 0.25f * MathF.Abs( EnginePower ) + 0.1f * Hover + 0.15f * BoostFraction, 0, 1 )
		};
	}

	void UpdateLoop( VehicleLoop loop, float blend )
	{
		var attachment = loop.Attachment;
		loop.Scale = float.Lerp( loop.Scale, LoopScale( attachment.PrimaryScale ), blend );
		if ( loop.Scale < 0.005f )
		{
			if ( loop.Halo2 is not null || loop.Halo3 is not null ) loop.Stop( WorldPosition, true );
			return;
		}

		var at = MarkerWorld( attachment.MarkerName ).Position;
		if ( GameIdent == "halo3" )
		{
			if ( loop.Halo3?.IsActive != true && loop.Retry <= 0 )
			{
				loop.Retry = 0.15f;
				loop.Halo3 = Halo3SoundPlayer.StartLoop( attachment.TagPath, at, source: this );
			}
			// The Halo 3 player applies the tag's gain and pitch curves to every track.
			loop.Halo3?.Update( at, loop.Scale );
			return;
		}

		if ( loop.Halo2 is not { IsValid: true, Finished: false, IsStopped: false } )
		{
			if ( loop.Retry > 0 ) return;
			loop.Retry = 0.15f;
			if ( loop.DirectEvent is { } path )
			{
				if ( !DirectEvents.TryLoaded( path, out var sound ) )
				{
					_ = DirectEvents.Request( path );
					return;
				}
				loop.Halo2 = Sound.Play( sound, at );
			}
			else loop.Halo2 = Halo2Sounds.Play( attachment.TagPath, at, source: this );
			if ( loop.Halo2 is null ) return;
			loop.Volume = loop.Halo2.Volume;
			loop.Pitch = loop.Halo2.Pitch;
		}
		loop.Halo2.Position = at;
		loop.Halo2.Volume = loop.Volume * MathF.Sqrt( loop.Scale );
		loop.Halo2.Pitch = loop.Pitch * float.Lerp( 0.8f, 1.2f, loop.Scale );
	}

	void PlayVehicleSound( string tag, float scale )
	{
		if ( string.IsNullOrEmpty( tag ) ) return;
		var handle = GameIdent == "halo2"
			? Halo2Sounds.Play( tag, Center, source: this, scale: scale )
			: Halo3SoundPlayer.Play( tag, Center, source: this, scale: scale );
		if ( handle is not null ) _oneShots.Add( handle );
	}

	void UpdateAudio()
	{
		if ( Application.IsHeadless ) return;
		var blend = 1f - MathF.Exp( -Time.Delta * 10f );
		foreach ( var loop in _loops ) UpdateLoop( loop, blend );
		for ( var i = _oneShots.Count - 1; i >= 0; i-- )
		{
			var sound = _oneShots[i];
			if ( !sound.IsValid || sound.IsStopped || sound.Finished ) _oneShots.RemoveAt( i );
			else sound.Position = Center;
		}

		var def = Definition;
		if ( _lastGear >= 0 && Gear >= 0 && Gear != _lastGear && SeatPower > 0 )
			PlayVehicleSound( (def.Jeep?.Engine ?? def.Tank?.Engine ?? def.Chopper?.Engine)?.GearShiftSoundPath, EngineRpm );
		_lastGear = Gear;

		if ( string.IsNullOrEmpty( def.SuspensionSoundPath ) ) return;
		var compression = 0f;
		for ( var i = 0; i < def.FrictionPoints.Count; i++ ) compression = Math.Max( compression, WheelCompression( i ) );
		var impact = compression - _lastCompression;
		_lastCompression = compression;
		if ( impact > 0.12f && _suspensionCooldown <= 0 )
		{
			_suspensionCooldown = 0.2f;
			PlayVehicleSound( def.SuspensionSoundPath, Math.Min( impact * 3, 1f ) );
		}
	}

	void CleanupAudio()
	{
		foreach ( var loop in _loops ) loop.Stop( WorldPosition, false );
		foreach ( var sound in _oneShots ) sound.Stop( 0 );
		_oneShots.Clear();
		_lastGear = -1;
		_lastCompression = 0;
	}
}
