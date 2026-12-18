namespace Sandbox.Mounting.Blam;

// The sounds a player's feet make on a game's surfaces, as Surface.SoundCollection, which s&box's PlayerController and NPCs play footsteps from: the multiplayer biped's run step (walk without one), jump and land sounds from its material effects.
// A game sets the table while mounting; each surface fills its sounds when it loads.
sealed class SurfaceFootsteps
{
	const int Walk = 0, Run = 1, Jump = 4, Land = 5;

	readonly System.Threading.Lock _lock = new();
	List<Dictionary<string, string>> _kinds;
	IReadOnlyDictionary<string, string> _parents;
	Func<string, string> _eventPath;

	public bool IsSet
	{
		get { lock ( _lock ) return _kinds is not null; }
	}

	// Each kind's sound tag paths by material name; parents names each material's parent, whose sound a material without one plays (null for none); eventPath turns a sound tag path into its sound event's.
	public void Set( List<Dictionary<string, string>> kinds, IReadOnlyDictionary<string, string> parents, Func<string, string> eventPath )
	{
		lock ( _lock )
			(_kinds, _parents, _eventPath) = (kinds, parents, eventPath);
	}

	public void Clear() => Set( null, null, null );

	// Every distinct sound tag path the surfaces can play (walk, run, jump and land).
	public static IEnumerable<string> UsedTags( List<Dictionary<string, string>> kinds )
	{
		if ( kinds is null )
			yield break;

		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var kind in new[] { Walk, Run, Jump, Land } )
		{
			if ( kind >= kinds.Count )
				continue;

			foreach ( var tag in kinds[kind].Values )
			{
				if ( seen.Add( tag ) )
					yield return tag;
			}
		}
	}

	// Starts decoding every footstep sound these materials' surfaces will load (the sound events Sounds picks), all at once on the thread pool, so the surfaces' loads don't decode them one after another.
	public void Prefetch( IEnumerable<string> materials )
	{
		if ( materials is null || !IsSet )
			return;

		var events = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var material in materials )
		{
			if ( string.IsNullOrEmpty( material ) )
				continue;
			foreach ( var path in new[] { Find( material, Run ) ?? Find( material, Walk ), Find( material, Jump ), Find( material, Land ) } )
			{
				if ( path is not null && events.Add( path ) && MccMount.FindLoaderByPath( path ) is SoundEventLoader loader )
				{
					foreach ( var file in loader.Files )
						file.Prefetch();
				}
			}
		}
	}

	// Gives a surface its material's footstep sounds; on the main thread, where sound events load, now or as soon as it can.
	public void Fill( Surface surface, string material )
	{
		if ( string.IsNullOrEmpty( material ) || !IsSet )
			return;

		if ( ThreadSafe.IsMainThread )
			surface.SoundCollection = Sounds( material );
		else
			_ = FillOnMainThread( surface, material );
	}

	async Task FillOnMainThread( Surface surface, string material )
	{
		await GameTask.MainThread();
		surface.SoundCollection = Sounds( material );
	}

	Surface.SurfaceSoundCollection Sounds( string material )
	{
		var step = Load( material, Run ) ?? Load( material, Walk );
		return new Surface.SurfaceSoundCollection
		{
			FootLeft = step,
			FootRight = step,
			FootLaunch = Load( material, Jump ),
			FootLand = Load( material, Land ),
		};
	}

	SoundEvent Load( string material, int kind ) => Find( material, kind ) is { } path ? GameResource.Load<SoundEvent>( path ) : null;

	// The sound event of a kind on a material or its nearest parent with one.
	string Find( string material, int kind )
	{
		lock ( _lock )
		{
			if ( _kinds is null || kind >= _kinds.Count )
				return null;

			for ( var depth = 0; !string.IsNullOrEmpty( material ) && depth < 32; depth++ )
			{
				if ( _kinds[kind].TryGetValue( material, out var tag ) )
					return _eventPath( tag );

				material = _parents?.GetValueOrDefault( material );
			}

			return null;
		}
	}
}
