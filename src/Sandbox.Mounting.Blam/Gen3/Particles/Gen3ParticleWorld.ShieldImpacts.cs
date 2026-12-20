using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// Reach shield impacts (shit): extruded plasma and Fresnel edge shell drawn over the affected object while an effect event or hit flash runs.
sealed partial class Gen3ParticleWorld
{
	const int MaxShieldImpacts = 32;
	const string ShieldOverlayName = "reach_shield_impact_overlay";

	sealed class ShieldImpactInstance
	{
		public EffectInstance Effect;
		public int Event;
		public int Part;
		public Gen3ShieldImpactPart Definition;
		public Vector3 HitPosition;
		public float EventAge;
		public float Elapsed;
		public float MinLifetime;
		public bool ActiveThisTick;
		public readonly List<(ModelRenderer Target, ModelRenderer Overlay)> Overlays = new();
		public ModelRenderer FallbackSphere;
	}

	readonly List<ShieldImpactInstance> _shieldImpacts = new();
	readonly Dictionary<(EffectInstance Effect, int Event, int Part), ShieldImpactInstance> _shieldImpactsByKey = new();

	void ShowShieldImpacts( EffectInstance effect, EventRun run, float age )
	{
		var ev = effect.Definition.Events[run.Event];
		if ( ev.ShieldImpacts is not { Length: > 0 } )
			return;

		var firstPerson = effect.Definition.FirstPerson;
		for ( var p = 0; p < ev.ShieldImpacts.Length; p++ )
		{
			var part = ev.ShieldImpacts[p];
			var tag = part.Tag;
			if ( firstPerson && !tag.RenderFirstPerson && !tag.RenderAlways )
				continue;
			if ( !firstPerson && tag.DontRenderThirdPerson )
				continue;

			var key = (effect, run.Event, p);
			if ( !_shieldImpactsByKey.TryGetValue( key, out var instance ) )
			{
				if ( _shieldImpacts.Count >= MaxShieldImpacts )
					RemoveShieldImpactAt( 0 );

				var hitPos = ResolveShieldHitPosition( effect, part );
				var hitDuration = tag.HitTime > 1e-3f && tag.HitTime < 100f ? Math.Clamp( 1f / tag.HitTime, 0.05f, 1.5f ) : 0f;
				instance = new ShieldImpactInstance
				{
					Effect = effect,
					Event = run.Event,
					Part = p,
					Definition = part,
					HitPosition = hitPos,
					MinLifetime = hitDuration,
				};
				AttachShieldOverlays( instance, effect, firstPerson );
				_shieldImpacts.Add( instance );
				_shieldImpactsByKey[key] = instance;
			}

			instance.EventAge = age;
			instance.ActiveThisTick = true;
		}
	}

	Vector3 ResolveShieldHitPosition( EffectInstance effect, Gen3ShieldImpactPart part )
	{
		var loc = part.Location >= 0 && part.Location < effect.Locations.Length ? part.Location : 0;
		var places = effect.Locations[loc];
		if ( places.Count > 0 && places[0].Valid )
		{
			var (pos, rot) = places[0].Frame;
			if ( part.Offset != Vector3.Zero )
				pos += rot * part.Offset;
			return pos * Units;
		}
		return effect.Root.IsValid() ? effect.Root.WorldPosition : effect.Fixed.Position * Units;
	}

