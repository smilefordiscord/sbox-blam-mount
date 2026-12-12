using System;
using Halo2.Data;

namespace Halo2.Combat;

// Halo 2's zoom magnifications, as halo2.dll computes them.
public static class Zoom {
	// The camera's magnification at a zoom level: the weapon's own or the binoculars'.
	public static float Of( WeaponTag tag, int level ) => Of( tag, level, GameCombatData.Instance.Player );

	public static float Of( WeaponTag tag, int level, PlayerInformationTag player ) =>
		CombatSim.Binoculars( tag, level ) ? Binoculars( level, player ) : Magnification( tag, level );

	// A weapon's zoom: min x (max/min)^(level/(levels-1)), a bound of 0 or less counting as 1 and a single level giving min.
	public static float Magnification( WeaponTag tag, int level ) {
		var levels = tag?.MagnificationLevels ?? 0;
		if ( level < 0 || level >= levels ) return 1;
		var range = tag.MagnificationRange;
		var min = range is { Length: > 0 } && range[0] > 0 ? range[0] : 1;
		var max = range is { Length: > 1 } && range[1] > 0 ? range[1] : 1;
		var t = levels > 1 ? level / (float)(levels - 1) : 0;
		return min * MathF.Pow( max / min, t );
	}

	// The binoculars run linearly from min to max; a single level is max.
	static float Binoculars( int level, PlayerInformationTag player ) {
		if ( level < 0 || player?.BinocularsZoomRange is not { Length: > 1 } range ) return 1;
		var count = player.BinocularsZoomCount;
		var t = count == 1 ? 1 : level / (float)(count - 1);
		return range[0] + (range[1] - range[0]) * t;
	}
}
