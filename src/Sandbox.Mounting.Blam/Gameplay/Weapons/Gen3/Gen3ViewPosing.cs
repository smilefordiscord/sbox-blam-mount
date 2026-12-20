using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo1.Tags;
using Halo2.Combat;
using Halo2.Data;
using HaloShared;
using Sandbox.Mounting.Blam.Gen3;

namespace HaloWeapons;

// Halo 3's idle fidget timer: after a random delay from matg player_information (default 15..45 s)
// while settled in idle, plays the weapon's "posing" animation unless skipped by FirstPersonSkipFraction.
internal sealed class Gen3IdleTimer
{
	const float DefaultIdleLower = 15f;
	const float DefaultIdleUpper = 45f;
	const float DefaultSkipFraction = 0.75f;

	short _ticksIdle;
	short _ticksUntilPose;

	public void Reset() => _ticksIdle = 0;

	public FirstPersonIdle.Change Tick( PlayerInformationTag player, FirstPersonSway sway, bool wantsFire, bool wantsGrenade, int zoomLevel, bool idle, bool posing )
	{
		if ( wantsFire || wantsGrenade || zoomLevel >= 0 || !sway.Settled )
		{
			_ticksIdle = 0;
			return posing ? FirstPersonIdle.Change.Idle : FirstPersonIdle.Change.None;
		}
		if ( !idle )
		{
			_ticksIdle = 0;
			return FirstPersonIdle.Change.None;
		}

		var bounds = player?.FirstPersonIdleTime;
		var lower = bounds is { Length: > 1 } && bounds[0] > 0 ? bounds[0] : DefaultIdleLower;
		var upper = bounds is { Length: > 1 } && bounds[1] >= lower ? bounds[1] : DefaultIdleUpper;
		var skip = bounds is { Length: > 1 } ? player.FirstPersonSkipFraction : DefaultSkipFraction;

		if ( _ticksUntilPose == 0 )
			_ticksUntilPose = (short)MathF.Round( Game.Random.Float( lower, upper ) * WorldUnits.TicksPerSecond );

		_ticksIdle++;
		if ( _ticksIdle > _ticksUntilPose )
		{
			_ticksUntilPose = 0;
			if ( Game.Random.Float() >= skip ) return FirstPersonIdle.Change.Pose;
		}
		return FirstPersonIdle.Change.None;
	}
}

// Halo 3's exact first_person_weapon_build_node_matrices procedural posing layer over Arms + Gun:
// base state animation -> moving overlay (walk bob) -> overcharged_jitter -> pitch_and_turn 2D blend screen
// -> 9-frame sway/pushback overlays -> ammunition overlay/replacement -> state cross-fade & jump blend
// -> gun root welded directly to the posed Spartan hand bone -> animated camera_control output.
internal sealed class Gen3FirstPersonPose
{
	public const float ShortBlend = 0.13333334f; // 4 ticks at 30 Hz (reload, melee, moving start)
	public const float LongBlend = 0.26666668f;  // 8 ticks at 30 Hz (standard k_standard_interpolation_time)

	readonly SkinnedModelRenderer _arms;
	readonly SkinnedModelRenderer _gun;
	readonly FirstPersonViews.ViewData _data;
	readonly bool _left;
	bool _dual;

	readonly List<(BoneCollection.Bone Bone, GameObject Object, int Parent)> _armsBones = new();
	readonly List<(BoneCollection.Bone Bone, GameObject Object, int Parent)> _gunBones = new();

	Transform[] _armsLast, _armsSnapshot, _armsJumped, _armsAnimWorld, _armsModel;
	Transform[] _gunLast, _gunSnapshot, _gunJumped, _gunAnimWorld, _gunModel;
	Transform _camLast = Transform.Zero, _camSnapshot = Transform.Zero, _camJumped = Transform.Zero;
	bool _camHasLast;

	int _interpIndex, _interpCount;
	long _jumpTick = -1;

	bool _movingActive;
	float _movingFrame, _movingStep;
	float _jitterFrame, _jitterStep;
	float[] _fnFrame, _fnStep, _fnWeight;

	bool _primed;
	int _misses;

	public bool Primed => _primed;
	public bool Failed { get; private set; }
	public Transform? CameraControl { get; private set; }

