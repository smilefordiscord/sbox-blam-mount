using System;

namespace Blam.Audio.Celt;

// The one CELT 0.11 custom mode FMOD encodes with: 44.1 kHz, 512 sample frames of four 128 sample short MDCTs, 22 bands.
// libcelt derives these tables from the rate and frame size at run time; they're written out here for this mode.
static class CeltMode
{
	public const int SampleRate = 44100;
	public const int FrameSize = 512;
	public const int ShortSize = 128;
	public const int Overlap = 128;
	public const int Bands = 22;
	// Frames are 2^LM short MDCTs long.
	public const int LM = 2;
	public const int Blocks = 1 << LM;

	public const int MaxFineBits = 8;
	public const int FineOffset = 21;
	public const int ThetaOffset = 4;
	public const int ThetaOffsetTwoPhase = 16;

	// Band edges in short MDCT bins.
	public static readonly short[] Edges = [0, 1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 14, 16, 18, 22, 26, 32, 38, 46, 56, 70, 90, 116];

	// log2 of each band's width in 1/8 bits.
	public static readonly short[] LogWidth = [0, 0, 0, 0, 0, 0, 0, 0, 8, 8, 8, 8, 8, 16, 16, 21, 21, 24, 27, 31, 35, 38];

	public const int AllocLevels = 11;

	// Bits per band at each quality level, in 1/32 bit per bin, interpolated from CELT's 2.5 ms table onto these bands.
	public static readonly byte[] Allocation =
	[
		0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
		90, 81, 76, 71, 66, 60, 54, 48, 40, 32, 27, 19, 18, 11, 2, 0, 0, 0, 0, 0, 0, 0,
		110, 101, 92, 86, 81, 75, 69, 64, 58, 49, 43, 38, 32, 27, 21, 15, 1, 0, 0, 0, 0, 0,
		118, 111, 104, 97, 89, 84, 79, 74, 70, 63, 57, 52, 47, 41, 33, 26, 15, 6, 0, 0, 0, 0,
		126, 119, 113, 107, 99, 93, 87, 82, 78, 70, 64, 59, 54, 48, 41, 34, 25, 18, 12, 0, 0, 0,
		134, 127, 121, 116, 109, 101, 95, 90, 85, 76, 70, 65, 60, 55, 48, 43, 35, 30, 23, 15, 9, 1,
		144, 137, 131, 126, 119, 111, 105, 100, 95, 86, 80, 75, 70, 65, 58, 53, 45, 40, 33, 25, 14, 1,
		152, 145, 139, 134, 127, 121, 115, 110, 105, 96, 90, 85, 80, 75, 68, 63, 55, 50, 43, 35, 19, 1,
		162, 155, 149, 144, 137, 131, 125, 120, 115, 106, 100, 95, 90, 85, 78, 73, 65, 60, 53, 45, 29, 1,
		172, 165, 159, 154, 147, 141, 135, 130, 125, 116, 110, 105, 100, 95, 88, 83, 75, 70, 63, 55, 44, 20,
		200, 200, 200, 200, 200, 200, 200, 200, 200, 196, 192, 187, 183, 179, 174, 170, 163, 159, 153, 147, 128, 104,
	];

	// Per band, the most bits it can usefully take at LM 2 (mono, stereo), before scaling by its size.
	public static readonly byte[][] Caps =
	[
		[185, 185, 185, 185, 185, 185, 185, 185, 193, 193, 193, 193, 193, 193, 193, 183, 183, 172, 163, 107, 52, 23],
		[207, 207, 207, 207, 207, 207, 207, 207, 204, 204, 204, 204, 204, 201, 201, 188, 188, 176, 166, 109, 53, 24],
	];

	// Where each band's pulse cost row starts in PulseCost, per split depth (LM -1 to 2).
	static readonly short[] PulseCostRow =
	[
		-1, -1, -1, -1, -1, -1, -1, -1, 0, 0, 0, 0, 0, 41, 41, 82, 82, 123, 164, 205, 235, 255,
		0, 0, 0, 0, 0, 0, 0, 0, 41, 41, 41, 41, 41, 123, 123, 271, 271, 307, 235, 333, 347, 358,
		41, 41, 41, 41, 41, 41, 41, 41, 123, 123, 123, 123, 123, 307, 307, 367, 367, 384, 347, 397, 406, 414,
		123, 123, 123, 123, 123, 123, 123, 123, 307, 307, 307, 307, 307, 384, 384, 421, 421, 431, 406, 439, 446, 452,
	];