	void AttachShieldOverlays( ShieldImpactInstance instance, EffectInstance effect, bool firstPerson )
	{
		var material = instance.Definition.Material;
		if ( material is null || Scene is null || !Scene.IsValid() )
			return;

		var targets = FindShieldTargets( effect, instance.HitPosition, firstPerson );
		using ( Scene.Push() )
		{
			foreach ( var target in targets )
			{
				if ( !target.IsValid() || target.Model is null || target.Model.IsError )
					continue;

				var go = new GameObject( true, ShieldOverlayName );
				go.Flags |= GameObjectFlags.Hidden | GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				go.SetParent( target.GameObject, false );
				go.LocalPosition = Vector3.Zero;
				go.LocalRotation = Rotation.Identity;
				go.LocalScale = Vector3.One;
				if ( !firstPerson && target.GameObject.Tags.Has( "firstperson-hidden" ) )
					go.Tags.Add( "firstperson-hidden" );

				ModelRenderer overlay;
				if ( target is SkinnedModelRenderer skinned )
				{
					var s = go.AddComponent<SkinnedModelRenderer>();
					s.Model = skinned.Model;
					s.BoneMergeTarget = skinned;
					overlay = s;
				}
				else
				{
					var m = go.AddComponent<ModelRenderer>();
					m.Model = target.Model;
					overlay = m;
				}

				overlay.MaterialOverride = material;
				overlay.RenderType = ModelRenderer.ShadowRenderType.Off;
				overlay.RenderOptions.Overlay = firstPerson;
				overlay.RenderOptions.Game = !firstPerson;
				instance.Overlays.Add( (target, overlay) );
			}

			// Detached standalone shield impact with no carrier model in range: draw a soft shield sphere at the hit point.
			if ( instance.Overlays.Count == 0 && !firstPerson )
			{
				var go = new GameObject( true, ShieldOverlayName );
				go.Flags |= GameObjectFlags.Hidden | GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				go.WorldPosition = instance.HitPosition;
				var sphere = go.AddComponent<ModelRenderer>();
				sphere.Model = Model.Sphere;
				sphere.MaterialOverride = material;
				sphere.RenderType = ModelRenderer.ShadowRenderType.Off;
				instance.FallbackSphere = sphere;
			}
		}
	}

	List<ModelRenderer> FindShieldTargets( EffectInstance effect, Vector3 hitPosition, bool firstPerson )
	{
		var results = new List<ModelRenderer>();
		if ( effect.Root.IsValid() )
		{
			// Walk up from the effect root to its carrier object (player biped, hologram decoy, drop shield dome, or vehicle).
			for ( var carrier = effect.Root.Parent; carrier.IsValid(); carrier = carrier.Parent )
			{
				CollectTargetRenderers( carrier, firstPerson, results );
				if ( results.Count > 0 )
					return results;
			}
		}

		// Detached effect (e.g. unparented shield pop or hit): find the nearest dynamic model whose bounds touch the hit point.
		if ( !firstPerson && Scene is not null && Scene.IsValid() )
		{
			var pad = 0.5f * Units;
			ModelRenderer best = null;
			var bestDistSq = (1.5f * Units) * (1.5f * Units);
			foreach ( var r in Scene.GetAllComponents<ModelRenderer>() )
			{
				if ( !IsValidShieldTarget( r, firstPerson: false ) )
					continue;
				if ( r.GameObject.Tags.Has( "world" ) || r.GameObject.Tags.Has( "sky" ) )
					continue;
				var bounds = r.Bounds;
				if ( bounds.Size.LengthSquared < 1f || bounds.Size.LengthSquared > (40f * Units) * (40f * Units) )
					continue;
				var expanded = new BBox( bounds.Mins - new Vector3( pad ), bounds.Maxs + new Vector3( pad ) );
				if ( !expanded.Contains( hitPosition ) )
					continue;
				var dSq = (bounds.Center - hitPosition).LengthSquared;
				if ( dSq < bestDistSq )
				{
					bestDistSq = dSq;
					best = r;
				}
			}
			if ( best is not null )
				results.Add( best );
		}

		return results;
	}

	static void CollectTargetRenderers( GameObject carrier, bool firstPerson, List<ModelRenderer> results )
	{
		foreach ( var r in carrier.GetComponentsInChildren<ModelRenderer>( includeDisabled: false, includeSelf: true ) )
		{
			if ( IsValidShieldTarget( r, firstPerson ) )
				results.Add( r );
		}
	}

	static bool IsValidShieldTarget( ModelRenderer r, bool firstPerson )
	{
		if ( !r.IsValid() || !r.Enabled || r.Model is null || r.Model.IsError )
			return false;
		if ( r.GameObject.Name == ShieldOverlayName )
			return false;
		if ( (r.GameObject.Flags & GameObjectFlags.Hidden) != 0 && !firstPerson )
			return false;
		if ( firstPerson && !r.RenderOptions.Overlay )
			return false;
		if ( !firstPerson && r.RenderOptions.Overlay && !r.RenderOptions.Game )
			return false;
		return true;
	}

