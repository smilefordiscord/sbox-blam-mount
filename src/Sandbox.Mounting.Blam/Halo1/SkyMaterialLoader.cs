using Blam.Halo1;
using Blam.Halo1.Tags;

namespace Sandbox.Mounting.Blam.Halo1;

/// <summary>
/// Makes a SkyBox2D material from a Halo CE sky tag.
/// </summary>
/// <remarks>
/// Halo draws the sky model centered on the camera with depth testing off, so it's infinitely
/// far away and its layers stack in draw order, whatever their size: a dome tens of thousands of
/// units across, with water, distant land and clouds only a few thousand across inside it.
/// Placing the model in the level can't reproduce that, so it's rendered from its center into
/// six faces against the level's fog color, and drawn as the skybox with halo1_sky.shader.
///
/// The sky gets its own copies of its textures (<see cref="MaterialTextures.PrivateCopies"/>) and
/// renders with texture streaming off. With the shared textures, as the first thing to use them,
/// it often got them half loaded: b30's ring came out as a faint ghost of itself (its alpha
/// averaged out) and its clouds not at all, differently from session to session and more often in
/// an editor that was still starting up.
///
/// The layers draw in Halo's order (region order: b30's 00.sky, 14.threshold, ..., 31.clouds,
/// 40.fog band). s&amp;box's translucent sort can't be relied on for that: with every layer around
/// the camera the order changed from frame to frame, even with per-layer bounds at different
/// distances (death island's dome came out over its planet, ring and clouds on some faces only).
/// So each layer is drawn by its own camera, one after another, into the same float target
/// without clearing it in between, as Halo draws them.
/// </remarks>
sealed class SkyMaterialLoader( string mapPath, uint tagId ) : HaloCeLoader
{
	public const string ShaderPath = "shaders/halo1_sky.shader";
	/// <summary>
	/// Pixels along each face's side. At 2048 a face's 90 degrees get about as many pixels per
	/// degree as a 1080p screen, so tiled layers (b30's stars repeat 8 times, its clouds 6) stay as
	/// sharp as Halo draws them. 512 was visibly blurry.
	/// </summary>
	const int FaceSize = 2048;
	const int SrgbLutSize = 4096;
	static readonly byte[] LinearToSrgbByteLut = BuildSrgbLut();

	/// <summary>
	/// (forward, up) of each face, matching the table in halo1_sky.shader.
	/// </summary>
	static readonly (Vector3 Forward, Vector3 Up)[] Faces =
	[
		(Vector3.Forward, Vector3.Up),
		(Vector3.Backward, Vector3.Up),
		(Vector3.Left, Vector3.Up),
		(Vector3.Right, Vector3.Up),
		(Vector3.Up, Vector3.Backward),
		(Vector3.Down, Vector3.Forward),
	];

	protected override object Load()
	{
		var cache = Host.GetCache( mapPath );
		var tag = cache.GetTag( tagId );
		if ( tag is null )
			return null;

		var sky = new SkyTag( cache, tag );
		var material = Material.Create( Path, ShaderPath );
		if ( material is null )
			return null;

		// Start with the fog color. Halo clears the screen to it and draws the sky model over
		// that, so a sky without a model (c10's swamp, c20, chillout, b40/c40's snow) is just it.
		var fog = (Vector3)sky.OutdoorFogColor;
		material.Set( "g_tSkyAtlas", Texture.Create( 1, 1 )
			.WithData( new[] { ToByte( fog.x ), ToByte( fog.y ), ToByte( fog.z ), (byte)255 } )
			.WithStaticUsage()
			.Finish() );

		if ( sky.Model is null || sky.Model.Class != TagClasses.GbxModel )
			return material;

		var gbxModel = new GbxModelTag( cache, sky.Model );
		var layers = new List<Model>();
		// The sky's own copies of its textures (see RenderAtlas).
		using ( MaterialTextures.PrivateCopies( cache ) )
		{
			for ( var region = 0; region < gbxModel.Regions.Count; region++ )
			{
				var layer = GbxModelBuilder.Build( Host, $"{Path}/sky_{region}.vmdl", cache, gbxModel, scale: 1, collision: false, region: region, gammaAdd: false );
				if ( layer is not null )
					layers.Add( layer );
			}
		}

		if ( layers.Count == 0 )
			return material;

		// This loads while a map's scene is being built, and rendering another scene in the
		// middle of that confuses the scene being built. Render the sky once the build is done.
		_ = RenderLater( material, layers, sky );
		return material;
	}

	async Task RenderLater( Material material, List<Model> layers, SkyTag sky )
	{
		// Wait for the next frame, by which time the scene build that loaded this has finished.
		await GameTask.Yield();

		// A game loading the map's scene file can still be deserializing it then (resource loads
		// pump the main thread queue), with a callback batch open. Objects created inside one
		// are woken when the batch ends, under the loading scene instead of the sky's own scene.
		// While the engine collects GameObject callbacks into a batch (a scene file being deserialized), see notes.md.
		for ( var frame = 0; frame < 600 && EngineInternals.IsCallbackBatchOpen(); frame++ )
			await GameTask.Yield();

		try
		{
			material.Set( "g_tSkyAtlas", await RenderAtlas( layers, sky ) );
		}
		catch ( Exception e )
		{
			Host.Logger.Warning( e, $"Couldn't render the sky for {Path}: {e.Message}" );
		}
	}

