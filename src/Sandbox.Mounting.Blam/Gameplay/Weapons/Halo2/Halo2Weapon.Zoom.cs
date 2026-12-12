using System;

namespace HaloWeapons;

// Halo 2's zoom: the field of view angle divided by the magnification, eased there over 0.18 s by the observer's quintic each frame, then rendered at 0.785 of its 4:3 vertical angle.
public sealed partial class Halo2Weapon {
	const float ZoomTransitionTime = 0.18f;

	// The observer's field of view acceleration limit, 100000 rad/s², past which the transition snaps.
	const float ZoomMaximumAcceleration = 100000f * 180f / MathF.PI;

	// MCC renders the vertical field of view at 0.785 of the 4:3 one.
	const float RenderVerticalScale = 0.785f;

	// The eased field of view angle in Halo's terms: value, target, velocity, acceleration and time remaining.
	float _fov, _fovTarget = -1, _fovVelocity, _fovAcceleration, _fovTimer;
	float _fovSteppedAt = -1;

	void ResetZoom() {
		_fov = _fovVelocity = _fovAcceleration = _fovTimer = 0;
		_fovTarget = _fovSteppedAt = -1;
	}

	// Halo's field of view angle that renders at this vertical field of view.
	static float HaloFovFromVertical( float vertical ) =>
		2 * MathF.Atan( MathF.Tan( vertical.DegreeToRadian() * 0.5f / RenderVerticalScale ) / 0.75f ).RadianToDegree();

	// The vertical field of view MCC renders for Halo's field of view angle.
	static float VerticalFromHaloFov( float fov ) =>
		RenderVerticalScale * 2 * MathF.Atan( 0.75f * MathF.Tan( fov.DegreeToRadian() * 0.5f ) ).RadianToDegree();

	// The camera's vertical field of view with the eased zoom.
	float ZoomedVerticalFov( float baseVertical, float magnification ) {
		var baseFov = HaloFovFromVertical( baseVertical );
		var target = baseFov;
		if ( magnification > 0 && magnification != 1 ) {
			var zoomed = baseFov / magnification;
			if ( zoomed > 180f / 100f && zoomed < 180f - 180f / 100f ) target = zoomed;
		}

		if ( _fovTarget < 0 ) {
			_fov = _fovTarget = target;
			_fovVelocity = _fovAcceleration = _fovTimer = 0;
		}
		else if ( target != _fovTarget ) {
			// A new target restarts the 0.18 s but keeps velocity and acceleration, so 2x to 8x mid-zoom doesn't jolt.
			_fovTarget = target;
			_fovTimer = ZoomTransitionTime;
		}

		// Once per frame, however many times the camera asks.
		if ( _fovSteppedAt != Time.Now ) {
			_fovSteppedAt = Time.Now;
			PassZoomTime( Time.Delta );
		}

		return _fov == baseFov ? baseVertical : VerticalFromHaloFov( _fov );
	}

	// Halo's observer easing: a quintic from the current state to the target at rest, refitted each frame; from rest it's the minimum jerk curve.
	void PassZoomTime( float dt ) {
		if ( dt <= 0 ) return;

		var displacement = _fovTarget - _fov;
		var t = _fovTimer;
		var r = t - dt;
		if ( t > dt ) {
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
			if ( MathF.Abs( _fovAcceleration ) <= ZoomMaximumAcceleration ) {
				_fovVelocity = 5 * a * r3 * r + 4 * b * r3 + 3 * c * r2;
				_fov += a * r3 * r2 + b * r3 * r + c * r3 + displacement;
				_fovTimer = r;
				return;
			}
			// Past the limit Halo keeps that acceleration and snaps.
		}
		else _fovAcceleration = 0;

		// Done or out of bounds: snap onto the target; Halo's velocity runs against the remaining time, so the snap's is -displacement / dt.
		_fovVelocity = -displacement / dt;
		_fov = _fovTarget;
		_fovTimer = 0;
	}
}
