using Blam;

namespace Sandbox.Mounting.Blam;

// Contrails (Halo CE's and Halo 2's) as trail renderers.
static class Contrails
{
	// A contrail with its material (or none): its points' widths and colours over their life (ContrailDefinition.PointKeys), additive if it adds light, Halo's gamma space colours as they are (the material converts them). The trail is in the world, and its object can move every frame.
	// The newest and oldest points fade out unless the contrail's flags say otherwise. The texture repeats u times per Halo point and scrolls by its animation rate; Halo drops points at a rate, so with the carrier's speed (world units per second) a repeat is a fixed distance along the trail that stays put as it grows, and without it the repeats spread over the trail's length. Points don't drift (Halo's point velocity and physics aren't applied).
	public static void Add( ContrailDefinition contrail, bool additive, GameObject go, Material material = null, float speed = 0 )
	{
		var keys = contrail.PointKeys();
		if ( keys.Count == 0 )
			return;

		var life = contrail.PointLife();
		var width = new Curve();
		var color = new Gradient();
		var fadeIn = contrail.PointRate > 0 ? Math.Clamp( 1 / contrail.PointRate / life, 0.01f, 0.5f ) : 0.01f;
		foreach ( var (age, w, c) in keys )
		{
			var t = Math.Clamp( age / life, 0, 1 );
			width.AddPoint( LinearFrame( t, w * MccMount.WorldScale ) );
			color.AddColor( t, new Color( Math.Clamp( c.X, 0, 1 ), Math.Clamp( c.Y, 0, 1 ), Math.Clamp( c.Z, 0, 1 ) ) );
			if ( t >= fadeIn || contrail.FirstPointUnfaded )
				color.AddAlpha( t, Math.Clamp( c.W, 0, 1 ) );
		}

		if ( !contrail.FirstPointUnfaded )
		{
			color.AddAlpha( 0, 0 );
			color.AddAlpha( fadeIn, Math.Clamp( contrail.ColorAt( fadeIn * life ).W, 0, 1 ) );
		}
		if ( !contrail.LastPointUnfaded )
			color.AddAlpha( 1, 0 );

		var trail = go.AddComponent<TrailRenderer>();
		trail.LifeTime = life;
		trail.MaxPoints = Math.Clamp( (int)MathF.Ceiling( life * 144 ) + 2, 8, 512 );
		trail.PointDistance = 4;
		trail.Width = width;
		trail.Color = color;
		trail.Opaque = false;
		trail.CastShadows = false;
		trail.BlendMode = additive ? BlendMode.Lighten : BlendMode.Normal;
		trail.Face = contrail.RenderType == ContrailRenderType.ViewerFacing ? SceneLineObject.FaceMode.Camera : SceneLineObject.FaceMode.Normal;
		if ( material is not null )
		{
			var repeats = contrail.TextureRepeats.X == 0 ? 1 : contrail.TextureRepeats.X;
			var worldSpace = speed > 0 && contrail.PointRate > 0;
			trail.Texturing = trail.Texturing with
			{
				Material = material,
				WorldSpace = worldSpace,
				UnitsPerTexture = worldSpace ? MathF.Max( speed / contrail.PointRate / MathF.Abs( repeats ) * MccMount.WorldScale, 0.01f ) : 10,
				Scale = worldSpace ? 1 : -contrail.RepeatsAlongTrail(),
				Scroll = contrail.TextureAnimation.X,
				TextureAddressMode = Sandbox.Rendering.TextureAddressMode.Wrap,
			};
		}
	}

	static Curve.Frame LinearFrame( float time, float value ) => new( time, value ) { Mode = Curve.HandleMode.Linear };
}