	// Renders the six faces into the atlas, returning each face's average color.
	static async Task<Vector3[]> RenderFaces( Scene scene, CameraComponent[] cameras, Texture target, byte[] atlas )
	{
		var averages = new Vector3[Faces.Length];
		var lut = LinearToSrgbByteLut;
		var rowSums = new Vector3[FaceSize];
		for ( var face = 0; face < Faces.Length; face++ )
		{
			// A frame per layer, so each draws over the one before.
			foreach ( var camera in cameras )
			{
				camera.WorldRotation = Rotation.LookAt( Faces[face].Forward, Faces[face].Up );
				using ( scene.Push() )
					Sandbox.Rendering.TextureStreaming.ExecuteWithDisabled( () => camera.RenderToTexture( target ) );
				await GameTask.Yield();
			}

			using var bitmap = target.GetBitmap( 0 );
			var pixels = bitmap.GetPixels();
			var faceOffset = face * FaceSize;
			Parallel.For( 0, FaceSize, y =>
			{
				var srcRow = y * FaceSize;
				var dstRow = (y * FaceSize * 6 + faceOffset) * 4;
				long sumR = 0, sumG = 0, sumB = 0;
				for ( var x = 0; x < FaceSize; x++ )
				{
					var color = pixels[srcRow + x];
					var r = LinearToSrgbByte( color.r, lut );
					var g = LinearToSrgbByte( color.g, lut );
					var b = LinearToSrgbByte( color.b, lut );
					var i = dstRow + x * 4;
					atlas[i] = r;
					atlas[i + 1] = g;
					atlas[i + 2] = b;
					atlas[i + 3] = 255;
					sumR += r;
					sumG += g;
					sumB += b;
				}
				rowSums[y] = new Vector3( sumR, sumG, sumB );
			} );

			var sum = Vector3.Zero;
			for ( var y = 0; y < FaceSize; y++ )
				sum += rowSums[y];
			averages[face] = sum / (FaceSize * FaceSize * 255f);
		}

		return averages;
	}

	static byte[] BuildSrgbLut()
	{
		var lut = new byte[SrgbLutSize];
		const float invMax = 1f / (SrgbLutSize - 1);
		for ( var i = 0; i < SrgbLutSize; i++ )
			lut[i] = ToByte( LinearToSrgb( i * invMax ) );
		return lut;
	}

	static byte LinearToSrgbByte( float value, byte[] lut )
	{
		if ( !(value > 0f) )
			return 0;
		if ( value >= 1f )
			return lut[SrgbLutSize - 1];
		return lut[(int)(value * (SrgbLutSize - 1) + 0.5f)];
	}

	static float LinearToSrgb( float value )
	{
		value = Math.Clamp( value, 0, 1 );
		return value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow( value, 1 / 2.4f ) - 0.055f;
	}

	static byte ToByte( float value ) => (byte)(Math.Clamp( value, 0, 1 ) * 255);

	/// <summary>
	/// Renders the sky model from its center into six square faces, side by side.
	/// </summary>
	/// <remarks>
	/// The first render is the first use of the sky's textures, and even with streaming off it can
	/// come out before their full mips are in (the face rendered first got a ghost of b30's ring).
	/// So it renders again a few frames later, until no face's average color changes any more
	/// (the clouds scroll, so the pixels themselves never settle).
	/// </remarks>
	static async Task<Texture> RenderAtlas( List<Model> layers, SkyTag sky )
	{
		var atlas = new byte[FaceSize * 6 * FaceSize * 4];
		var fog = (Vector3)sky.OutdoorFogColor;

		// A camera per layer that draws only that layer; the first clears to the fog color.
		var scene = new Scene();
		var cameras = new CameraComponent[layers.Count];
		using var target = Texture.CreateRenderTarget().WithSize( FaceSize, FaceSize ).WithFormat( ImageFormat.RGBA16161616F ).Create();
		try
		{
			using ( scene.Push() )
			{
				for ( var i = 0; i < layers.Count; i++ )
				{
					var tag = $"sky_layer_{i}";
					var layer = new GameObject( true, "sky layer" );
					layer.Tags.Add( tag );
					layer.AddComponent<ModelRenderer>().Model = layers[i];

					var camera = new GameObject( true, "camera" ).AddComponent<CameraComponent>();
					camera.RenderTags.Add( tag );
					camera.ClearFlags = i == 0 ? ClearFlags.Color | ClearFlags.Depth | ClearFlags.Stencil : ClearFlags.Depth | ClearFlags.Stencil;
					camera.BackgroundColor = new Color( fog.x, fog.y, fog.z );
					camera.FieldOfView = 90;
					camera.ZNear = 1;
					camera.ZFar = 100_000_000;
					cameras[i] = camera;
				}
			}

			Vector3[] previous = null;
			for ( var pass = 0; pass < 8; pass++ )
			{
				if ( pass > 0 )
				{
					for ( var frame = 0; frame < 10; frame++ )
						await GameTask.Yield();
				}

				var averages = await RenderFaces( scene, cameras, target, atlas );

				if ( previous is not null && averages.Zip( previous ).All( p => (p.First - p.Second).Length < 0.002f ) )
					break;
				previous = averages;
			}
		}
		finally
		{
			scene.Destroy();
		}

		return Texture.Create( FaceSize * 6, FaceSize )
			.WithData( atlas )
			.WithStaticUsage()
			.Finish();
	}
}
