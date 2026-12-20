namespace Sandbox.Mounting.Blam;

// A game's global materials as s&box physics surfaces, mount://<ident>/surfaces/<prefix>_<material>.surface, so traces say what they hit: each takes its physical properties and kind from the first entry of the game's table its name starts with.
sealed class MaterialSurfaces<TMount>( string ident, string game, string prefix, MaterialSurfaces<TMount>.Kind[] kinds ) where TMount : MccMount
{
	public readonly record struct Kind( string Prefix, float Friction, float Elasticity, float Density, AudioSurface Audio, string Name );

	public string ResourceName( string material ) => $"{prefix}_{material}";

	// The player's footstep sounds on each material, which the game sets while mounting.
	public SurfaceFootsteps Footsteps { get; } = new();

	public string ResourcePath( string material ) => $"surfaces/{ResourceName( material )}.surface";

	// Each global material's friction as its tag gives it, set while mounting; the first value for a name holds.
	readonly Dictionary<string, float> _tagFriction = new( StringComparer.Ordinal );

	public void SetFriction( string material, float friction )
	{
		if ( !string.IsNullOrEmpty( material ) && float.IsFinite( friction ) ) _tagFriction.TryAdd( material, friction );
	}

	public void Clear()
	{
		Footsteps.Clear();
		_tagFriction.Clear();
	}

	public void Add( MountContext context, string material ) => context.Add( ResourceType.GameResource, ResourcePath( material ), new SurfaceLoader( this, material ) );

	// The surface of a global material, or null (the default surface) for none. Main thread only.
	public Surface Get( string material ) =>
		string.IsNullOrEmpty( material ) || MccMount.Find<TMount>( ident ) is not { } host ? null : Surface.FindByName( $"mount://{host.Ident}/{ResourcePath( material )}" );

	// Adds the surfaces these triangles are made of to a model and returns each triangle's index into them, for AddCollisionMesh. Main thread only.
	public List<byte> AddSurfaces( ModelBuilder builder, IEnumerable<string> triangleMaterials )
	{
		var slots = new Dictionary<string, byte>();
		var surfaces = new List<string>();
		var triangles = new List<byte>();
		foreach ( var material in triangleMaterials )
		{
			var key = material ?? "";
			if ( !slots.TryGetValue( key, out var slot ) )
			{
				slot = (byte)Math.Min( slots.Count, 255 );
				slots[key] = slot;
				surfaces.Add( material );
			}

			triangles.Add( slot );
		}

		// The surfaces' footstep sounds decode together on workers before the surfaces load (each fills its sounds as it does).
		PrefetchFootsteps( surfaces );
		foreach ( var material in surfaces )
			builder.AddSurface( Get( material ) );

		return triangles;
	}

	// Only materials with a registered surface: anything else never loads the sounds a prefetch would decode.
	void PrefetchFootsteps( List<string> materials )
	{
		if ( MccMount.Find<TMount>( ident ) is not { } host || !Footsteps.IsSet )
			return;
		Footsteps.Prefetch( materials.Where( m => !string.IsNullOrEmpty( m ) && MccMount.FindLoaderByPath( $"mount://{host.Ident}/{ResourcePath( m )}" ) is not null ) );
	}

	sealed class SurfaceLoader( MaterialSurfaces<TMount> surfaces, string material ) : MccLoader<TMount>
	{
		protected override object Load()
		{
			var kind = surfaces.KindOf( material );
			var surface = new Surface
			{
				Description = $"{surfaces.Game} material \"{material}\"",
				Friction = kind.Friction,
				Elasticity = kind.Elasticity,
				Density = kind.Density,
				AudioSurface = kind.Audio,
				Tags = $"{surfaces.Prefix} {kind.Name}",
			};

			surfaces.Footsteps.Fill( surface, material );
			return surface;
		}
	}

	string Game => game;
	string Prefix => prefix;

	// The table's kind for a material, with the tag's friction where the game set one and no elasticity, because Halo's Havok world never bounces a contact (docs/sbox/vehicle-host-fidelity.md).
	public Kind KindOf( string material )
	{
		var kind = TableKind( material );
		return material is not null && _tagFriction.TryGetValue( material, out var friction ) ? kind with { Friction = friction, Elasticity = 0f } : kind;
	}

	Kind TableKind( string material )
	{
		if ( !string.IsNullOrEmpty( material ) )
		{
			foreach ( var kind in kinds )
			{
				if ( material.StartsWith( kind.Prefix, StringComparison.Ordinal ) )
					return kind;
			}
		}

		return new Kind( null, 0.6f, 0.2f, 1000f, AudioSurface.Generic, "generic" );
	}
}