	// The final posed model-space transform of a weapon bone (including overlays, sway, blends and hand weld).
	public Transform? GunModelBone( int index ) =>
		_primed && _gunModel is not null && index >= 0 && index < _gunModel.Length ? _gunModel[index] : null;

	FirstPersonViews.OverlayBank Overlays => (_dual ? _data?.DualOverlays : null) ?? _data?.SingleOverlays;

	Gen3FirstPersonPose( SkinnedModelRenderer arms, SkinnedModelRenderer gun, FirstPersonViews.ViewData data, bool dual, bool left )
	{
		_arms = arms;
		_gun = gun;
		_data = data;
		_dual = dual;
		_left = left;
	}

	public static Gen3FirstPersonPose Create( SkinnedModelRenderer arms, SkinnedModelRenderer gun, FirstPersonViews.ViewData data, bool dual, bool left )
	{
		if ( !arms.IsValid() || !gun.IsValid() || arms.Model is null || gun.Model is null || data is null )
			return null;

		var pose = new Gen3FirstPersonPose( arms, gun, data, dual, left );
		if ( !CollectBones( arms, pose._armsBones ) || !CollectBones( gun, pose._gunBones ) )
			return null;

		var aCount = pose._armsBones.Count;
		var gCount = pose._gunBones.Count;
		pose._armsLast = new Transform[aCount];
		pose._armsSnapshot = new Transform[aCount];
		pose._armsJumped = new Transform[aCount];
		pose._armsAnimWorld = new Transform[aCount];
		pose._armsModel = new Transform[aCount];

		pose._gunLast = new Transform[gCount];
		pose._gunSnapshot = new Transform[gCount];
		pose._gunJumped = new Transform[gCount];
		pose._gunAnimWorld = new Transform[gCount];
		pose._gunModel = new Transform[gCount];

		foreach ( var b in pose._armsBones ) b.Object.Flags |= GameObjectFlags.ProceduralBone;
		foreach ( var b in pose._gunBones ) b.Object.Flags |= GameObjectFlags.ProceduralBone;
		return pose;
	}

	static bool CollectBones( SkinnedModelRenderer renderer, List<(BoneCollection.Bone, GameObject, int)> list )
	{
		renderer.CreateBoneObjects = true;
		var all = renderer.Model.Bones.AllBones.ToList();
		if ( all.Count == 0 ) return false;
		foreach ( var bone in all )
		{
			var go = renderer.GetBoneObject( bone.Index );
			if ( !go.IsValid() ) return false;
			list.Add( (bone, go, bone.Parent?.Index ?? -1) );
		}
		return true;
	}

	public static int BlendTicks( float seconds ) =>
		seconds <= 0 ? 0 : Math.Clamp( (int)MathF.Round( seconds * WorldUnits.TicksPerSecond ), 1, 127 ) - 1;

	public void SetDual( bool dual )
	{
		if ( _dual == dual ) return;
		_dual = dual;
		StartInterpolation( BlendTicks( LongBlend ) );
	}

	public void StartInterpolation( int ticks )
	{
		if ( ticks <= 0 || !_primed || ticks < _interpCount - _interpIndex ) return;
		Array.Copy( _armsLast, _armsSnapshot, _armsLast.Length );
		Array.Copy( _gunLast, _gunSnapshot, _gunLast.Length );
		_camSnapshot = _camHasLast ? _camLast : Transform.Zero;
		_interpIndex = 0;
		_interpCount = ticks;
	}

	public void CancelInterpolation() => _interpCount = 0;

	public void Jumped()
	{
		if ( !_primed ) return;
		Array.Copy( _armsLast, _armsJumped, _armsLast.Length );
		Array.Copy( _gunLast, _gunJumped, _gunLast.Length );
		_camJumped = _camHasLast ? _camLast : Transform.Zero;
		_jumpTick = HaloTick.Count;
	}

	public void ClearJump() => _jumpTick = -1;

	public void Hidden()
	{
		_primed = false;
		_interpCount = 0;
		CameraControl = null;
	}

