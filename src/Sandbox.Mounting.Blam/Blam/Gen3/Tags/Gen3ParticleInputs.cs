using System;

namespace Blam.Gen3.Tags;

// Shared Gen3 particle property input packing for Halo 3, ODST and Reach (28 slots in Reach, 25 in Halo 3/ODST).
internal static class Gen3ParticleInputs
{
	public const int Count = 28;
	public const float VelocityScale = 0.1f;

	// Whether the game ident uses Reach's particle input layout.
	public static bool IsReachGame( string gameIdent ) =>
		string.Equals( gameIdent, Gen3Game.HaloReach.Ident, StringComparison.OrdinalIgnoreCase );

	// Clears inputs and writes system-wide and location-wide particle inputs.
	public static void WriteSystem( Span<float> inputs, bool isReach, float systemAge, float systemRandom,
		float correlation1, float correlation2, float correlation3, float correlation4,
		float locationLod, float gameTime, float effectA, float effectB, float locationRandom )
	{
		inputs.Clear();
		inputs[(int)ParticleInput.SystemAge] = systemAge;
		inputs[(int)ParticleInput.SystemRandom] = systemRandom;
		inputs[(int)ParticleInput.SystemCorrelation1] = correlation1;
		inputs[(int)ParticleInput.SystemCorrelation2] = correlation2;
		inputs[(int)ParticleInput.LocationLod] = locationLod;
		inputs[(int)ParticleInput.GameTime] = gameTime;
		inputs[(int)ParticleInput.EffectAScale] = effectA;
		inputs[(int)ParticleInput.EffectBScale] = effectB;
		inputs[(int)ParticleInput.LocationRandom] = locationRandom;
		if ( isReach )
		{
			inputs[(int)ParticleInput.ReachSystemCorrelation3] = correlation3;
			inputs[(int)ParticleInput.ReachSystemCorrelation4] = correlation4;
		}
	}

	// Writes per-particle inputs without disturbing system/location slots; Reach maps 18-19 to simulation A/B, 20 to speed * 0.1, 21 to invalid (0), and 22-25 to extra correlations 5-8.
	public static void WriteParticle( Span<float> inputs, bool isReach, float age, float emitTime, float rotation, float random,
		float c1, float c2, float c3, float c4, float c5, float c6, float c7, float c8,
		float speed = 0, float simA = 0, float simB = 0 )
	{
		inputs[(int)ParticleInput.ParticleAge] = age;
		inputs[(int)ParticleInput.ParticleRandom] = random;
		inputs[(int)ParticleInput.ParticleCorrelation1] = c1;
		inputs[(int)ParticleInput.ParticleCorrelation2] = c2;
		inputs[(int)ParticleInput.ParticleCorrelation3] = c3;
		inputs[(int)ParticleInput.ParticleCorrelation4] = c4;
		inputs[(int)ParticleInput.ParticleEmissionTime] = emitTime;
		inputs[(int)ParticleInput.ParticleRotation] = rotation - MathF.Floor( rotation );

		if ( isReach )
		{
			inputs[18] = simA;
			inputs[19] = simB;
			inputs[20] = speed * VelocityScale;
			inputs[21] = 0;
			inputs[22] = c5;
			inputs[23] = c6;
			inputs[24] = c7;
			inputs[25] = c8;
		}
		else
		{
			inputs[18] = 0;
			inputs[19] = 0;
			inputs[20] = 0;
			inputs[(int)ParticleInput.ParticleCorrelation5] = c5;
			inputs[(int)ParticleInput.ParticleCorrelation6] = c6;
			inputs[(int)ParticleInput.ParticleCorrelation7] = c7;
			inputs[(int)ParticleInput.ParticleCorrelation8] = c8;
			inputs[25] = 0;
		}
	}

	// Whether a single input index varies per particle in the given game's particle state layout.
	public static bool IsPerParticle( ParticleInput input, bool isReach )
	{
		var index = (int)input;
		if ( index is 0 or 2 or 4 or 5 or 6 or 7 or 10 or 15 or 17 )
			return true;
		return isReach
			? index is 18 or 19 or 20 or 22 or 23 or 24 or 25
			: index is 21 or 22 or 23 or 24;
	}

	// Whether a property's active inputs depend on any per-particle value.
	public static bool UsesPerParticle( ParticleProperty property, bool isReach )
	{
		if ( property is null || property.IsEmpty || property.HasRuntimeConstant )
			return false;
		if ( property.Function.Type != Gen3Function.Constant && IsPerParticle( property.Input, isReach ) )
			return true;
		if ( property.Function.IsRange && IsPerParticle( property.Range, isReach ) )
			return true;
		return property.Modifier != 0 && IsPerParticle( property.ModifierInput, isReach );
	}
}
