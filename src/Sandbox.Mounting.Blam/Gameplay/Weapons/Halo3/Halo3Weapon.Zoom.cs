using System;

namespace HaloWeapons;

// Halo 3's zoom: the field of view angle divided by magnification, eased over the weapon's
// field_of_view_change_time (default 0.18 s) by Halo's observer quintic, rendered at 0.785 of 4:3 vertical.
public sealed partial class Halo3Weapon
{
	const float DefaultZoomTransitionTime = 0.18f;
	const float ZoomMaximumAcceleration = 100000f * 180f / MathF.PI;
	const float RenderVerticalScale = 0.785f;

	float _fov, _fovTarget = -1, _fovVelocity, _fovAcceleration, _fovTimer;
	float _fovSteppedAt = -1;

	void ResetZoom()
	{
		_fov = _fovVelocity = _fovAcceleration = _fovTimer = 0;
		_fovTarget = _fovSteppedAt = -1;
	}

	static float HaloFovFromVertical( float vertical ) =>
		2 * MathF.Atan( MathF.Tan( vertical.DegreeToRadian() * 0.5f / RenderVerticalScale ) / 0.75f ).RadianToDegree();

	static float VerticalFromHaloFov( float fov ) =>
		RenderVerticalScale * 2 * MathF.Atan( 0.75f * MathF.Tan( fov.DegreeToRadian() * 0.5f ) ).RadianToDegree();

	float ZoomedVerticalFov( float baseVertical, float magnification )
	{
		var baseFov = HaloFovFromVertical( baseVertical );
		var target = baseFov;
		if ( magnification > 0 && magnification != 1 )
		{
			var zoomed = baseFov / magnification;
			if ( zoomed > 1.8f && zoomed < 178.2f ) target = zoomed;
		}

		if ( _fovTarget < 0 )
		{
			_fov = _fovTarget = target;
			_fovVelocity = _fovAcceleration = _fovTimer = 0;
		}
		else if ( target != _fovTarget )
		{
			_fovTarget = target;
			_fovTimer = Tag?.WeaponZoomTime is > 0 and var zt ? zt : DefaultZoomTransitionTime;
		}

		if ( _fovSteppedAt != Time.Now )
		{
			_fovSteppedAt = Time.Now;
			PassZoomTime( Time.Delta );
		}

		return _fov == baseFov ? baseVertical : VerticalFromHaloFov( _fov );
	}

	void PassZoomTime( float dt )
	{
		if ( dt <= 0 ) return;
		var displacement = _fovTarget - _fov;
		var t = _fovTimer;
		var r = t - dt;
		if ( t > dt )
		{
			var i1 = 1 / t;
			var i2 = i1 * i1;
			var i3 = i2 * i1;
			var i4 = i3 * i1;
			var i5 = i4 * i1;
			var a = _fovAcceleration * i3 * 0.5f - (_fovVelocity * i4 * 3 + displacement * i5 * 6);
			var b = _fovVelocity * i3 * 7 + displacement * i4 * 15 - _fovAcceleration * i2;
			var c = _fovAcceleration * i1 * 0.5f - (_fovVelocity * i2 * 4 + displacement * i3 * 10);

			var r2 = r * r;
			var r3 = r2 * r;
			_fovAcceleration = 20 * a * r3 + 12 * b * r2 + 6 * c * r;
			if ( MathF.Abs( _fovAcceleration ) <= ZoomMaximumAcceleration )
			{
				_fovVelocity = 5 * a * r3 * r + 4 * b * r3 + 3 * c * r2;
				_fov += a * r3 * r2 + b * r3 * r + c * r3 + displacement;
				_fovTimer = r;
				return;
			}
		}
		else _fovAcceleration = 0;

		_fovVelocity = -displacement / dt;
		_fov = _fovTarget;
		_fovTimer = 0;
	}
}
