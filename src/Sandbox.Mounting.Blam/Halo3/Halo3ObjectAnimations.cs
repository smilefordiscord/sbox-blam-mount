using Blam.Halo3;
using Blam.Halo3.Tags;

namespace Sandbox.Mounting.Blam.Halo3;

// The renderer for a placed object, as Halo2ObjectAnimations: a skinned renderer playing what ObjectAnimationChoice picks (units idle, scenery idles, gears turn), else a plain renderer.
// Units (bipeds, vehicles, giants) with animations get a skinned renderer either way, in their rest pose for a game to pose.
static class Halo3ObjectAnimations
{
	// devicePosition: where a placed device starts (ScenarioPlacement.DevicePosition), -1 for none. scripted: the level's script starts its animations, so it gets a skinned renderer in its rest pose.
	public static ModelRenderer AddRenderer( GameObject go, Model model, ObjectTag objectTag, ObjectModel hlmt, float devicePosition = -1, bool scripted = false )
	{
		ObjectAnimationChoice? choice = null;
		if ( objectTag is not null && model.AnimationCount > 0 )
		{
			try
			{
				var initialDevicePos = devicePosition >= 0 ? devicePosition : objectTag.Type is ObjectType.Machine or ObjectType.Control ? 0f : -1f;
				choice = objectTag.Type == ObjectType.Control
					? DevicePose( model, initialDevicePos ) ?? Pick( model, objectTag, hlmt )
					: Pick( model, objectTag, hlmt ) ?? DevicePose( model, initialDevicePos );
			}
			catch ( Exception )
			{
				choice = null;
			}
		}

		var unit = (objectTag is not null && model.AnimationCount > 0 && (scripted || objectTag.Type is ObjectType.Biped or ObjectType.Vehicle or ObjectType.Giant or ObjectType.Machine or ObjectType.Control))
			|| (objectTag?.Type == ObjectType.Crate && model.Physics?.Parts.Count > 1);
		if ( choice is null && !unit )
		{
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = model;
			return renderer;
		}

		var skinned = go.AddComponent<SkinnedModelRenderer>();
		skinned.Model = model;
		skinned.UseAnimGraph = false;
		if ( choice is { } c )
		{
			skinned.Sequence.Name = c.Animation;
			skinned.Sequence.Looping = c.Looping;
			skinned.PlaybackRate = c.Rate;
		}

		return skinned;
	}

	// A door, platform or control held at its starting position (0 or 1 in every scenario; in between rounds to the nearer end) by its position animation's still first or last frame at PlaybackRate = 0 so MovingGeometry does not claim owned playback and HaloDevices can switch to device:position and scrub Sequence.Time.
	static ObjectAnimationChoice? DevicePose( Model model, float position )
	{
		if ( position < 0 )
			return null;

		var preferred = position >= 0.5f ? Halo3ModelAnimations.DeviceOpen : Halo3ModelAnimations.DeviceClosed;
		var hasPosition = false;
		for ( var i = 0; i < model.AnimationCount; i++ )
		{
			var anim = model.GetAnimationName( i );
			if ( anim == preferred )
				return new ObjectAnimationChoice( preferred, false, 0, false );
			if ( anim == Halo3ModelAnimations.DevicePosition )
				hasPosition = true;
		}

		return hasPosition ? new ObjectAnimationChoice( Halo3ModelAnimations.DevicePosition, false, 0, false ) : null;
	}

	static ObjectAnimationChoice? Pick( Model model, ObjectTag objectTag, ObjectModel hlmt )
	{
		var modelTag = new ModelTag( hlmt.Tag );
		if ( modelTag.RenderModel is not { } renderModel )
			return null;

		if ( ObjectAnimationChoice.Pick( objectTag.Tag, objectTag.Type, ModelAnimationSet.For( new RenderModelTag( renderModel ), modelTag ) ) is not { } choice )
			return null;

		// The model's copy of the hlmt may come from another map: play only what it has.
		var available = Enumerable.Range( 0, model.AnimationCount ).Select( model.GetAnimationName ).ToHashSet();
		if ( choice.ClosesLoop && available.Contains( Halo3ModelAnimations.LoopingPosition ) )
			return choice with { Animation = Halo3ModelAnimations.LoopingPosition };

		return available.Contains( choice.Animation ) ? choice : null;
	}
}