	public void Tick( float throttle, bool grounded, bool idle, bool overcharged, float jitter, Func<string, float> evalFunction = null )
	{
		if ( _interpCount > 0 && ++_interpIndex >= _interpCount ) _interpCount = 0;

		var overlays = Overlays;
		if ( overlays?.Moving is { FrameCount: > 0 } moving )
		{
			var wantMove = throttle > 0.1f && grounded;
			if ( wantMove && !_movingActive )
			{
				StartInterpolation( BlendTicks( ShortBlend ) );
				_movingActive = true;
				_movingFrame = 0;
				_movingStep = 0;
			}
			else if ( !wantMove && _movingActive )
			{
				if ( idle ) StartInterpolation( BlendTicks( LongBlend ) );
				_movingActive = false;
			}
			else if ( _movingActive )
			{
				_movingStep = Math.Clamp( throttle, 0.5f, 1f );
				_movingFrame = (_movingFrame + _movingStep) % moving.FrameCount;
			}
		}
		else
		{
			_movingActive = false;
		}

		if ( overcharged && overlays?.OverchargedJitter is { FrameCount: > 0 } jitterClip )
		{
			_jitterStep = (jitter + 1f) * 2f;
			_jitterFrame = (_jitterFrame + _jitterStep) % jitterClip.FrameCount;
		}
		else
		{
			_jitterFrame = 0;
			_jitterStep = 0;
		}

		// Reach jmad New Function Overlays (barrel spin, flaps, vibration, charge buildup, laser lens focus).
		var fnOverlays = _data?.FunctionOverlays;
		if ( fnOverlays is { Length: > 0 } )
		{
			if ( _fnFrame is null || _fnFrame.Length != fnOverlays.Length )
			{
				_fnFrame = new float[fnOverlays.Length];
				_fnStep = new float[fnOverlays.Length];
				_fnWeight = new float[fnOverlays.Length];
			}
			for ( var k = 0; k < fnOverlays.Length; k++ )
			{
				var ov = fnOverlays[k];
				if ( evalFunction is null || ov.FrameCount <= 0 )
				{
					_fnWeight[k] = 0f;
					_fnStep[k] = 0f;
					continue;
				}
				var w = string.IsNullOrEmpty( ov.WeightFunction ) ? 1f : Math.Clamp( evalFunction( ov.WeightFunction ), 0f, 1f );
				if ( !string.IsNullOrEmpty( ov.FrameFunction ) )
				{
					var f = Math.Clamp( evalFunction( ov.FrameFunction ), 0f, 1f ) * Math.Max( 0, ov.FrameCount - 1 );
					_fnStep[k] = f - _fnFrame[k];
					_fnFrame[k] = f;
					if ( string.IsNullOrEmpty( ov.WeightFunction ) && !ov.IsReplacement )
						w = f > 0.001f ? 1f : 0f;
				}
				else if ( !string.IsNullOrEmpty( ov.SpeedFunction ) )
				{
					var s = Math.Max( 0f, evalFunction( ov.SpeedFunction ) );
					_fnStep[k] = s;
					_fnFrame[k] = (_fnFrame[k] + s) % ov.FrameCount;
					if ( string.IsNullOrEmpty( ov.WeightFunction ) )
						w = s > 0.001f ? 1f : 0f;
				}
				else
				{
					_fnFrame[k] = 0f;
					_fnStep[k] = 0f;
				}
				_fnWeight[k] = w;
			}
		}
	}

