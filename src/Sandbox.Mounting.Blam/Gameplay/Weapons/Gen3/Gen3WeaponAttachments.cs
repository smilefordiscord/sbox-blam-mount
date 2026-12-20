using System;
using System.Collections.Generic;
using Blam.Gen3.Tags;
using Halo2.Combat;
using Halo2.Data;
using HaloShared;
using Sandbox.Mounting.Blam;
using Sandbox.Mounting.Blam.Gen3;

namespace HaloWeapons;

// Drives Halo 3 weapon object attachments (weap +0xBC) and object-function-driven ShaderOverlays
// from weap +0xAC ObjectFunctions:
// - looping weapon sounds (SMG fire loop, Sentinel Beam, Flamethrower, Spartan Laser & Plasma Pistol charge, Energy Sword hum, Beam Rifle overheat, Turret spin)
// - weapon effects (Energy Sword blade_activate/blade_on, Plasma Pistol/Spartan Laser charging, Hammer glow, Flamethrower pilot)
// - dynamic lights (Energy Sword blade_on.ligh)
// - shader overlays (Energy Sword blade_activate/weapon_battery_empty/stowed, heat/charge glow)
internal sealed class Gen3WeaponAttachments
{
	sealed class Entry
	{
		public Gen3CombatData.WeaponAttachmentDef Def;
		public LightTag LightTag;
		public Gen3SoundPlayer.ActiveLoop Loop;
		public GameObject Effect;
		public GameObject Controls;
		public GameObject LightObj;
		public PointLight Light;
		public bool WasActive;
		public bool Placed;
	}

	readonly Gen3CombatData _data;
	readonly string _weaponPath;
	readonly ObjectFunctionSet _functions;
	readonly ObjectFunctionInterpolation _interpolation = new();
	readonly Entry[] _entries;
	readonly object _soundSource;
	readonly bool _firstPerson;
	readonly bool _localSound;
	readonly int _dualPan;
	Gen3ShaderFunctions _shaderFunctions;
	Inputs _lastInput;
	bool _hasInput;

	public string WeaponPath => _weaponPath;

	public Gen3WeaponAttachments( Gen3CombatData data, string weaponPath, object soundSource, bool firstPerson, int dualPan, bool? localSound = null )
	{
		_data = data;
		_weaponPath = weaponPath;
		_soundSource = soundSource;
		_firstPerson = firstPerson;
		_localSound = localSound ?? firstPerson;
		_dualPan = dualPan;
		_functions = data?.WeaponFunctions( weaponPath );
		var defs = data?.WeaponAttachments( weaponPath ) ?? [];
		_entries = new Entry[defs.Length];
		for ( var i = 0; i < defs.Length; i++ )
			_entries[i] = new Entry {
				Def = defs[i],
				LightTag = defs[i].Kind == "ligh" ? data?.Light( defs[i].Tag ) : null
			};
	}

	public readonly record struct Inputs(
		float PrimaryFiring,
		bool DualWielding,
		bool IsLeft,
		bool TriggerDown,
		float Ammunition,
		float Charge,
		float Heat,
		float Age,
		bool Overheated,
		float SinceReadied,
		float TurnOnTime,
		bool Stowed = false,
		bool Venting = false,
		float VentingTime = 0f,
		float PrimaryRateOfFire = 0f,
		bool TetherActive = false,
		bool TetherArmed = false );

	internal float Evaluate( string name, in Inputs input )
	{
		if ( string.IsNullOrEmpty( name ) ) return 1f;
		var i = input;
		float? ReadInput( string id ) => id.ToLowerInvariant() switch
		{
			"primary_firing" => i.PrimaryFiring,
			"primary_rate_of_fire" => i.PrimaryRateOfFire,
			"primary_barrel_firing_single" => !i.DualWielding ? i.PrimaryFiring : 0f,
			"primary_barrel_firing_dual_left" => i.DualWielding && i.IsLeft ? i.PrimaryFiring : 0f,
			"primary_barrel_firing_dual_right" => i.DualWielding && !i.IsLeft ? i.PrimaryFiring : 0f,
			"primary_trigger_down" => i.TriggerDown ? 1f : 0f,
			"primary_ammunition" => i.Ammunition,
			"primary_charged" => i.Charge,
			"primary_charged_with_cooldown" => i.Charge,
			"tether_indicator" => i.TetherActive ? 1f : 0f,
			"tether_trigger" => i.TetherArmed ? 1f : 0f,
			"overheated" => i.Overheated ? 1f : 0f,
			"is_venting" => i.Venting ? 1f : 0f,
			"venting_time" => i.VentingTime,
			"heat" => i.Heat,
			"age" => i.Age,
			"weapon_battery_empty" => i.Age >= 0.9999f ? 1f : 0f,
			"electrical_power" => i.Age < 0.9999f ? 1f : 0f,
			"ready" => i.Stowed ? 0f : 1f,
			"alive" => 1f,
			"stowed" => i.Stowed ? 1f : 0f,
			"turned_on" => !i.Stowed && i.Age < 0.9999f
				? (i.TurnOnTime > 0 ? Math.Clamp( i.SinceReadied / i.TurnOnTime, 0f, 1f ) : 1f) : 0f,
			"turning_on" => !i.Stowed && i.Age < 0.9999f && i.TurnOnTime > 0 && i.SinceReadied < i.TurnOnTime
				? Math.Clamp( i.SinceReadied / i.TurnOnTime, 0f, 1f ) : 0f,
			"active_camouflage" => 0f,
			_ => null,
		};
		_interpolation.Time = Time.Now;
		return _functions is not null ? Math.Clamp( _functions.Value( name, ReadInput, _interpolation ), 0f, 1f ) : (ReadInput( name ) ?? 0f);
	}

