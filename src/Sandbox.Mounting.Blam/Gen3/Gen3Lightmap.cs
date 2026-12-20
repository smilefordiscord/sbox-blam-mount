using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// One BSP's static lighting (its Lbsp): the SH lightmap texture arrays with their decode scales, and its probes; Reach's vMF intensity array, direction map and compress constant in their places.
// halo3_shader decodes the arrays per pixel; both must be registered at Gen3Mount.TexturePath( path ) by the textures loader, as 2D array textures but for Reach's 2D direction map.
sealed class Gen3Lightmap
{
	public LightmapBspSh Data { get; }

	// The lightprobe array (8 DXT5 layers: SH c0..c3 as pairs) and the dominant light intensity array (2 layers).
	public string LightprobeArrayPath { get; }
	public string IntensityArrayPath { get; }

	// c0, c1, c2, c3, dominant intensity.
	public float[] Scales => Data.Scales;

	Gen3Lightmap( LightmapBspSh data, Gen3Mount mount )
	{
		Data = data;
		LightprobeArrayPath = data.LightprobeArray is { } lp ? mount?.TexturePath( lp.Path ) : null;
		IntensityArrayPath = data.IntensityArray is { } intensity ? mount?.TexturePath( intensity.Path ) : null;
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TagEntry, Gen3Lightmap> Cache = new();

	// The lighting of an Lbsp (scenario_lightmap_bsp_data, from sLdT +0x04 per BSP), or null without one.
	public static Gen3Lightmap ForBsp( Gen3Mount mount, TagEntry lightmapBsp )
	{
		if ( mount is null || lightmapBsp is null || lightmapBsp.Data.IsNull )
			return null;
		return Cache.GetValue( lightmapBsp, t => new Gen3Lightmap( new LightmapBspSh( t ), mount ) );
	}

	// The arrays (loaded through the resource system each time, not held here, so they go with the scenes using them), or null where a texture is missing or not an array (so halo3_shader falls back to neutral light).
	public Texture LightprobeArray => Load( LightprobeArrayPath, 2 );
	public Texture IntensityArray => Load( IntensityArrayPath, Data.Tag.Cache.Game.StaticLighting == Gen3StaticLighting.DualVmf ? 1 : 2 );

	static Texture Load( string path, int depth )
	{
		if ( path is null )
			return null;
		var texture = Texture.Load( path );
		return texture is null || texture.IsError || texture.Depth < depth ? null : texture;
	}

	// An instance's probe (Lbsp instances +0x118 → probes +0x124), for instances lit by a single probe; null for none.
	public ShProbe? InstanceProbe( int instance )
	{
		var index = Data.InstanceProbeIndex( instance );
		if ( index < 0 || index >= Data.ProbeCount )
			return null;
		var probe = Data.Probe( index );
		return probe.IsZero ? null : probe;
	}

	public ShProbe? Probe( int index ) => index >= 0 && index < Data.ProbeCount ? Data.Probe( index ) : null;

	// A placed scenery object's probe by its unique id (scnr scenery +0x38), if this BSP baked one.
	public ShProbe? SceneryProbe( uint objectId ) => Data.SceneryProbe( objectId ) is { IsZero: false } probe ? probe : null;

	// Gives a renderer's materials (halo3_shader with Gen3Lighting.Probe) an L2 SH probe: renderer.Attributes or sceneObject.Attributes.
	public static void SetProbe( RenderAttributes attributes, ShProbe probe )
	{
		SetProbe( attributes, probe.Coefficients );
		SetSun( attributes, probe.Direction, probe.Intensity );
	}

	// The same from a scenario probe or lightmap sample: its coefficients and its dominant light (the analytic light of the material models' specular, and what the sun's shadow takes away).
	public static void SetProbe( RenderAttributes attributes, LightProbe probe )
	{
		if ( probe is null )
			return;
		SetProbe( attributes, probe.Coefficients );
		SetSun( attributes, probe.DominantDirection, probe.DominantIntensity );
	}

	static void SetSun( RenderAttributes attributes, System.Numerics.Vector3 direction, System.Numerics.Vector3 intensity )
	{
		if ( attributes is null )
			return;
		var has = direction.LengthSquared() > 1e-6f && intensity.LengthSquared() > 0 ? 1 : 0;
		attributes.Set( "Halo3ProbeSun", new Vector4( direction.X, direction.Y, direction.Z, has ) );
		attributes.Set( "Halo3ProbeSunColor", new Vector4( intensity.X, intensity.Y, intensity.Z, 0 ) );
	}

	// The same from 9 RGB coefficients (D3DX order).
	public static void SetProbe( RenderAttributes attributes, IReadOnlyList<System.Numerics.Vector3> coefficients )
	{
		if ( attributes is null || coefficients is null || coefficients.Count < 9 )
			return;
		for ( var k = 0; k < 9; k++ )
		{
			var c = coefficients[k];
			attributes.Set( $"Halo3ProbeSh{k}", new Vector4( c.X, c.Y, c.Z, 0 ) );
		}
		attributes.Set( "Halo3HasProbe", 1f );
	}

	// Back to the neutral ambient.
	public static void ClearProbe( RenderAttributes attributes ) => attributes?.Set( "Halo3HasProbe", 0f );

	// Gives a renderer's dynamic environment_mapping materials a baked cube map (halo3_shader reads it by its bindless index, Halo3EnvMapIndex; the texture attribute keeps it loaded): what a placed object reflects.
	public static void SetCubemap( RenderAttributes attributes, Gen3Cubemap cubemap )
	{
		if ( attributes is null || cubemap is null || !Gen3Materials.IsCube( cubemap.Bitmap, cubemap.Index ) || Gen3Mount.Of( cubemap.Bitmap.Cache ) is not { } mount )
			return;
		var loaded = Texture.Load( mount.TexturePath( cubemap.Bitmap.Path, cubemap.Index ) );
		if ( loaded is null || loaded.IsError )
			return;
		attributes.Set( "Halo3EnvMapCube", loaded );
		attributes.Set( "Halo3EnvMapIndex", (float)loaded.Index );
		attributes.Set( "Halo3EnvMapSrgb", ShaderBitmaps.IsSrgb( cubemap.Bitmap, cubemap.Index ) ? 1f : 0f );
		attributes.Set( "Halo3HasEnvMap", 1f );
	}

	// An object's change colours (primary..quaternary, linear RGB) for the change colour albedo and self-illumination options.
	public static void SetChangeColors( RenderAttributes attributes, params System.Numerics.Vector3[] colors )
	{
		if ( attributes is null )
			return;
		for ( var k = 0; k < 4; k++ )
		{
			var c = k < colors.Length ? colors[k] : System.Numerics.Vector3.One;
			attributes.Set( $"Halo3ChangeColor{k}", new Vector4( c.X, c.Y, c.Z, 1 ) );
		}
		attributes.Set( "Halo3HasChangeColors", 1f );
	}
}

// Lights a scenario's placed objects from its lightmap probes: scenery by its own baked probe, machines by their nearest baked one, everything else (vehicles, weapons, crates, equipment) from the lightmap under it as MCC does (LightmapSampler), else by the sky model's lighting as MCC does, else by the nearest probe there is (non-zero air probes and other placements' baked probes).
sealed class Gen3ObjectLighting
{
	readonly ScenarioLightmapProbes _probes;
	readonly LightmapSampler _sampler;
	readonly List<(System.Numerics.Vector3 Position, LightProbe Probe)> _nearby = new();