	public void Apply( in FirstPersonLayers layers, string clipName, string sequence, int drawFrom, int drawTo, bool overcharged, float jitter )
	{
		if ( Failed || !_arms.IsValid() || !_gun.IsValid() ) return;

		// Prefer pre-decoded clip frames so Arms, Gun[0], Gun[1..N] and CameraControl all evaluate at the exact
		// same timestamp without s&box's 1-frame TryGetBoneTransformAnimation lag.
		Transform[][] armsFrames = null, gunFrames = null;
		if ( !string.IsNullOrEmpty( sequence ) )
		{
			lock ( _data.ArmsFrames ) _data.ArmsFrames.TryGetValue( sequence, out armsFrames );
			lock ( _data.GunFrames ) _data.GunFrames.TryGetValue( sequence, out gunFrames );
		}

		var useDirectFrames = armsFrames is { Length: > 0 } && gunFrames is { Length: > 0 }
			&& armsFrames[0].Length == _armsBones.Count && gunFrames[0].Length == _gunBones.Count;
		Transform armsRoot = default, gunRoot = default;
		if ( !useDirectFrames )
		{
			if ( !ReadAnimated( _arms, _armsBones, _armsAnimWorld, out armsRoot ) ||
				 !ReadAnimated( _gun, _gunBones, _gunAnimWorld, out gunRoot ) )
			{
				if ( ++_misses > 30 )
				{
					Failed = true;
					Destroy();
					Log.Warning( "Halo 3 first person pose: renderer gave no animated bones, falling back to plain animation." );
				}
				return;
			}
		}
		_misses = 0;

		var fraction = HaloTick.Fraction;
		var fade = layers.Fade;
		var faded = fade > 0.0001f;
		var overlays = Overlays;
		var moving = overlays?.Moving;
		var movingFrame = faded && _movingActive && moving is { FrameCount: > 0 }
			? (_movingFrame - _movingStep * (1f - fraction) + moving.FrameCount) % moving.FrameCount : -1f;
		var jitterClip = overlays?.OverchargedJitter;
		var jitterWeight = faded && overcharged && jitterClip is { FrameCount: > 0 } ? fade * (0.5f + Math.Clamp( jitter, 0f, 1f )) : 0f;
		var jitterFrame = jitterWeight > 0.0001f
			? (_jitterFrame - _jitterStep * (1f - fraction) + jitterClip.FrameCount) % jitterClip.FrameCount : -1f;
		var pitchAndTurn = faded ? overlays?.PitchAndTurn : null;
		var screen = overlays?.PitchAndTurnBounds;
		var swayOverlays = faded ? overlays?.Overlays : null;
		var (column, row) = pitchAndTurn is not null && screen is { } s ? PitchAndTurnCell( s, layers ) : default;

		var interpolate = _interpCount > 0 ? MathF.Min( 1f, (_interpIndex + fraction) / _interpCount ) : 1f;
		var jumped = _primed && _jumpTick == HaloTick.Count;

		// 1. Pose Arms with base + moving + jitter + pitch_and_turn + 9-frame overlays + blend.
		var af0 = useDirectFrames ? Math.Clamp( drawFrom >= 0 ? drawFrom : drawTo, 0, armsFrames.Length - 1 ) : 0;
		var af1 = useDirectFrames ? Math.Clamp( drawTo, 0, armsFrames.Length - 1 ) : 0;
		for ( var i = 0; i < _armsBones.Count; i++ )
		{
			var (_, go, parent) = _armsBones[i];
			var local = useDirectFrames
				? InterpolateClip( armsFrames[af0][i], armsFrames[af1][i], fraction )
				: (parent >= 0 ? _armsAnimWorld[parent] : armsRoot).ToLocal( _armsAnimWorld[i] );

			local = ApplyOverlays( local, true, i, fade, moving, movingFrame, jitterClip, jitterFrame, jitterWeight,
				pitchAndTurn, screen, column, row, swayOverlays, layers );
			local = ApplyFunctionOverlays( local, true, i, fraction );

			if ( interpolate < 1f && _primed ) local = Blend( _armsSnapshot[i], local, interpolate );
			if ( jumped ) local = Blend( _armsJumped[i], local, fraction );

			_armsLast[i] = local;
			_armsModel[i] = parent >= 0 ? _armsModel[parent].ToWorld( local ) : local;
			go.LocalTransform = local;
		}

		// 2. Pose Gun: evaluate in unreflected local space (bone 0 relative to owning hand), apply overlays,
		// Needler ammunition, and state/jump blending, THEN reflect for dual-wield left hand and weld onto posed hand bone.
		Transform[] handOffsets = null;
		if ( !useDirectFrames && !string.IsNullOrEmpty( sequence ) )
			lock ( _data.HandOffsets )
				_data.HandOffsets.TryGetValue( sequence, out handOffsets );

		var handBone = _left ? _data.LeftHandBone : _data.RightHandBone;
		var ammo = _data.Ammunition;
		var ammoReplace = _data.AmmunitionIsReplacement;
		var setsRot = _data.AmmunitionSetsRot;
		var setsPos = _data.AmmunitionSetsPos;
		var setsScale = _data.AmmunitionSetsScale;
		var gf0 = useDirectFrames ? Math.Clamp( drawFrom >= 0 ? drawFrom : drawTo, 0, gunFrames.Length - 1 ) : 0;
		var gf1 = useDirectFrames ? Math.Clamp( drawTo, 0, gunFrames.Length - 1 ) : 0;

		for ( var i = 0; i < _gunBones.Count; i++ )
		{
			var (_, go, parent) = _gunBones[i];
			var weldRoot = i == 0 && handBone >= 0 && handBone < _armsModel.Length
				&& (useDirectFrames || handOffsets is { Length: > 0 });

			Transform local;
			if ( useDirectFrames )
			{
				local = InterpolateClip( gunFrames[gf0][i], gunFrames[gf1][i], fraction );
			}
			else if ( weldRoot )
			{
				var hf0 = Math.Clamp( drawFrom >= 0 ? drawFrom : drawTo, 0, handOffsets.Length - 1 );
				var hf1 = Math.Clamp( drawTo, 0, handOffsets.Length - 1 );
				local = InterpolateClip( handOffsets[hf0], handOffsets[hf1], fraction );
			}
			else
			{
				local = (parent >= 0 ? _gunAnimWorld[parent] : gunRoot).ToLocal( _gunAnimWorld[i] );
			}

			local = ApplyOverlays( local, false, i, fade, moving, movingFrame, jitterClip, jitterFrame, jitterWeight,
				pitchAndTurn, screen, column, row, swayOverlays, layers );
			local = ApplyFunctionOverlays( local, false, i, fraction );

			if ( i > 0 && ammo is { Length: > 0 } && i < ammo[0].Length )
			{
				var amf = Math.Clamp( layers.Rounds, 0f, ammo.Length - 1 );
				var amf0 = (int)amf;
				var amf1 = Math.Min( amf0 + 1, ammo.Length - 1 );
				var amt = amf - amf0;
				var a0 = ammo[amf0][i];
				var a1 = ammo[amf1][i];
				if ( ammoReplace )
				{
					var pos = setsPos is not null && i < setsPos.Length && setsPos[i] ? a0.Position.LerpTo( a1.Position, amt ) : local.Position;
					var rot = setsRot is not null && i < setsRot.Length && setsRot[i] ? HaloRotation.Nlerp( a0.Rotation, a1.Rotation, amt ) : local.Rotation;
					var scl = setsScale is not null && i < setsScale.Length && setsScale[i] ? a0.Scale.LerpTo( a1.Scale, amt ) : local.Scale;
					local = new Transform( pos, rot, scl );
				}
				else
				{
					var dPos = a0.Position.LerpTo( a1.Position, amt );
					var dRot = Rotation.Slerp( a0.Rotation, a1.Rotation, amt );
					local = Overlay( local, (dRot, dPos), 1f );
				}
			}

			if ( interpolate < 1f && _primed ) local = Blend( _gunSnapshot[i], local, interpolate );
			if ( jumped ) local = Blend( _gunJumped[i], local, fraction );

			// Snapshot/blend stores unreflected hand-local bone 0 so state transitions blend smoothly in hand space.
			_gunLast[i] = local;

			if ( weldRoot )
			{
				var handLocal = _left ? ReflectXZ( local ) : local;
				local = _armsModel[handBone].ToWorld( handLocal );
			}

			_gunModel[i] = parent >= 0 ? _gunModel[parent].ToWorld( local ) : local;
			go.LocalTransform = local;
		}

		// 3. Camera control node (from jmad camera_control track) with smooth cross-fade transitions.
		Transform[] camTrack = null;
		if ( !string.IsNullOrEmpty( clipName ) )
			lock ( _data.CameraControls )
				_data.CameraControls.TryGetValue( clipName, out camTrack );

		var hasCam = camTrack is { Length: > 0 };
		var cam = Transform.Zero;
		if ( hasCam )
		{
			var c0 = Math.Clamp( drawFrom >= 0 ? drawFrom : drawTo, 0, camTrack.Length - 1 );
			var c1 = Math.Clamp( drawTo, 0, camTrack.Length - 1 );
			cam = InterpolateClip( camTrack[c0], camTrack[c1], fraction );
		}
		if ( interpolate < 1f && _primed ) cam = Blend( _camSnapshot, cam, interpolate );
		if ( jumped ) cam = Blend( _camJumped, cam, fraction );

		_camLast = cam;
		_camHasLast = hasCam || interpolate < 1f || jumped;
		CameraControl = _camHasLast && (cam.Position.LengthSquared > 1e-6f || MathF.Abs( cam.Rotation.w ) < 0.999999f)
			? cam : null;

		_primed = true;
	}

