using System;
using System.Buffers.Binary;
using Blam.Gen3.Tags;
using Xunit;

namespace Blam.Tests.Tier1;

public sealed class Gen3ParticleInputsTests
{
	// Builds a minimal Gen3Function blob (0x20-byte header) for Identity or ConstantRange testing.
	static byte[] ScalarBlob( byte type, byte flags, float min, float max )
	{
		var data = new byte[0x20];
		data[0] = type;
		data[1] = flags;
		data[2] = 0;
		BinaryPrimitives.WriteSingleLittleEndian( data.AsSpan( 0x04 ), min );
		BinaryPrimitives.WriteSingleLittleEndian( data.AsSpan( 0x08 ), max );
		return data;
	}

	[Fact]
	public void ReachInputsMap18Through27AndPreserveSystemSlotsAcrossParticles()
	{
		var inputs = new float[Gen3ParticleInputs.Count];
		Gen3ParticleInputs.WriteSystem( inputs, isReach: true,
			systemAge: 0.4f, systemRandom: 0.25f,
			correlation1: 0.11f, correlation2: 0.22f, correlation3: 0.33f, correlation4: 0.44f,
			locationLod: 0.75f, gameTime: 12.5f, effectA: 0.8f, effectB: 0.6f, locationRandom: 0.9f );

		Assert.Equal( 0.33f, inputs[26], 6 );
		Assert.Equal( 0.44f, inputs[27], 6 );
		Assert.Equal( 0f, inputs[21], 6 );

		Gen3ParticleInputs.WriteParticle( inputs, isReach: true,
			age: 0.5f, emitTime: 0.2f, rotation: 1.35f, random: 0.7f,
			c1: 0.1f, c2: 0.2f, c3: 0.3f, c4: 0.4f,
			c5: 0.51f, c6: 0.62f, c7: 0.73f, c8: 0.84f,
			speed: 15f, simA: 0.42f, simB: 0.68f );

		Assert.Equal( 0.42f, inputs[18], 6 );
		Assert.Equal( 0.68f, inputs[19], 6 );
		Assert.Equal( 1.5f, inputs[20], 6 );
		Assert.Equal( 0f, inputs[21], 6 );
		Assert.Equal( 0.51f, inputs[22], 6 );
		Assert.Equal( 0.62f, inputs[23], 6 );
		Assert.Equal( 0.73f, inputs[24], 6 );
		Assert.Equal( 0.84f, inputs[25], 6 );
		Assert.Equal( 0.33f, inputs[26], 6 );
		Assert.Equal( 0.44f, inputs[27], 6 );
		Assert.Equal( 0.35f, inputs[(int)ParticleInput.ParticleRotation], 5 );

		// Second particle overwrites all per-particle slots without leaking the first particle's values.
		Gen3ParticleInputs.WriteParticle( inputs, isReach: true,
			age: 0.1f, emitTime: 0.3f, rotation: 0.25f, random: 0.15f,
			c1: 0.9f, c2: 0.8f, c3: 0.7f, c4: 0.6f,
			c5: 0.05f, c6: 0.15f, c7: 0.25f, c8: 0.35f,
			speed: 0f, simA: 0f, simB: 0f );

		Assert.Equal( 0f, inputs[18], 6 );
		Assert.Equal( 0f, inputs[19], 6 );
		Assert.Equal( 0f, inputs[20], 6 );
		Assert.Equal( 0f, inputs[21], 6 );
		Assert.Equal( 0.05f, inputs[22], 6 );
		Assert.Equal( 0.15f, inputs[23], 6 );
		Assert.Equal( 0.25f, inputs[24], 6 );
		Assert.Equal( 0.35f, inputs[25], 6 );
		Assert.Equal( 0.33f, inputs[26], 6 );
		Assert.Equal( 0.44f, inputs[27], 6 );
	}

	[Fact]
	public void Halo3AndOdstInputsKeepExistingLayout()
	{
		var inputs = new float[Gen3ParticleInputs.Count];
		Gen3ParticleInputs.WriteSystem( inputs, isReach: false,
			systemAge: 0.3f, systemRandom: 0.2f,
			correlation1: 0.11f, correlation2: 0.22f, correlation3: 0.33f, correlation4: 0.44f,
			locationLod: 1f, gameTime: 5f, effectA: 1f, effectB: 0.5f, locationRandom: 0.7f );
		Gen3ParticleInputs.WriteParticle( inputs, isReach: false,
			age: 0.5f, emitTime: 0.1f, rotation: 0.2f, random: 0.4f,
			c1: 0.1f, c2: 0.2f, c3: 0.3f, c4: 0.4f,
			c5: 0.51f, c6: 0.62f, c7: 0.73f, c8: 0.84f,
			speed: 20f, simA: 0.5f, simB: 0.7f );

		Assert.Equal( 0f, inputs[18], 6 );
		Assert.Equal( 0f, inputs[19], 6 );
		Assert.Equal( 0f, inputs[20], 6 );
		Assert.Equal( 0.51f, inputs[21], 6 );
		Assert.Equal( 0.62f, inputs[22], 6 );
		Assert.Equal( 0.73f, inputs[23], 6 );
		Assert.Equal( 0.84f, inputs[24], 6 );
		Assert.Equal( 0f, inputs[25], 6 );
		Assert.Equal( 0f, inputs[26], 6 );
		Assert.Equal( 0f, inputs[27], 6 );
	}