	// One row per vector size: the highest pulse level, then the cost in 1/8 bits minus one of each level's codebook.
	static readonly byte[] PulseCost =
	[
		40, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
		40, 15, 23, 28, 31, 34, 36, 38, 39, 41, 42, 43, 44, 45, 46, 47, 47, 49, 50, 51, 52, 53, 54, 55, 55, 57, 58, 59, 60, 61, 62, 63, 63, 65, 66, 67, 68, 69, 70, 71, 71,
		40, 20, 33, 41, 48, 53, 57, 61, 64, 66, 69, 71, 73, 75, 76, 78, 80, 82, 85, 87, 89, 91, 92, 94, 96, 98, 101, 103, 105, 107, 108, 110, 112, 114, 117, 119, 121, 123, 124, 126, 128,
		40, 23, 39, 51, 60, 67, 73, 79, 83, 87, 91, 94, 97, 100, 102, 105, 107, 111, 115, 118, 121, 124, 126, 129, 131, 135, 139, 142, 145, 148, 150, 153, 155, 159, 163, 166, 169, 172, 174, 177, 179,
		40, 26, 45, 59, 70, 79, 87, 94, 100, 105, 110, 114, 118, 122, 125, 128, 131, 136, 141, 146, 150, 153, 157, 160, 163, 168, 173, 178, 182, 185, 189, 192, 195, 200, 205, 210, 214, 217, 221, 224, 227,
		29, 30, 52, 70, 85, 98, 109, 118, 126, 134, 141, 147, 153, 158, 163, 168, 172, 180, 188, 194, 200, 205, 211, 215, 220, 228, 235, 242, 248, 253,
		19, 34, 61, 83, 101, 118, 132, 145, 157, 167, 177, 186, 194, 202, 209, 216, 222, 234, 245, 254,
		15, 37, 67, 92, 113, 133, 150, 165, 180, 193, 205, 216, 227, 237, 246, 254,
		35, 28, 49, 65, 78, 89, 99, 107, 114, 120, 126, 132, 136, 141, 145, 149, 153, 159, 165, 171, 176, 180, 185, 189, 192, 199, 205, 211, 216, 220, 225, 229, 232, 239, 245, 251,
		25, 31, 55, 75, 91, 105, 117, 128, 138, 146, 154, 161, 168, 174, 180, 185, 190, 200, 208, 215, 222, 229, 235, 240, 245, 255,
		13, 38, 68, 94, 117, 137, 155, 171, 186, 200, 213, 225, 236, 247,
		10, 42, 77, 107, 133, 157, 179, 200, 219, 236, 253,
		8, 45, 83, 116, 145, 172, 197, 221, 242,
		16, 36, 65, 89, 110, 128, 144, 159, 173, 185, 196, 207, 217, 226, 234, 242, 250,
		12, 39, 71, 99, 123, 144, 164, 182, 198, 214, 228, 241, 253,
		8, 46, 84, 118, 149, 177, 202, 227, 249,
		7, 50, 93, 131, 165, 197, 227, 255,
		6, 53, 99, 140, 177, 212, 245,
		9, 44, 81, 113, 142, 168, 192, 214, 235, 255,
		7, 47, 87, 123, 155, 184, 212, 237,
		6, 54, 100, 142, 181, 217, 250,
		5, 58, 109, 155, 197, 237,
		5, 61, 115, 164, 209, 252,
	];

	// Mean log2 energy of each band, which the coded energies are relative to.
	public static readonly float[] MeanEnergy =
	[
		6.437500f, 6.250000f, 5.750000f, 5.312500f, 5.062500f, 4.812500f, 4.500000f, 4.375000f, 4.875000f, 4.687500f, 4.562500f,
		4.437500f, 4.875000f, 4.625000f, 4.312500f, 4.500000f, 4.375000f, 4.625000f, 4.750000f, 4.437500f, 3.750000f, 3.750000f,
	];

	// Coarse energy Laplace models for 480 sample frames (inter, intra): per band the probability of zero and the decay, both Q8.
	public static readonly byte[][] EnergyModel =
	[
		[61, 90, 93, 60, 105, 42, 107, 41, 110, 45, 116, 38, 113, 38, 112, 38, 124, 26, 132, 27, 136, 19, 140, 20, 155, 14, 159, 16, 158, 18, 170, 13, 177, 10, 187, 8, 192, 6, 175, 9, 159, 10],
		[21, 178, 59, 110, 71, 86, 75, 85, 84, 83, 91, 66, 88, 73, 87, 72, 92, 75, 98, 72, 105, 58, 107, 54, 115, 52, 114, 55, 112, 56, 129, 51, 132, 40, 150, 33, 140, 29, 98, 35, 77, 42],
	];

	// The MDCT window, a power complementary sine of a sine over the overlap.
	public static readonly float[] Window = MakeWindow();

	static float[] MakeWindow()
	{
		var window = new float[Overlap];
		for ( var i = 0; i < Overlap; i++ )
		{
			var s = Math.Sin( 0.5 * Math.PI * (i + 0.5) / Overlap );
			window[i] = (float)Math.Sin( 0.5 * Math.PI * s * s );
		}

		return window;
	}

	public static int Width( int band ) => Edges[band + 1] - Edges[band];

	// Pulse levels 0-7 are 0-7 pulses, then the count grows by an eighth of an octave per level.
	public static int PulsesAt( int level ) => level < 8 ? level : (8 + (level & 7)) << ((level >> 3) - 1);

	// The cost of the highest pulse level of a band split down to lm, past which it splits again.
	public static int MaxLevelCost( int band, int lm )
	{
		var row = PulseCostRow[(lm + 1) * Bands + band];
		return PulseCost[row + PulseCost[row]];
	}

	// The pulse level whose cost is closest to bits, ties going to the lower one.
	public static int LevelForBits( int band, int lm, int bits )
	{
		var row = PulseCostRow[(lm + 1) * Bands + band];
		var lo = 0;
		int hi = PulseCost[row];
		bits--;
		for ( var i = 0; i < 6; i++ )
		{
			var mid = (lo + hi + 1) >> 1;
			if ( PulseCost[row + mid] >= bits )
				hi = mid;
			else
				lo = mid;
		}

		var below = lo == 0 ? -1 : PulseCost[row + lo];
		return bits - below <= PulseCost[row + hi] - bits ? lo : hi;
	}

	public static int BitsForLevel( int band, int lm, int level ) => level == 0 ? 0 : PulseCost[PulseCostRow[(lm + 1) * Bands + band] + level] + 1;
}