	void BindShaderFunctions( ModelRenderer visualRenderer )
	{
		if ( ReferenceEquals( _shaderFunctions?.Renderer, visualRenderer ) ) return;
		_shaderFunctions?.Dispose();
		_shaderFunctions = visualRenderer.IsValid() ? new Gen3ShaderFunctions( visualRenderer ) : null;
	}

	public void Update( in Inputs input, Vector3 fallbackPos, Vector3 fallbackForward, ModelRenderer visualRenderer, GameObject soundFollow,
		bool visualsEnabled = true, bool audioEnabled = true, PlayerController owner = null )
	{
		if ( Application.IsDedicatedServer ) return;
		_lastInput = input;
		_hasInput = true;

		if ( visualRenderer.IsValid() )
		{
			BindShaderFunctions( visualRenderer );
			var copy = input;
			_shaderFunctions?.Update( name => Evaluate( name, copy ), Time.Now );
		}

		for ( var i = 0; i < _entries.Length; i++ )
		{
			var e = _entries[i];
			var primary = Evaluate( e.Def.PrimaryScale, input );
			var secondary = string.IsNullOrEmpty( e.Def.SecondaryScale ) ? 1f : Evaluate( e.Def.SecondaryScale, input );
			var active = primary > 0.001f;

			if ( e.Def.Kind == "lsnd" )
			{
				if ( active && audioEnabled )
				{
					var pos = MarkerPos( visualRenderer, e.Def.Marker, fallbackPos );
					if ( e.Loop is null || !e.Loop.IsActive )
						e.Loop = Gen3SoundPlayer.StartLoop( _data.Game, e.Def.Tag, pos, _localSound, _soundSource, _dualPan, soundFollow );
					e.Loop?.Update( pos, primary );
				}
				else if ( e.Loop is not null )
				{
					e.Loop.Stop( fallbackPos, playEnd: audioEnabled );
					e.Loop = null;
				}
			}
			else if ( e.Def.Kind == "effe" )
			{
				var oneShot = e.Def.PrimaryScale.Contains( "turning_on", StringComparison.OrdinalIgnoreCase );
				if ( active && visualsEnabled && visualRenderer.IsValid() )
				{
					var marker = MarkerObj( visualRenderer, e.Def.Marker );
					var pos = marker.IsValid() ? marker.WorldPosition : fallbackPos;
					var fwd = marker.IsValid() ? marker.WorldRotation.Forward : fallbackForward;
					if ( oneShot )
					{
						if ( !e.WasActive )
						{
							if ( e.Effect.IsValid() ) e.Effect.Destroy();
							e.Effect = Gen3Weapon.Play( _data.Game, e.Def.Tag, pos, fwd, firstPerson: _firstPerson, localSound: _localSound, dualPan: _dualPan, source: _soundSource, owner: owner );
							e.Placed = false;
							if ( e.Effect.IsValid() )
							{
								if ( !audioEnabled ) e.Effect.Tags.Add( Gen3ParticleEffects.MuteSoundsTag );
								PlaceEffect( e, visualRenderer, fallbackPos, fallbackForward );
							}
						}
						else if ( e.Effect.IsValid() )
						{
							PlaceEffect( e, visualRenderer, fallbackPos, fallbackForward );
						}
					}
					else
					{
						if ( !e.Effect.IsValid() )
						{
							e.Effect = Gen3Weapon.Play( _data.Game, e.Def.Tag, pos, fwd, looping: true, firstPerson: _firstPerson, localSound: _localSound, dualPan: _dualPan, source: _soundSource, owner: owner );
							e.Controls = e.Effect.IsValid() ? EffectControls.Find( e.Effect, Gen3ParticleEffects.ControlsName ) : null;
							e.Placed = false;
							if ( e.Effect.IsValid() && !audioEnabled )
								e.Effect.Tags.Add( Gen3ParticleEffects.MuteSoundsTag );
						}
						if ( e.Effect.IsValid() )
						{
							PlaceEffect( e, visualRenderer, fallbackPos, fallbackForward );
							if ( e.Controls.IsValid() )
								e.Controls.LocalPosition = new Vector3( primary, secondary, 0f );
						}
					}
				}
				else if ( (!visualsEnabled || !oneShot) && e.Effect.IsValid() )
				{
					e.Effect.Destroy();
					e.Effect = null;
					e.Controls = null;
					e.Placed = false;
				}
				else if ( oneShot && visualsEnabled && visualRenderer.IsValid() && e.Effect.IsValid() )
				{
					PlaceEffect( e, visualRenderer, fallbackPos, fallbackForward );
				}
			}
			else if ( e.Def.Kind == "ligh" && e.LightTag is { } lightTag )
			{
				if ( active && visualsEnabled && visualRenderer.IsValid() && visualRenderer.Scene is { } scene )
				{
					if ( !e.LightObj.IsValid() )
					{
						e.LightObj = scene.CreateLocalObject( "halo3 weapon light" );
						e.LightObj.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
						e.Light = e.LightObj.AddComponent<PointLight>();
						e.Light.Shadows = false;
						e.Light.Attenuation = 1f;
					}
					var pos = MarkerPos( visualRenderer, e.Def.Marker, fallbackPos );
					e.LightObj.WorldPosition = pos;
					var (rgb, intensity) = lightTag.At( primary );
					e.Light.Radius = MathF.Max( 16f, WorldUnits.ToInches( lightTag.MaxDistance ) );
					e.Light.LightColor = new Color( rgb.X, rgb.Y, rgb.Z ) * (intensity * primary);
				}
				else if ( e.LightObj.IsValid() )
				{
					e.LightObj.Destroy();
					e.LightObj = null;
					e.Light = null;
				}
			}

			e.WasActive = active;
		}
	}