	// The BSPs' baked cube maps at the scenario's cube map points (StructureBspBuilder: the point's index names the image of the same number in the BSP's cubemaps bitmap), what objects reflect (MCC's dynamic_environment_map_0 is the nearest).
	readonly List<(System.Numerics.Vector3 Position, Gen3Cubemap Cubemap)> _cubemaps = new();

	// The sun: every probe's dominant light direction, weighted by its intensity's luminance, and the mean intensity.
	System.Numerics.Vector3 _sunDirection;
	System.Numerics.Vector3 _sunIntensity;
	float _sunWeight;

	// The sky model's lighting: MCC lights an object with no lightmap under it (out over Zanzibar's sea) by it.
	readonly LightProbe _sky;

	Gen3ObjectLighting( ScenarioLightmapProbes probes, ScenarioPlan plan, LightmapSampler sampler, LightProbe sky )
	{
		_probes = probes;
		_sampler = sampler;
		_sky = sky;
		foreach ( var air in probes.AirProbes )
		{
			if ( !air.Probe.IsZero )
				_nearby.Add( (air.Position, air.Probe) );
		}
		foreach ( var planned in plan.Objects )
		{
			if ( probes.ForScenery( planned.Placement ) is { IsZero: false } probe )
			{
				_nearby.Add( (planned.Placement.Position, probe) );
				AddSun( probe );
			}
		}

		try
		{
			var bsps = new ScenarioStructureBsps( plan.Scenario.Tag.Cache );
			foreach ( var reference in bsps.SceneBsps )
			{
				if ( reference.Cubemaps is null )
					continue;
				var images = BitmapTag.ImagesOf( reference.Cubemaps ).Count;
				for ( var k = 0; k < Math.Min( images, bsps.CubemapPoints.Count ); k++ )
					_cubemaps.Add( (bsps.CubemapPoints[k], new Gen3Cubemap( reference.Cubemaps, k )) );
			}
		}
		catch ( Exception )
		{
			// Without readable cube maps objects reflect the shader's grey.
		}
	}

