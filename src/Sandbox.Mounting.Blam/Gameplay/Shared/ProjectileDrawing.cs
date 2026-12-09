using System;

namespace HaloShared;

// What both games' projectiles draw the same way, one per projectile: the shot drawn from the barrel, renderers hidden behind the view model, effects carried along and its contrails.
public sealed class ProjectileDrawing {
	// The view model's reach from the camera: one world unit, where Halo's sit within about 0.3.
	static readonly float ViewModelReach = WorldUnits.ToInches( 1 );

	// the shot drawn from the barrel

	Vector3 _drawnFrom;
	Vector3 _drawnOffset;
	float _drawnReach;

	// Our own shot flies along the aim line but is drawn from the barrel; the offset shrinks to zero at reach, where the aim line meets the level, so shot and trail run straight from the gun.
	public void DrawFrom( Vector3 position, Vector3 barrel, float reach ) {
		_drawnFrom = position;
		_drawnOffset = barrel - position;
		_drawnReach = reach;
	}

	// Where a projectile at position is drawn; once it hit, stuck or attached it's drawn where it is.
	public Vector3 Drawn( Vector3 position, bool leftAimLine ) {
		if ( _drawnReach <= 0 || leftAimLine ) return position;
		return position + _drawnOffset * MathF.Max( 0, 1 - position.Distance( _drawnFrom ) / _drawnReach );
	}

	// Thrown or stuck projectiles use their orientation; the rest point along their flight.
	public static void Place( GameObject visual, Vector3 drawn, Rotation orientation, Vector3 velocity, bool keepsOrientation ) {
		visual.WorldPosition = drawn;
		if ( keepsOrientation || velocity.LengthSquared <= 1 )
			visual.WorldRotation = orientation;
		else
			visual.WorldRotation = Rotation.LookAt( velocity.Normal );
	}

	// renderers hidden behind the view model

	// Halo draws the view model over the world, so our own shots stay hidden behind it until clear of it.
	public bool BehindViewModel;

	readonly List<Renderer> _hidden = new();

	// Toggles renderers only; lights and sounds keep going.
	public void ShowRenderers( GameObject visual, bool show ) {
		if ( show ) {
			foreach ( var renderer in _hidden )
				if ( renderer.IsValid() ) renderer.Enabled = true;
			_hidden.Clear();
			return;
		}

		if ( !visual.IsValid() ) return;
		foreach ( var renderer in visual.GetComponentsInChildren<Renderer>( true ) ) {
			if ( !renderer.Enabled ) continue;
			renderer.Enabled = false;
			_hidden.Add( renderer );
		}
	}

	// Here shots are depth tested, so their renderers stay hidden while lights and sounds keep going; once it hits, sticks or stops it's in front of the gun and shows however near it is.
	public void LeaveViewModel( GameObject visual, Vector3 position, bool leftTheEye, bool viewModelShown ) {
		if ( !BehindViewModel ) return;
		var camera = visual.Scene.Camera;
		if ( leftTheEye || !viewModelShown || !camera.IsValid() || position.Distance( camera.WorldPosition ) > ViewModelReach ) {
			BehindViewModel = false;
			ShowRenderers( visual, true );
		}
	}

	// effects carried along

	// Effects carried along, like "detonation started", with their offsets on the projectile.
	readonly List<(GameObject Effect, Vector3 Offset, Rotation Rotation)> _carried = new();

	// Keeps an effect at its current offset on the projectile until the projectile is gone.
	public void Carry( GameObject effect, Vector3 position, Rotation orientation ) {
		if ( !effect.IsValid() ) return;
		var inverse = orientation.Inverse;
		_carried.Add( (effect, inverse * (effect.WorldPosition - position), inverse * effect.WorldRotation) );
	}

	public void UpdateCarried( Vector3 position, Rotation orientation ) {
		for ( var i = _carried.Count - 1; i >= 0; i-- ) {
			var (effect, offset, rotation) = _carried[i];
			if ( !effect.IsValid() ) {
				_carried.RemoveAt( i );
				continue;
			}
			effect.WorldPosition = position + orientation * offset;
			effect.WorldRotation = orientation * rotation;
		}
	}

	public void ClearCarried() => _carried.Clear();

	// contrails

	// Each contrail with its attachment's position on the projectile and whether it's the tracer.
	public readonly List<(Contrail Contrail, Vector3 Position, bool Tracer)> Contrails = new();

