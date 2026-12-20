using System.Globalization;

namespace Sandbox.Mounting.Blam.Halo3;

// When a map's level scripts started, on the scene clock, and the seed of their random numbers, the same on every machine of a networked session.
// Clients run the host's scene clock (Scene.SyncServerTime), so the host publishes its start and seed in the server data (Networking.SetData), which clients get on join and on every change.
// Offline, in editor scenes, and on a client whose host publishes nothing, the scripts start at this machine's load.
sealed class Halo3ScriptClock
{
	// Server data key, <ident>_script_clock so each game keeps its own; its value is "<map>|<start seconds>|<seed>".
	readonly string Key;

	// Seconds a client waits for the host's clock before starting on its own.
	const double ClientWait = 10;

	readonly string _game;
	readonly string _map;
	readonly Scene _scene;
	readonly double _created = RealTime.Now;
	double? _start;
	string _published;

	public Halo3ScriptClock( string game, string map, Scene scene )
	{
		_game = game;
		Key = $"{game}_script_clock";
		_map = map;
		_scene = scene;
	}

	public int Seed { get; private set; }

	bool Networked => Networking.IsActive && !_scene.IsEditor;

	// Seconds since the scripts started at scene time now, or null while a client waits for the host's clock.
	public double? Elapsed( double now )
	{
		if ( _start is null )
			Begin( now );
		if ( _start is not { } start )
			return null;
		// Also publishes after a host migration or once an offline game starts hosting.
		if ( Networked && Networking.IsHost && Networking.GetData( Key ) != _published )
		{
			_published = string.Create( CultureInfo.InvariantCulture, $"{_map}|{start:R}|{Seed}" );
			Networking.SetData( Key, _published );
		}
		return Math.Max( now - start, 0 );
	}

	void Begin( double now )
	{
		if ( Networked && Networking.IsClient )
		{
			if ( Read() is { } host )
			{
				(_start, Seed) = host;
				return;
			}
			if ( RealTime.Now - _created < ClientWait )
				return;
			Gen3Mount.Find( _game )?.Logger.Warning( $"{_map}: the host published no script clock, so its scripts run out of step with the host's" );
		}
		_start = now;
		Seed = System.Random.Shared.Next();
	}

	(double Start, int Seed)? Read()
	{
		var parts = Networking.GetData( Key ).Split( '|' );
		if ( parts.Length == 3 && string.Equals( parts[0], _map, StringComparison.OrdinalIgnoreCase )
			&& double.TryParse( parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var start )
			&& int.TryParse( parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed ) )
			return (start, seed);
		return null;
	}

	// The host takes its clock back when its map goes, so clients loading the next one wait for the new clock instead of taking this one.
	public void Withdraw()
	{
		if ( _published is not null && Networking.IsActive && Networking.IsHost && Networking.GetData( Key ) == _published )
			Networking.SetData( Key, "" );
		_published = null;
	}
}