	[Fact]
	public void PropertyEvaluateUsesReachInputsForCurvesRangesAndModifiers()
	{
		var inputs = new float[Gen3ParticleInputs.Count];
		Gen3ParticleInputs.WriteSystem( inputs, isReach: true, 0, 0, 0.1f, 0.2f, 0.25f, 0.75f, 1f, 0, 1f, 1f, 0 );
		Gen3ParticleInputs.WriteParticle( inputs, isReach: true, 0.5f, 0, 0, 0, 0.1f, 0.2f, 0.3f, 0.4f, 0.2f, 0.4f, 0.6f, 0.8f, speed: 5f, simA: 0.6f, simB: 0.3f );

		// Input 18 (ParticleSimulationA) drives identity [2..10] -> 2 + 8 * 0.6 = 6.8.
		var simAProp = new ParticleProperty( (ParticleInput)18, 0, 0, 0, new Gen3Function( ScalarBlob( Gen3Function.Identity, 0x30, 2f, 10f ) ) );
		Assert.Equal( 6.8f, simAProp.Evaluate( inputs ), 4 );

		// Input 20 (ParticleVelocity = 5 * 0.1 = 0.5) drives identity [0.5..5] -> 2.75, and as a multiplier scales constant 4 -> 2.0.
		var velProp = new ParticleProperty( (ParticleInput)20, 0, 0, 0, new Gen3Function( ScalarBlob( Gen3Function.Identity, 0x30, 0.5f, 5f ) ) );
		Assert.Equal( 2.75f, velProp.Evaluate( inputs ), 4 );
		var velMod = new ParticleProperty( ParticleInput.ParticleAge, 0, 2, (ParticleInput)20, new Gen3Function( ScalarBlob( Gen3Function.Constant, 0x30, 4f, 4f ) ) );
		Assert.Equal( 2.0f, velMod.Evaluate( inputs ), 4 );

		// Input 21 (Invalid) evaluates as 0 in Reach.
		var invalidProp = new ParticleProperty( (ParticleInput)21, 0, 0, 0, new Gen3Function( ScalarBlob( Gen3Function.Identity, 0x30, 10f, 20f ) ) );
		Assert.Equal( 10f, invalidProp.Evaluate( inputs ), 4 );

		// Inputs 22-25 (ParticleCorrelation5-8) and 26-27 (SystemCorrelation3-4) drive constant range interpolation.
		var range25 = new ParticleProperty( ParticleInput.ParticleAge, (ParticleInput)25, 0, 0, new Gen3Function( ScalarBlob( Gen3Function.Constant, 0x31, 0f, 10f ) ) );
		Assert.Equal( 8.0f, range25.Evaluate( inputs ), 4 );
		var range27 = new ParticleProperty( ParticleInput.SystemAge, (ParticleInput)27, 0, 0, new Gen3Function( ScalarBlob( Gen3Function.Constant, 0x31, 0f, 4f ) ) );
		Assert.Equal( 3.0f, range27.Evaluate( inputs ), 4 );
	}

	[Fact]
	public void PerParticleClassificationMatchesGameInputLayout()
	{
		Assert.True( Gen3ParticleInputs.IsPerParticle( (ParticleInput)18, isReach: true ) );
		Assert.True( Gen3ParticleInputs.IsPerParticle( (ParticleInput)19, isReach: true ) );
		Assert.True( Gen3ParticleInputs.IsPerParticle( (ParticleInput)20, isReach: true ) );
		Assert.False( Gen3ParticleInputs.IsPerParticle( (ParticleInput)21, isReach: true ) );
		Assert.True( Gen3ParticleInputs.IsPerParticle( (ParticleInput)22, isReach: true ) );
		Assert.True( Gen3ParticleInputs.IsPerParticle( (ParticleInput)25, isReach: true ) );
		Assert.False( Gen3ParticleInputs.IsPerParticle( (ParticleInput)26, isReach: true ) );
		Assert.False( Gen3ParticleInputs.IsPerParticle( (ParticleInput)27, isReach: true ) );

		Assert.False( Gen3ParticleInputs.IsPerParticle( (ParticleInput)18, isReach: false ) );
		Assert.False( Gen3ParticleInputs.IsPerParticle( (ParticleInput)20, isReach: false ) );
		Assert.True( Gen3ParticleInputs.IsPerParticle( (ParticleInput)21, isReach: false ) );
		Assert.True( Gen3ParticleInputs.IsPerParticle( (ParticleInput)24, isReach: false ) );
		Assert.False( Gen3ParticleInputs.IsPerParticle( (ParticleInput)25, isReach: false ) );

		var reachSimA = new ParticleProperty( (ParticleInput)18, 0, 0, 0, new Gen3Function( ScalarBlob( Gen3Function.Identity, 0x30, 0f, 1f ) ) );
		Assert.True( Gen3ParticleInputs.UsesPerParticle( reachSimA, isReach: true ) );
		Assert.False( Gen3ParticleInputs.UsesPerParticle( reachSimA, isReach: false ) );

		var constantOnly = new ParticleProperty( (ParticleInput)22, 0, 0, 0, new Gen3Function( ScalarBlob( Gen3Function.Constant, 0x30, 1f, 1f ) ) );
		Assert.False( Gen3ParticleInputs.UsesPerParticle( constantOnly, isReach: true ) );

		Assert.True( Gen3ParticleInputs.IsReachGame( "haloreach" ) );
		Assert.True( Gen3ParticleInputs.IsReachGame( "HaloReach" ) );
		Assert.False( Gen3ParticleInputs.IsReachGame( "halo3" ) );
		Assert.False( Gen3ParticleInputs.IsReachGame( "halo3odst" ) );
		Assert.False( Gen3ParticleInputs.IsReachGame( null ) );
	}
}
