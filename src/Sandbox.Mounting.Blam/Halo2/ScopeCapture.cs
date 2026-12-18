using System.Runtime.CompilerServices;
using Sandbox.Internal;
using Sandbox.Rendering;

namespace Sandbox.Mounting.Blam.Halo2;

// Renders the magnified centre view for Halo 2's texture_camera\scope shaders (the sniper rifle's scope screen).
// Uses a small RenderToTexture view with first-person viewmodels excluded so the weapon never clips into its own scope.
sealed class ScopeCapture : Component, Component.ExecuteInEditor, IPreRenderSubscriber {
	public const string FrameAttribute = "HaloScopeFrame";
	public const string HasFrameAttribute = "HaloHasScopeFrame";
	public const string SizeAttribute = "HaloScopeSize";

	// Matches Halo 2's sniper_rifle_scope_view 2:1 aspect at 2x its bitmap resolution.
	const int TargetWidth = 256;
	const int TargetHeight = 128;
	static readonly Vector2 DefaultScopeSize = new( 0.333f, 0.25f );
	static readonly TagSet ExcludeViewModels = new() { "viewmodel", "firstperson" };

	static readonly ConditionalWeakTable<Material, object> Materials = new();
	static readonly ConditionalWeakTable<Model, object> ModelUsesScope = new();
	static readonly object Yes = new(), No = new();

	// Marks a material whose shader draws texture_camera\scope.
	public static void Register( Material material ) {
		if ( material is null )
			return;

		Materials.AddOrUpdate( material, Yes );
		SceneWatcher.Watch( Feature );
	}

	static bool UsesScope( Material material ) => material is not null && Materials.TryGetValue( material, out _ );

	static bool UsesScope( Model model ) {
		if ( model is null || model.IsError )
			return false;

		if ( ModelUsesScope.TryGetValue( model, out var known ) )
			return known == Yes;

		var uses = false;
		foreach ( var material in model.Materials ) {
			if ( UsesScope( material ) ) {
				uses = true;
				break;
			}
		}

		ModelUsesScope.AddOrUpdate( model, uses ? Yes : No );
		return uses;
	}

	static bool UsesScope( ModelRenderer renderer ) {
		if ( !renderer.IsValid() )
			return false;

		if ( renderer.MaterialOverride is { } whole )
			return UsesScope( whole );

		if ( UsesScope( renderer.Model ) )
			return true;

		var materials = renderer.Materials;
		for ( var i = 0; i < materials.Count; i++ ) {
			if ( materials.HasOverride( i ) && UsesScope( materials.GetOverride( i ) ) )
				return true;
		}

		return false;
	}

	static bool AnyScope( Scene scene ) => scene.GetAllComponents<ModelRenderer>().Any( UsesScope );

	readonly List<ModelRenderer> _renderers = new();
	Texture _target;
	int _framesUntilRefresh;

	protected override void OnDisabled() => ClearAttributes();

	protected override void OnDestroy() {
		ClearAttributes();
		_target?.Dispose();
		_target = null;
	}

	void ClearAttributes() {
		for ( var i = 0; i < _renderers.Count; i++ ) {
			var renderer = _renderers[i];
			if ( renderer.IsValid() )
				renderer.Attributes.Set( HasFrameAttribute, 0f );
		}
	}

	void Refresh() {
		_renderers.Clear();
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() ) {
			if ( UsesScope( renderer ) )
				_renderers.Add( renderer );
		}

		_framesUntilRefresh = _renderers.Count > 0 ? 10 : 5;
	}

	protected override void OnPreRender() {
		if ( --_framesUntilRefresh <= 0 )
			Refresh();

		if ( _renderers.Count == 0 )
			return;

		var camera = SceneCameras.Main( Scene );
		if ( camera is null || camera.ScreenRect.Size.x < 1 || camera.ScreenRect.Size.y < 1 )
			return;

		var frustum = camera.GetFrustum();
		var anyVisible = false;
		for ( var i = 0; i < _renderers.Count; i++ ) {
			var renderer = _renderers[i];
			if ( !renderer.IsValid() || !renderer.Enabled || !renderer.GameObject.Active || renderer.SceneObject is not { } so || !so.IsValid() || !so.RenderingEnabled )
				continue;

			if ( renderer.RenderOptions.Overlay || frustum.IsInside( renderer.Bounds, true ) ) {
				anyVisible = true;
				break;
			}
		}

		if ( !anyVisible )
			return;

		_target ??= Texture.CreateRenderTarget( "halo2 scope", ImageFormat.RGBA16161616F, new Vector2( TargetWidth, TargetHeight ) );

		var sizeAttr = Scene.RenderAttributes.GetVector4( SizeAttribute, new Vector4( DefaultScopeSize.x, DefaultScopeSize.y, 0, 0 ) );
		var scopeW = sizeAttr.x > 0.01f ? sizeAttr.x : DefaultScopeSize.x;
		var scopeH = sizeAttr.y > 0.01f ? sizeAttr.y : DefaultScopeSize.y;

		// Scale the main camera's projection by 1 / FirstPersonScopeSize so the render target frames the exact sub-rectangle Halo 2 crops.
		System.Numerics.Matrix4x4 projection = camera.ProjectionMatrix;
		projection.M11 /= scopeW;
		projection.M22 /= scopeH;

		// The camera's post-process command lists (motion blur, bloom, sun glare) run in RenderToTexture whatever ViewSetup says; only EnablePostProcessing keeps them out.
		// Suppress Halo stage draws (sky gamma, flares) and flare visibility blits so the small scope RTT doesn't re-run them.
		var post = camera.EnablePostProcessing;
		camera.EnablePostProcessing = false;
		var rendered = false;
		try {
			var setup = new ViewSetup {
				Transform = camera.WorldTransform,
				ProjectionMatrix = projection,
				ExcludeTags = ExcludeViewModels,
				EnablePostprocessing = false,
				EnableUI = false,
				EnableDebugOverlays = false,
			};
			FlareVisibility.Without( Scene, () => HaloStageDraws.Without( camera, () => rendered = camera.RenderToTexture( _target, setup ) ) );
		}
		finally {
			camera.EnablePostProcessing = post;
		}

		for ( var i = 0; i < _renderers.Count; i++ ) {
			var renderer = _renderers[i];
			if ( !renderer.IsValid() )
				continue;

			if ( rendered )
				renderer.Attributes.Set( FrameAttribute, _target );
			renderer.Attributes.Set( HasFrameAttribute, rendered ? 1f : 0f );
		}
	}

	static readonly SceneFeature Feature = SceneFeature.Of<ScopeCapture>( "halo2 scope capture", typeof( Halo2Mount ), AnyScope, "Couldn't add the Halo 2 scope capture" );
}