	// The projectile's age its contrails were last laid at.
	public float ContrailAge;

	public static Rotation ContrailOrientation( Vector3 velocity ) => velocity.LengthSquared > 1 ? Rotation.LookAt( velocity.Normal ) : Rotation.Identity;

	public static Vector3 ContrailMarker( Vector3 attachment, Vector3 drawn, Vector3 velocity ) => drawn + ContrailOrientation( velocity ) * attachment;

	// Lays contrail points due since the last update at the age reached, up to where the projectile is drawn now.
	public void AdvanceContrails( float age, Vector3 drawn, Vector3 velocity ) {
		var dt = age - ContrailAge;
		if ( dt <= 0 ) return;
		ContrailAge = age;

		foreach ( var (contrail, attachment, _) in Contrails )
			contrail.Advance( dt, ContrailMarker( attachment, drawn, velocity ), ContrailOrientation( velocity ), velocity );
	}

	// The nearest point of a move to the listener, if the listener's projection falls within the move and it's within the flyby sound's maximum distance (asked only for a move long enough).
	public static Vector3? FlybyPoint( Vector3 start, Vector3 movement, Vector3 listener, string sound, Func<string, float> maximumDistanceOf ) {
		var lengthSquared = movement.LengthSquared;
		if ( lengthSquared < 1e-6f ) return null;

		var maximumDistance = maximumDistanceOf( sound );
		if ( maximumDistance <= 0 ) return null;

		var toListener = listener - start;
		var along = Vector3.Dot( toListener, movement );
		if ( along < 0 || along >= lengthSquared ) return null;

		var nearest = start + movement * (along / lengthSquared);
		var perpendicularWu = WorldUnits.ToWorldUnits( (start + toListener).Distance( nearest ) );
		return perpendicularWu >= maximumDistance ? null : nearest;
	}

	// The posed bone nearest a point, which a projectile sticks to; null without a posed body.
	public static (string Name, Transform Frame)? NearestBone( SkinnedModelRenderer renderer, Vector3 point ) {
		if ( !renderer.IsValid() || renderer.Model is null ) return null;

		(string Name, Transform Frame)? best = null;
		var bestDistance = float.MaxValue;
		foreach ( var bone in renderer.Model.Bones.AllBones ) {
			if ( !renderer.TryGetBoneTransform( bone, out var frame ) ) continue;
			var distance = frame.Position.DistanceSquared( point );
			if ( distance >= bestDistance ) continue;
			bestDistance = distance;
			best = (bone.Name, frame);
		}
		return best;
	}

	// prefabs

	// Readies a spawned projectile prefab: at the rotation at once, without its contrails (ContrailSystem draws them as Halo does) and without a shadow.
	public static GameObject Prepare( GameObject go, Rotation rotation ) {
		if ( !go.IsValid() ) return null;
		go.WorldRotation = rotation;
		go.Transform.ClearInterpolation();
		ContrailMarkers.Strip( go );
		if ( go.GetComponent<ModelRenderer>() is { } model )
			model.RenderType = ModelRenderer.ShadowRenderType.Off;
		return go;
	}

	// Reuses the in-hand grenade so its glow and hum carry on, as Halo's is the same object; thrown during the tick, it leaves the hand at once rather than ease over.
	public static void TakeFromHand( GameObject held, GameObject visual ) {
		held.SetParent( visual, false );
		held.LocalPosition = Vector3.Zero;
		held.LocalRotation = Rotation.Identity;
		held.Transform.ClearInterpolation();
		held.GetComponent<HiddenRenderers>()?.Show();
	}

	// Hides a held grenade in first person, since Halo doesn't draw the camera's unit or what's attached to it.
	public static void HideInHand( GameObject held ) {
		var hidden = held.AddComponent<HiddenRenderers>();
		foreach ( var renderer in held.GetComponentsInChildren<Renderer>( true ).Where( x => x.Enabled ).ToList() ) {
			renderer.Enabled = false;
			hidden.Renderers.Add( renderer );
		}
	}
}

// A held grenade's renderers hidden in first person, shown again once it's thrown.
public sealed class HiddenRenderers : Component {
	public List<Renderer> Renderers { get; } = new();

	public void Show() {
		foreach ( var renderer in Renderers )
			if ( renderer.IsValid() ) renderer.Enabled = true;
		Renderers.Clear();
		Destroy();
	}
}