	static Transform ReflectXZ( Transform t )
	{
		var q = t.Rotation;
		var p = t.Position;
		return new Transform( new Vector3( p.x, -p.y, p.z ), new Rotation( -q.x, q.y, -q.z, q.w ), t.Scale );
	}

	static bool ReadAnimated( SkinnedModelRenderer renderer, List<(BoneCollection.Bone Bone, GameObject Object, int Parent)> bones,
		Transform[] world, out Transform root )
	{
		var rendererTransform = renderer.SceneModel.IsValid() ? renderer.SceneModel.Transform : renderer.WorldTransform;
		var scale = rendererTransform.Scale;
		root = rendererTransform.WithScale( MathF.Max( scale.x, MathF.Max( scale.y, scale.z ) ) );
		for ( var i = 0; i < bones.Count; i++ )
		{
			if ( !renderer.TryGetBoneTransformAnimation( bones[i].Bone, out var t ) )
				return false;
			world[i] = t;
		}
		return true;
	}

	static Transform ApplyOverlays( Transform local, bool arms, int bone, float fade,
		FirstPersonViews.OverlayClipData moving, float movingFrame,
		FirstPersonViews.OverlayClipData jitterClip, float jitterFrame, float jitterWeight,
		FirstPersonViews.OverlayClipData pitchAndTurn, AimingScreenBounds? screen, float column, float row,
		FirstPersonViews.OverlayClipData swayOverlays, in FirstPersonLayers layers )
	{
		if ( movingFrame >= 0 && moving is not null )
		{
			var f0 = (int)movingFrame;
			var f1 = (f0 + 1) % moving.FrameCount;
			local = Overlay( local, moving.Sample( arms, bone, f0, f1, movingFrame - f0 ), fade );
		}

		if ( jitterFrame >= 0 && jitterClip is not null && jitterWeight > 0.0001f )
		{
			var f0 = (int)jitterFrame;
			var f1 = (f0 + 1) % jitterClip.FrameCount;
			local = Overlay( local, jitterClip.Sample( arms, bone, f0, f1, jitterFrame - f0 ), jitterWeight );
		}

		if ( pitchAndTurn is not null && screen is { } s )
			local = Overlay( local, PitchAndTurn( pitchAndTurn, s, arms, bone, column, row ), fade );

		if ( swayOverlays is not null )
		{
			local = Sway( local, swayOverlays, arms, bone, layers.Move.x * fade, 0, 1 );
			local = Sway( local, swayOverlays, arms, bone, layers.Move.y * fade, 3, 2 );
			if ( pitchAndTurn is null )
			{
				local = Sway( local, swayOverlays, arms, bone, layers.Turn.x * fade, 4, 5 );
				local = Sway( local, swayOverlays, arms, bone, layers.Turn.y * fade, 7, 6 );
			}
			local = Sway( local, swayOverlays, arms, bone, layers.PushBack * fade, 8, 8 );
		}

		return local;
	}

