using Blam.Halo2;
using Blam.Halo2.Tags;

namespace Sandbox.Mounting.Blam.Halo2;

// Lights what Halo 2's shaders don't draw (a game's own models, such as Sandbox's view models, and s&box's primitives) with the map's baked light: a light probe volume (LightProbeGrid), each probe the light Halo 2 gives a biped standing there (ObjectLight from the lightmap under it).
// Without it a Halo 2 map has no light for them at all (no sun or ambient light; the level's light is in its lightmaps), and they drew nearly black.
sealed class ObjectLightProbes
{
	const string ObjectName = "halo2 light probes";

	// Probe spacing (world units) and the most probes along each axis.
	const float Spacing = 0.5f;
	const int MaxCells = 160;
	const int MaxLayers = 64;

	GameObject _volume;
	string _map;

	// Keeps the volume of the scene's map in the scene, building it the first time the map's lighting is ready.
	public void Keep( Scene scene, string map )
	{
		if ( _map is not null && string.Equals( map, _map, StringComparison.OrdinalIgnoreCase ) )
			return;

		Delete();
		if ( map is null || MovingObjectLights.LevelOf( map ) is not { } level )
			return;
		_map = map;
		if ( level.Sampler.Bounds is not { } bounds )
			return;

		try
		{
			var element = level.Lighting?.For( ObjectType.Biped );
			_volume = LightProbeGrid.Build( scene, ObjectName, bounds.Min, bounds.Max, Halo2Mount.WorldScale, Spacing, MaxCells, MaxLayers,
				( p, cell ) => SampleCell( level.Sampler, element, p, cell ),
				message => Halo2Mount.Current?.Logger.Info( $"{map}: {message}" ) );
		}
		catch ( Exception e )
		{
			Halo2Mount.Current?.Logger.Warning( e, $"{map}: couldn't build the light probes: {e.Message}" );
		}
	}

	public void Delete()
	{
		if ( _volume.IsValid() )
			_volume.Destroy();
		_volume = null;
		_map = null;
	}

	// The light over a cell rather than at its centre (2 x 2 samples, those on the centre's floor), as Halo3ProbeVolume's: a point sample can land on a lit edge's few texels.
	static LightProbeGrid.Probe? SampleCell( ObjectLightingSampler sampler, GlobalLightingElement element, System.Numerics.Vector3 p, System.Numerics.Vector3 cell )
	{
		if ( sampler.SampleBelow( p, out var floor ) is not { } centre )
			return null;
		var sum = new Vector3[6];
		var n = 0;
		for ( var k = 0; k < 4; k++ )
		{
			var at = p + new System.Numerics.Vector3( (k & 1) == 0 ? -0.25f : 0.25f, (k & 2) == 0 ? -0.25f : 0.25f, 0 ) * cell;
			if ( sampler.SampleBelow( at, out var height ) is not { } sample || !LightProbeGrid.OnSameFloor( height, floor ) )
				continue;
			Add( sum, ObjectLight.Evaluate( element, sample ) );
			n++;
		}
		if ( n == 0 )
		{
			Add( sum, ObjectLight.Evaluate( element, centre ) );
			n = 1;
		}
		for ( var f = 0; f < 6; f++ )
			sum[f] /= n;
		return new LightProbeGrid.Probe( sum, floor );
	}

	// Adds a light's six faces: the light halo2_opaque gives a flat surface facing each way (its ObjectLight), doubled and clamped as the shader's colour (min( 2 albedo light, 1 )), taken to linear for s&box's albedo x light.
	static void Add( Vector3[] faces, ObjectLight light )
	{
		for ( var f = 0; f < 6; f++ )
		{
			var n = LightProbeGrid.Axes[f];
			var lit = Saturate( Saturate( System.Numerics.Vector3.Dot( n, light.ToDirect ) ) * light.Direct + Saturate( System.Numerics.Vector3.Dot( n, light.ToIndirect ) ) * light.Indirect )
				+ Saturate( light.Ambient );
			faces[f] += new Vector3( ToLinear( 2 * lit.X ), ToLinear( 2 * lit.Y ), ToLinear( 2 * lit.Z ) );
		}
	}

	static float Saturate( float v ) => Math.Clamp( v, 0, 1 );

	static System.Numerics.Vector3 Saturate( System.Numerics.Vector3 v ) => System.Numerics.Vector3.Clamp( v, System.Numerics.Vector3.Zero, System.Numerics.Vector3.One );

	static float ToLinear( float gamma )
	{
		gamma = Saturate( gamma );
		return gamma <= 0.04045f ? gamma / 12.92f : MathF.Pow( (gamma + 0.055f) / 1.055f, 2.4f );
	}
}