	void UpdateShieldImpacts( float dt )
	{
		for ( var i = _shieldImpacts.Count - 1; i >= 0; i-- )
		{
			var s = _shieldImpacts[i];
			s.Elapsed += dt;
			var stillRunning = s.ActiveThisTick || s.Elapsed < s.MinLifetime;
			s.ActiveThisTick = false;
			if ( !stillRunning || (s.Overlays.Count > 0 && !s.Overlays.Any( o => o.Target.IsValid() && o.Overlay.IsValid() )) )
				RemoveShieldImpactAt( i );
		}
	}

	void SnapshotShieldImpacts()
	{
		if ( _shieldImpacts.Count == 0 || Scene is null || !Scene.IsValid() )
			return;

		var sceneAttrs = Scene.RenderAttributes;
		var hdr = sceneAttrs.GetFloat( Gen3PostFx.HdrAttribute );
		var state = sceneAttrs.GetFloat( Gen3PostFx.StateAttribute, -1f );
		var exposureStops = sceneAttrs.GetFloat( "Halo3SceneExposureStops", LightmapBrightness.DefaultExposureStops );

		foreach ( var s in _shieldImpacts )
		{
			var def = s.Definition;
			var tag = def.Tag;
			var firstPerson = s.Effect?.Definition.FirstPerson ?? false;
			var age = Math.Clamp( s.EventAge, 0f, 1f );
			var hitAge = tag.HitTime > 1e-4f ? Math.Clamp( s.Elapsed * tag.HitTime, 0f, 1f ) : 1f;
			var vitality = Math.Clamp( s.Effect?.A ?? 1f, 0f, 1f );
			var intensity = Math.Clamp( s.Effect?.B ?? 1f, 0f, 1f );

			float EvalInput( string variable, float defaultVal ) => variable switch
			{
				"event_time" => age,
				"hit_time" => hitAge,
				"shield_vitality" or "active_shield_vitality" or "active_shield_vitality_" or "shield_strength" => vitality,
				"shield_intensity" or "recent_shield_intensity" or "current_shield_damage" or "recent_shield_damage" => intensity,
				"" => defaultVal,
				_ => defaultVal,
			};

			float EvalScalar( ShieldImpactFunction fn, float defaultInput, float fallback ) =>
				fn.EvaluateScalar( EvalInput( fn.InputVariable, defaultInput ), EvalInput( fn.RangeVariable, 0.5f ), fallback );

			System.Numerics.Vector3 EvalColor( ShieldImpactFunction fn, float defaultInput ) =>
				fn.EvaluateColor( EvalInput( fn.InputVariable, defaultInput ), EvalInput( fn.RangeVariable, 0.5f ) );

			var edgeGlowCol = EvalColor( tag.EdgeGlowColor, age );
			var edgeGlowInt = EvalScalar( tag.EdgeGlowIntensity, age, 0f );
			var plCtrCol = EvalColor( tag.PlasmaCenterColor, age );
			var plCtrInt = EvalScalar( tag.PlasmaCenterIntensity, age, 0f );
			var plEdgCol = EvalColor( tag.PlasmaEdgeColor, age );
			var plEdgInt = EvalScalar( tag.PlasmaEdgeIntensity, age, 0f );
			var extrude = EvalScalar( tag.ExtrusionAmount, age, 0.01f );
			var oscAmp = EvalScalar( tag.OscillationAmplitude, age, 0f );
			var hitCol = EvalColor( tag.HitColor, hitAge );
			var hitRad = MathF.Max( EvalScalar( tag.HitRadius, hitAge, 0.1f ), 0.01f );

			var edgeGlow = new Vector4( edgeGlowCol.X * edgeGlowInt, edgeGlowCol.Y * edgeGlowInt, edgeGlowCol.Z * edgeGlowInt, 1f );
			var plCtr = new Vector4( plCtrCol.X * plCtrInt, plCtrCol.Y * plCtrInt, plCtrCol.Z * plCtrInt, 1f );
			var plEdg = new Vector4( plEdgCol.X * plEdgInt, plEdgCol.Y * plEdgInt, plEdgCol.Z * plEdgInt, 1f );
			var plDelta = plEdg - plCtr;
			var impactColor = new Vector4( hitCol.X, hitCol.Y, hitCol.Z, 1f );

			var scroll = _gameTime * tag.ScrollSpeed;
			var plasmaOffsets = new Vector4( scroll, scroll * 0.7f, scroll * 0.8f, scroll * 1.1f );
			var oscScroll = _gameTime * tag.OscillationScrollSpeed;
			var oscOffsets = new Vector4( oscScroll, oscScroll * 0.7f, -oscScroll * 0.8f, oscScroll * 1.1f );

			def.OscillationTexture0?.MarkUsed( 65535 );
			def.OscillationTexture1?.MarkUsed( 65535 );
			var oscIdx0 = def.OscillationTexture0 is { IsError: false } t0 ? (float)t0.Index : -1f;
			var oscIdx1 = def.OscillationTexture1 is { IsError: false } t1 ? (float)t1.Index : -1f;

			void Apply( RenderAttributes a )
			{
				a.Set( "ReachShieldVertexParams", new Vector4( extrude, 0f, oscAmp, tag.OscillationTilingScale ) );
				a.Set( "ReachShieldOscOffset", oscOffsets );
				a.Set( "ReachShieldOscTex0", oscIdx0 );
				a.Set( "ReachShieldOscTex1", oscIdx1 );
				a.Set( "ReachShieldImpactPosRadius", new Vector4( s.HitPosition.x, s.HitPosition.y, s.HitPosition.z, hitRad ) );
				a.Set( "ReachShieldImpactColor", impactColor );
				a.Set( "ReachShieldPlasmaOffsets", plasmaOffsets );
				a.Set( "ReachShieldEdgeGlow", edgeGlow );
				a.Set( "ReachShieldPlasmaColor", plCtr );
				a.Set( "ReachShieldPlasmaEdgeDelta", plDelta );
				a.Set( "ReachShieldEdgeScales", new Vector4( tag.EdgeScales.X, tag.EdgeScales.Y, tag.EdgeScales.Z, tag.EdgeScales.W ) );
				a.Set( "ReachShieldEdgeOffsets", new Vector4( tag.EdgeOffsets.X, tag.EdgeOffsets.Y, tag.EdgeOffsets.Z, tag.EdgeOffsets.W ) );
				a.Set( "ReachShieldPlasmaScales", new Vector4( tag.PlasmaScales.X, tag.PlasmaScales.Y, tag.PlasmaScales.Z, tag.PlasmaScales.W ) );
				a.Set( "ReachShieldDepthFadeParams", new Vector4( tag.DepthFadeParams.X, tag.DepthFadeParams.Y, tag.DepthFadeParams.Z, tag.DepthFadeParams.W ) );
				a.Set( Gen3PostFx.HdrAttribute, hdr );
				a.Set( Gen3PostFx.StateAttribute, state );
				a.Set( "Halo3SceneExposureStops", exposureStops );
				a.Set( "HaloOverlay", firstPerson ? 1f : 0f );
			}

			foreach ( var (target, overlay) in s.Overlays )
			{
				if ( !overlay.IsValid() )
					continue;
				overlay.Enabled = target.IsValid() && target.Enabled;
				if ( overlay.Enabled )
					Apply( overlay.Attributes );
			}

			if ( s.FallbackSphere.IsValid() )
			{
				s.FallbackSphere.WorldPosition = s.HitPosition;
				var scale = MathF.Max( hitRad, 0.25f ) * Units * 0.02f;
				s.FallbackSphere.WorldScale = new Vector3( scale );
				Apply( s.FallbackSphere.Attributes );
			}
		}
	}

	void RemoveShieldImpactAt( int index )
	{
		var s = _shieldImpacts[index];
		_shieldImpacts.RemoveAt( index );
		_shieldImpactsByKey.Remove( (s.Effect, s.Event, s.Part) );
		DestroyShieldImpact( s );
	}

	static void DestroyShieldImpact( ShieldImpactInstance s )
	{
		foreach ( var (_, overlay) in s.Overlays )
		{
			if ( overlay.IsValid() )
				overlay.GameObject.Destroy();
		}
		s.Overlays.Clear();
		if ( s.FallbackSphere.IsValid() )
			s.FallbackSphere.GameObject.Destroy();
		s.FallbackSphere = null;
	}

	void ClearShieldImpacts()
	{
		foreach ( var s in _shieldImpacts )
			DestroyShieldImpact( s );
		_shieldImpacts.Clear();
		_shieldImpactsByKey.Clear();
	}
}