	Transform ApplyFunctionOverlays( Transform local, bool arms, int bone, float fraction )
	{
		var fnOverlays = _data?.FunctionOverlays;
		if ( fnOverlays is not { Length: > 0 } || _fnWeight is null || _fnWeight.Length != fnOverlays.Length )
			return local;
		for ( var k = 0; k < fnOverlays.Length; k++ )
		{
			var w = _fnWeight[k];
			if ( w <= 0.0001f ) continue;
			var ov = fnOverlays[k];
			var count = ov.FrameCount;
			if ( count <= 0 ) continue;
			float at;
			if ( !string.IsNullOrEmpty( ov.SpeedFunction ) )
				at = (_fnFrame[k] - _fnStep[k] * (1f - fraction) + count) % count;
			else if ( !string.IsNullOrEmpty( ov.FrameFunction ) )
				at = Math.Clamp( _fnFrame[k] - _fnStep[k] * (1f - fraction), 0f, count - 1 );
			else
				at = 0f;

			if ( ov.IsReplacement )
			{
				if ( arms || bone <= 0 || ov.ReplacementFrames is not { Length: > 0 } frames || bone >= frames[0].Length )
					continue;
				var f0 = Math.Clamp( (int)at, 0, count - 1 );
				var f1 = Math.Min( f0 + 1, count - 1 );
				var t = at - f0;
				var a0 = frames[f0][bone];
				var a1 = frames[f1][bone];
				var pos = ov.SetsPos is not null && bone < ov.SetsPos.Length && ov.SetsPos[bone] ? a0.Position.LerpTo( a1.Position, t ) : local.Position;
				var rot = ov.SetsRot is not null && bone < ov.SetsRot.Length && ov.SetsRot[bone] ? HaloRotation.Nlerp( a0.Rotation, a1.Rotation, t ) : local.Rotation;
				var scl = ov.SetsScale is not null && bone < ov.SetsScale.Length && ov.SetsScale[bone] ? a0.Scale.LerpTo( a1.Scale, t ) : local.Scale;
				var replaced = new Transform( pos, rot, scl );
				local = w >= 0.999f ? replaced : Blend( local, replaced, w );
			}
			else if ( ov.Overlay is { } clip )
			{
				var f0 = Math.Clamp( (int)at, 0, count - 1 );
				var f1 = !string.IsNullOrEmpty( ov.SpeedFunction ) ? (f0 + 1) % count : Math.Min( f0 + 1, count - 1 );
				local = Overlay( local, clip.Sample( arms, bone, f0, f1, at - f0 ), w );
			}
		}
		return local;
	}