	// The baked cube map nearest a position, or null.
	public Gen3Cubemap CubemapFor( System.Numerics.Vector3 position ) =>
		_cubemaps.Count == 0 ? null : _cubemaps.MinBy( c => System.Numerics.Vector3.DistanceSquared( c.Position, position ) ).Cubemap;

	// The scenario's object lighting, or null without a lightmap; the sky's lighting is Reach's probes' analytic light.
	public static Gen3ObjectLighting For( ScenarioPlan plan )
	{
		LightProbe sky = null;
		try
		{
			sky = ScenarioObjectsBuilder.SkyLighting( plan );
		}
		catch ( Exception )
		{
			// Without a readable sky model such objects take the nearest probe.
		}
		return ScenarioLightmapProbes.For( plan.Scenario, sky ) is { } probes ? new Gen3ObjectLighting( probes, plan, LightmapSampler.For( plan.Scenario.Tag.Cache ), sky ) : null;
	}

	public LightProbe ProbeFor( ScenarioPlacement placement )
	{
		if ( _probes.ForScenery( placement ) is { IsZero: false } own )
			return own;
		if ( _probes.ForMachine( placement ) is { Probes.Count: > 0 } machine )
			return machine.Probes.MinBy( p => System.Numerics.Vector3.DistanceSquared( p.Position, placement.Position ) ).Probe;
		if ( _sampler is not null && SampleObject( placement ) is { } sample )
		{
			var probe = sample.ToProbe();
			AddSun( probe );
			return probe;
		}
		if ( _sky is not null )
			return _sky;
		return _nearby.Count == 0 ? null : _nearby.MinBy( p => System.Numerics.Vector3.DistanceSquared( p.Position, placement.Position ) ).Probe;
	}

	// The lightmap under a placed object as Halo 3 samples it: down from the top of its bounding sphere (an origin a little under the ground, as the Behemoth's on Sandtrap, found nothing and took the sky's light).
	LightmapSample? SampleObject( ScenarioPlacement placement ) =>
		Sphere( placement ) is { } sphere ? _sampler.SampleObject( sphere.Center, sphere.Radius ) : _sampler.Sample( placement.Position );

	// A placed object's bounding sphere in the world, or null for a placement without an object.
	static (System.Numerics.Vector3 Center, float Radius)? Sphere( ScenarioPlacement placement )
	{
		if ( !ObjectTag.IsObject( placement.Object ) )
			return null;
		var tag = new ObjectTag( placement.Object );
		var scale = placement.Scale > 0 ? placement.Scale : 1;
		var forward = placement.Forward;
		var up = placement.Up;
		var left = System.Numerics.Vector3.Cross( up, forward );
		var o = tag.BoundingOffset;
		return (placement.Position + (forward * o.X + left * o.Y + up * o.Z) * scale, tag.BoundingRadius * scale);
	}

	// Gives ray-lit placed objects (no scenery or machine probe) the light of a lit object their ray meets, lowest first so supports are final.
	void ApplyObjectHits( Scene scene, CacheFile cache, Dictionary<string, PlannedObject> placements, Dictionary<string, LightProbe> probes, Dictionary<string, List<ModelRenderer>> renderers )
	{
		if ( _sampler is null )
			return;
		var rayLit = new List<(string Tag, GameObject Go, System.Numerics.Vector3 Center, float Radius)>();
		foreach ( var (tag, list) in renderers )
		{
			var placement = placements[tag].Placement;
			if ( _probes.ForScenery( placement ) is { IsZero: false } || _probes.ForMachine( placement ) is { Probes.Count: > 0 } || Sphere( placement ) is not { } sphere )
				continue;
			var go = list[0].GameObject;
			if ( TagOf( go ) != tag && go.Parent is { } parent && TagOf( parent ) == tag )
				go = parent;
			rayLit.Add( (tag, go, sphere.Center, sphere.Radius) );
		}
		foreach ( var (tag, go, center, radius) in rayLit.OrderBy( r => r.Center.Z ) )
		{
			if ( Gen3ObjectHits.Probe( scene, cache, _sampler, go, center, radius ) is not { } hit )
				continue;
			probes[tag] = hit;
			foreach ( var renderer in renderers[tag] )
				Gen3ObjectHits.Set( renderer, hit );
		}
	}