	// Called every render frame after viewmodel/worldmodel posing so local particles & lights track at full framerate.
	public void Follow( ModelRenderer visualRenderer, Vector3 fallbackPos, Vector3 fallbackForward )
	{
		if ( Application.IsDedicatedServer || !visualRenderer.IsValid() ) return;

		if ( _hasInput )
		{
			BindShaderFunctions( visualRenderer );
			var copy = _lastInput;
			_shaderFunctions?.Update( name => Evaluate( name, copy ), Time.Now );
		}

		for ( var i = 0; i < _entries.Length; i++ )
		{
			var e = _entries[i];
			if ( e.Effect.IsValid() )
				PlaceEffect( e, visualRenderer, fallbackPos, fallbackForward );
			if ( e.LightObj.IsValid() )
				e.LightObj.WorldPosition = MarkerPos( visualRenderer, e.Def.Marker, fallbackPos );
		}
	}

	static void PlaceEffect( Entry e, ModelRenderer visualRenderer, Vector3 fallbackPos, Vector3 fallbackForward )
	{
		var marker = MarkerObj( visualRenderer, e.Def.Marker );
		var pos = marker.IsValid() ? marker.WorldPosition : fallbackPos;
		var rot = marker.IsValid() ? marker.WorldRotation
			: Rotation.LookAt( fallbackForward.LengthSquared > 0.0001f ? fallbackForward : Vector3.Forward );
		e.Effect.WorldPosition = pos;
		e.Effect.WorldRotation = rot;
		e.Effect.Transform.ClearInterpolation();
		GameObject ResolveMarker( string name ) => visualRenderer.IsValid() ? visualRenderer.GetAttachmentObject( name ) : null;
		if ( !e.Placed )
		{
			EffectLocations.Place( e.Effect, ResolveMarker, '_' );
			e.Placed = true;
		}
		else
		{
			EffectLocations.Follow( e.Effect, ResolveMarker, '_' );
		}
	}

	static GameObject MarkerObj( ModelRenderer renderer, string marker ) =>
		renderer.IsValid() && !string.IsNullOrEmpty( marker ) ? renderer.GetAttachmentObject( marker ) : null;

	static Vector3 MarkerPos( ModelRenderer renderer, string marker, Vector3 fallback ) =>
		MarkerObj( renderer, marker ) is { } go && go.IsValid() ? go.WorldPosition : fallback;

	public void Stop( Vector3 position, bool playEnd = true )
	{
		for ( var i = 0; i < _entries.Length; i++ )
		{
			var e = _entries[i];
			if ( e.Loop is not null )
			{
				e.Loop.Stop( position, playEnd );
				e.Loop = null;
			}
			if ( e.Effect.IsValid() )
			{
				e.Effect.Destroy();
				e.Effect = null;
				e.Controls = null;
			}
			e.Placed = false;
			if ( e.LightObj.IsValid() )
			{
				e.LightObj.Destroy();
				e.LightObj = null;
				e.Light = null;
			}
			e.WasActive = false;
		}
		_shaderFunctions?.Dispose();
		_shaderFunctions = null;
	}
}