	static Transform Sway( Transform local, FirstPersonViews.OverlayClipData clip, bool arms, int bone, float value, int positive, int negative )
	{
		if ( MathF.Abs( value ) < 0.0001f ) return local;
		var frame = value > 0 ? positive : negative;
		return Overlay( local, clip.Sample( arms, bone, frame, frame, 0f ), MathF.Abs( value ) );
	}

	static (float Column, float Row) PitchAndTurnCell( AimingScreenBounds s, in FirstPersonLayers layers )
	{
		var yaw = layers.Turn.x;
		var pitch = layers.Pitch;
		var column = Math.Clamp( Steps( yaw, yaw < 0 ? s.NegativeYawDelta : s.PositiveYawDelta ), -s.NegativeYawFrames, s.PositiveYawFrames ) + s.NegativeYawFrames;
		var row = Math.Clamp( Steps( pitch, pitch < 0 ? s.NegativePitchDelta : s.PositivePitchDelta ), -s.NegativePitchFrames, s.PositivePitchFrames ) + s.NegativePitchFrames;
		return (column, row);
	}

	static float Steps( float angle, float perFrame ) => perFrame < 0.0001f ? 0f : angle / perFrame;

	static (Rotation, Vector3) PitchAndTurn( FirstPersonViews.OverlayClipData clip, AimingScreenBounds s, bool arms, int bone, float column, float row )
	{
		var width = s.Width;
		var height = s.Height;
		var c0 = Math.Min( (int)column, width - 1 );
		var c1 = Math.Min( c0 + 1, width - 1 );
		var r0 = Math.Min( (int)row, height - 1 );
		var r1 = Math.Min( r0 + 1, height - 1 );
		var low = clip.Sample( arms, bone, r0 * width + c0, r0 * width + c1, column - c0 );
		var high = clip.Sample( arms, bone, r1 * width + c0, r1 * width + c1, column - c0 );
		var t = row - r0;
		return (Rotation.Slerp( low.Rotation, high.Rotation, t ), low.Position.LerpTo( high.Position, t ));
	}

	static Transform Overlay( Transform local, (Rotation Rotation, Vector3 Position) delta, float weight ) =>
		new( local.Position + delta.Position * weight, local.Rotation * Rotation.Slerp( Rotation.Identity, delta.Rotation, weight ), local.Scale );

	static Transform Blend( Transform from, Transform to, float t ) =>
		new( from.Position.LerpTo( to.Position, t ), HaloRotation.Nlerp( from.Rotation, to.Rotation, t ), to.Scale );

	static Transform InterpolateClip( Transform a, Transform b, float t ) =>
		HaloRotation.SnapsBetweenTicks( a.Rotation, b.Rotation )
			? b
			: new Transform( a.Position.LerpTo( b.Position, t ), HaloRotation.Nlerp( a.Rotation, b.Rotation, t ), a.Scale.LerpTo( b.Scale, t ) );

	public void Destroy()
	{
		foreach ( var b in _armsBones )
			if ( b.Object.IsValid() ) b.Object.Flags &= ~GameObjectFlags.ProceduralBone;
		foreach ( var b in _gunBones )
			if ( b.Object.IsValid() ) b.Object.Flags &= ~GameObjectFlags.ProceduralBone;
	}
}