	void AddSun( LightProbe probe )
	{
		var w = System.Numerics.Vector3.Dot( probe.DominantIntensity, new System.Numerics.Vector3( 0.212656f, 0.715158f, 0.072186f ) );
		if ( w <= 0 || probe.DominantDirection.LengthSquared() < 1e-6f )
			return;
		_sunDirection += probe.DominantDirection * w;
		_sunIntensity += probe.DominantIntensity * w;
		_sunWeight += w;
	}

	// The direction toward the sun (unit, s&box axes) and its intensity, from every probe seen so far; null where nothing is lit by a dominant light.
	public (Vector3 Direction, Vector3 Intensity)? Sun
	{
		get
		{
			if ( _sunWeight <= 0 || _sunDirection.LengthSquared() < 1e-6f )
				return null;
			var d = System.Numerics.Vector3.Normalize( _sunDirection );
			var i = _sunIntensity / _sunWeight;
			return (new Vector3( d.X, d.Y, d.Z ), new Vector3( i.X, i.Y, i.Z ));
		}
	}

	// Tags a placed object with its placement (renderer attributes aren't saved with a mounted scene: ApplyOnce sets them on the live scene) and lights it now too.
	public void Light( GameObject go, ScenarioPlacement placement )
	{
		go.Tags.Add( PlacementTag( placement ) );
		var cubemap = CubemapFor( placement.Position );
		var probe = ProbeFor( placement );
		foreach ( var renderer in go.GetComponentsInChildren<ModelRenderer>( true, true ) )
		{
			Gen3Lightmap.SetProbe( renderer.Attributes, probe );
			Gen3Lightmap.SetCubemap( renderer.Attributes, cubemap );
		}
	}

	const string PlacementTagPrefix = "h3p_";

	// A placement's tag: its kind and index in the scenario.
	public static string PlacementTag( ScenarioPlacement placement ) => $"{PlacementTagPrefix}{(int)placement.Kind}_{placement.Index}";

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, Gen3ObjectRecords> Lit = new();

	// Lights a live scene's placed objects (once per scene): each renderer under an object tagged by Light gets its placement's probe, in its record (Gen3ObjectRecords) or else its attributes.
	public static void ApplyOnce( Scene scene, CacheFile cache, ZoneSetScene zoneSet = null )
	{
		if ( scene is null || cache is null || Lit.TryGetValue( scene, out _ ) || Gen3Mount.Of( cache ) is not { } mount )
			return;
		var records = new Gen3ObjectRecords();
		Lit.Add( scene, records );

		// Every static map renderer takes the scene's exposure and fog (shared models' materials may carry another map's): the values on the scene, the switch in its record.
		// Dynamic / unsaved / viewmodel renderers are left out of Gen3ObjectRecords so Gen3DynamicObjectLights can update their probes and cubemaps every frame via renderer attributes.
		mount.Materials.SetSceneLook( scene.RenderAttributes, cache, on: false );
		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			if ( IsDynamicRenderer( renderer ) )
				continue;
			var tag = TagOf( renderer.GameObject ) ?? TagOf( renderer.GameObject?.Parent );
			if ( tag is null && IsDynamicObjectModel( renderer ) )
				continue;
			if ( !records.Add( renderer ) )
				mount.Materials.SetSceneLook( renderer.Attributes, cache, writeFog: false );
		}

		var scenario = new ScenarioTag( cache.Scenario );
		var mask = zoneSet is not null ? (ushort)new ScenarioStructureBsps( cache ).BspMaskFor( zoneSet ) : ScenarioObjectsBuilder.ShownBspMask( scenario );
		var plan = new ScenarioPlan( scenario, mask, zoneSet );
		if ( For( plan ) is not { } lighting )
		{
			records.Commit( scene );
			return;
		}

		var placements = new Dictionary<string, PlannedObject>();
		foreach ( var planned in plan.Objects )
			placements.TryAdd( PlacementTag( planned.Placement ), planned );

