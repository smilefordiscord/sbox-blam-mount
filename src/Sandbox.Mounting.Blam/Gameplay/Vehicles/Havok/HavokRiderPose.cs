using System;
using System.Runtime.CompilerServices;
using Halo2.Data;
using Sandbox.Mounting.Blam.Gen3;

namespace HaloWeapons;

// Retargets Halo 2 and Gen3 seated Spartan animations onto Sandbox riders.
public static class HavokRiderPose
{
	sealed class RiderState
	{
		public HaloBodyPose Halo2Pose;
		public bool Halo2Tried;
		public int Halo2Generation;
		public HaloBodyPose Gen3Pose;
		public string Gen3Game;
		public bool Gen3Elite;
		public string ActiveGame;
		public string ActiveSeatLabel;
		public SkinnedModelRenderer PosedRenderer;
	}

	static readonly ConditionalWeakTable<PlayerController, RiderState> States = new();

	public static bool Apply( string gameIdent, string seatLabel, PlayerController controller, SkinnedModelRenderer renderer, Transform seatRoot, float ridingSeconds )
	{
		if ( string.IsNullOrEmpty( gameIdent ) || string.IsNullOrEmpty( seatLabel ) || !controller.IsValid() || !renderer.IsValid() )
			return false;

		var state = States.GetOrCreateValue( controller );
		if ( state.PosedRenderer.IsValid() && state.PosedRenderer != renderer )
		{
			state.PosedRenderer.ClearPhysicsBones();
			state.PosedRenderer = null;
		}

		var pose = PoseFor( state, gameIdent, renderer.Model );
		if ( pose is null ) return false;

		var resolvedLabel = ResolveSeatLabel( pose, seatLabel );
		if ( resolvedLabel is null ) return false;

		if ( !string.Equals( state.ActiveGame, gameIdent, StringComparison.OrdinalIgnoreCase )
			|| !string.Equals( state.ActiveSeatLabel, resolvedLabel, StringComparison.OrdinalIgnoreCase ) )
		{
			pose.Reset();
			state.ActiveGame = gameIdent;
			state.ActiveSeatLabel = resolvedLabel;
		}

		var look = seatRoot.Rotation.Inverse * controller.EyeTransform.Forward;
		var yaw = MathF.Atan2( look.y, look.x );
		var pitch = MathF.Asin( Math.Clamp( look.z, -1f, 1f ) );
		var enterDuration = pose.Halo2EnterSeconds( resolvedLabel );
		var entering = enterDuration > 0f && ridingSeconds < enterDuration;

		if ( pose.ApplySeat( renderer, seatRoot, resolvedLabel, yaw, pitch, entering, ridingSeconds ) )
		{
			state.PosedRenderer = renderer;
			return true;
		}

		return false;
	}

	// Where Halo stands this rider getting out of the seat at seatRoot; null without the seat's exit animation.
	public static (Vector3 Pelvis, Vector3 Feet)? SeatExit( string gameIdent, string seatLabel, PlayerController controller, Transform seatRoot )
	{
		if ( string.IsNullOrEmpty( gameIdent ) || string.IsNullOrEmpty( seatLabel ) || !controller.IsValid() ) return null;
		var pose = PoseFor( States.GetOrCreateValue( controller ), gameIdent, controller.Renderer?.Model );
		return pose is not null && ResolveSeatLabel( pose, seatLabel ) is { } label ? pose.SeatExit( label, seatRoot ) : null;
	}

	public static void Release( PlayerController controller )
	{
		if ( controller is null || !States.TryGetValue( controller, out var state ) ) return;
		if ( state.PosedRenderer.IsValid() ) state.PosedRenderer.ClearPhysicsBones();
		state.PosedRenderer = null;
		state.Halo2Pose?.Reset();
		state.Gen3Pose?.Reset();
		state.ActiveGame = null;
		state.ActiveSeatLabel = null;
	}

	static HaloBodyPose PoseFor( RiderState state, string gameIdent, Model playerModel )
	{
		if ( string.Equals( gameIdent, "halo2", StringComparison.OrdinalIgnoreCase ) )
		{
			var gen = HaloDataStore.Generation;
			if ( state.Halo2Generation != gen )
			{
				state.Halo2Generation = gen;
				state.Halo2Pose = null;
				state.Halo2Tried = false;
			}
			if ( !state.Halo2Tried && HaloDataStore.IsAvailable )
			{
				state.Halo2Tried = true;
				state.Halo2Pose = HaloBodyPose.CreateHalo2();
			}
			return state.Halo2Pose;
		}

		if ( HaloShared.HaloGames.IsGen3( gameIdent ) )
		{
			var elite = string.Equals( gameIdent, "haloreach", StringComparison.OrdinalIgnoreCase ) && HaloBodyPose.IsEliteModel( playerModel );
			if ( (state.Gen3Game != gameIdent || state.Gen3Elite != elite) && Gen3Mount.Find( gameIdent ) is not null )
			{
				state.Gen3Game = gameIdent;
				state.Gen3Elite = elite;
				state.Gen3Pose = HaloBodyPose.CreateGen3( gameIdent, playerModel );
			}
			return state.Gen3Game == gameIdent ? state.Gen3Pose : null;
		}

		return null;
	}

	static string ResolveSeatLabel( HaloBodyPose pose, string seatLabel )
	{
		if ( pose.HasHalo2Seat( seatLabel ) ) return seatLabel;
		if ( seatLabel.StartsWith( "scorpion_p", StringComparison.OrdinalIgnoreCase ) )
		{
			if ( pose.HasHalo2Seat( "scorpion_p_lf" ) ) return "scorpion_p_lf";
			if ( pose.HasHalo2Seat( "scorpion_p" ) ) return "scorpion_p";
		}
		return null;
	}
}
