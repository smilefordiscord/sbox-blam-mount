using System.Runtime.CompilerServices;
using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// An object whose lighting ray meets another lit Halo object before the level takes that object's light (ObjectHitLighting), like a Spartan on a crate.
static class Gen3ObjectHits
{
	// The light a lit Halo object renderer has now; Coefficients stays null until it's lit.
	public sealed class Light
	{
		public System.Numerics.Vector3[] Coefficients;
		public System.Numerics.Vector3 DominantDirection, DominantIntensity;

		public LightProbe Probe() => Coefficients is null ? null : new LightProbe( DominantDirection, DominantIntensity, (System.Numerics.Vector3[])Coefficients.Clone() );
	}

	static readonly ConditionalWeakTable<ModelRenderer, Light> Lights = new();
	static readonly ConditionalWeakTable<CacheFile, Dictionary<string, (System.Numerics.Vector3 Position, float Transfer)[]>> Samples = new();

	// A renderer's light, created empty the first time.
	public static Light Of( ModelRenderer renderer ) => Lights.GetValue( renderer, static _ => new Light() );

	// Records a placed object's renderer's probe.
	public static void Set( ModelRenderer renderer, LightProbe probe )
	{
		if ( renderer is null || probe is null )
			return;
		var light = Of( renderer );
		light.Coefficients = probe.Coefficients;
		light.DominantDirection = probe.DominantDirection;
		light.DominantIntensity = probe.DominantIntensity;
	}

	// The light from the lit object the ray (top of the sphere down 10 x max(r, 0.4)) meets first, skipping self and its ancestors; null for the level or nothing.
	public static LightProbe Probe( Scene scene, CacheFile cache, LightmapSampler sampler, GameObject self, System.Numerics.Vector3 center, float radius )
	{
		if ( scene is null || sampler is null || self is null )
			return null;
		radius = MathF.Max( radius, 0.05f );
		var top = center + new System.Numerics.Vector3( 0, 0, radius );
		var from = new Vector3( top.X, top.Y, top.Z ) * Halo3Mount.WorldScale;
		var to = from - Vector3.Up * (10 * MathF.Max( radius, 0.4f ) * Halo3Mount.WorldScale);
		foreach ( var hit in scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( self ).RunAll() )
		{
			if ( !hit.Hit || hit.GameObject is not { } go || IsAncestor( go, self ) )
				continue;
			if ( LitRenderer( go ) is not { } renderer || !Lights.TryGetValue( renderer, out var light ) || light.Probe() is not { } probe )
				return null;
			var local = renderer.WorldTransform.PointToLocal( hit.HitPosition ) / Halo3Mount.WorldScale;
			var samples = VolumeSamples( cache, renderer.Model?.ResourcePath );
			if ( samples.Length == 0 )
				return sampler.ObjectHit( probe, null );
			return ObjectHitLighting.Occlusion( samples, new System.Numerics.Vector3( local.x, local.y, local.z ) ) is { } occlusion ? sampler.ObjectHit( probe, occlusion ) : null;
		}
		return null;
	}

	static bool IsAncestor( GameObject go, GameObject of )
	{
		for ( var p = of.Parent; p is not null && p is not Scene; p = p.Parent )
		{
			if ( p == go )
				return true;
		}
		return false;
	}

	// The nearest renderer at or above a hit collider's object.
	static ModelRenderer LitRenderer( GameObject go )
	{
		for ( var g = go; g is not null && g is not Scene; g = g.Parent )
		{
			if ( g.GetComponent<ModelRenderer>() is { } renderer )
				return renderer;
		}
		return null;
	}

	// The volume samples of a mounted object model (mount://<game>/<hlmt path>.vmdl), empty if it has none.
	static (System.Numerics.Vector3 Position, float Transfer)[] VolumeSamples( CacheFile cache, string modelPath )
	{
		if ( cache is null || string.IsNullOrEmpty( modelPath ) )
			return [];
		var byPath = Samples.GetValue( cache, static _ => new Dictionary<string, (System.Numerics.Vector3, float)[]>( StringComparer.OrdinalIgnoreCase ) );
		lock ( byPath )
		{
			if ( byPath.TryGetValue( modelPath, out var known ) )
				return known;
			(System.Numerics.Vector3, float)[] samples = [];
			try
			{
				var prefix = $"mount://{cache.Game.Ident}/";
				if ( modelPath.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) && modelPath.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) )
				{
					var tagPath = modelPath[prefix.Length..^5].Replace( '/', '\\' );
					if ( cache.FindTag( tagPath, "hlmt" ) is { } hlmt && new ObjectModel( hlmt ).RenderModel is { Address: not 0 } mode )
						samples = new RenderModelTag( mode ).VolumeSamples();
				}
			}
			catch ( Exception )
			{
				// An unreadable render model counts as having no volume samples.
			}
			return byPath[modelPath] = samples;
		}
	}
}