		// Each placed object's probe, then the light of a lit object its ray meets first (Gen3ObjectHits).
		var probes = new Dictionary<string, LightProbe>();
		var renderers = new Dictionary<string, List<ModelRenderer>>();
		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			var tag = TagOf( renderer.GameObject ) ?? TagOf( renderer.GameObject?.Parent );
			if ( tag is null || !placements.TryGetValue( tag, out var planned ) )
				continue;
			var probe = lighting.ProbeFor( planned.Placement );
			probes.TryAdd( tag, probe );
			if ( !renderers.TryGetValue( tag, out var list ) )
				renderers[tag] = list = new List<ModelRenderer>();
			list.Add( renderer );
			Gen3ObjectHits.Set( renderer, probes[tag] );
		}
		lighting.ApplyObjectHits( scene, cache, placements, probes, renderers );

		foreach ( var (tag, list) in renderers )
		{
			var placement = placements[tag].Placement;
			foreach ( var renderer in list )
			{
				if ( records.Has( renderer ) )
				{
					records.Light( renderer, probes[tag], lighting.CubemapFor( placement.Position ) );
					continue;
				}
				Gen3Lightmap.SetProbe( renderer.Attributes, probes[tag] );
				Gen3Lightmap.SetCubemap( renderer.Attributes, lighting.CubemapFor( placement.Position ) );
			}
		}

		// Change colours, from the objects that carry a placement's tag (their attached objects with them).
		var tagged = new List<(GameObject Go, string Tag)>();
		foreach ( var go in scene.GetAllObjects( true ) )
		{
			if ( TagOf( go ) is not { } tag )
				continue;
			tagged.Add( (go, tag) );
			if ( placements.TryGetValue( tag, out var planned ) && planned.Object is not null )
			{
				try
				{
					ScenarioObjectsBuilder.ApplyChangeColors( go, planned, records );
				}
				catch ( Exception e )
				{
					mount.Logger.Warning( e, $"Couldn't colour {go.Name}: {e.Message}" );
				}
			}
		}

		// The placement tags are read only here: Borealis groups resident meshes by their tag sets and keeps at most 32 groups, so an object's own tag left all but the first 31 objects off its resident list.
		foreach ( var (go, tag) in tagged )
			go.Tags.Remove( tag );

		records.Commit( scene );
	}

	// Keeps a live scene's recorded renderers without render attributes (one enabled again gets an empty set).
	public static void Keep( Scene scene )
	{
		if ( scene is not null && Lit.TryGetValue( scene, out var records ) )
			records.DropEmptyAttributes();
	}

	// Whether this renderer is owned by the static scene's Gen3ObjectRecords table (BSPs and scenario-placed objects).
	public static bool IsRecorded( Scene scene, ModelRenderer renderer ) =>
		scene is not null && renderer is not null && Lit.TryGetValue( scene, out var records ) && records.Has( renderer );

	static bool IsDynamicRenderer( ModelRenderer renderer ) =>
		renderer.RenderOptions.Overlay
		|| (renderer.GameObject.Flags & GameObjectFlags.NotSaved) != 0
		|| renderer.GameObject.Tags.Has( "viewmodel" )
		|| renderer.GameObject.Tags.Has( "firstperson" );

	// Mounted Gen3 object models (mount://<gen3 ident>/...) use probe lighting; without a scenario placement tag they belong to Gen3DynamicObjectLights rather than an unlit Gen3ObjectRecords row.
	static bool IsDynamicObjectModel( ModelRenderer renderer )
	{
		var path = renderer.Model?.ResourcePath;
		if ( string.IsNullOrEmpty( path ) )
			return false;
		return IsGen3MountPath( path ) || path.Contains( "_fp", StringComparison.OrdinalIgnoreCase );
	}

	static bool IsGen3MountPath( string path )
	{
		const string scheme = "mount://";
		if ( !path.StartsWith( scheme, StringComparison.OrdinalIgnoreCase ) )
			return false;
		var rest = path.AsSpan( scheme.Length );
		foreach ( var game in Gen3Game.All )
		{
			if ( rest.Length > game.Ident.Length && rest[game.Ident.Length] == '/' && rest.StartsWith( game.Ident, StringComparison.OrdinalIgnoreCase ) )
				return true;
		}
		return false;
	}

	static string TagOf( GameObject go ) => go?.Tags.TryGetAll().FirstOrDefault( t => t.StartsWith( PlacementTagPrefix, StringComparison.Ordinal ) );
}
