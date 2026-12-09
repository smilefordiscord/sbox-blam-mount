namespace Blam;

// How an animation combines with the others playing, the same values in every game's animation graphs.
public enum AnimationType : ushort
{
	/// <summary>Poses the whole skeleton.</summary>
	Base = 0,
	/// <summary>Adds its movement on top of whatever base animation is playing.</summary>
	Overlay = 1,
	/// <summary>Poses only the nodes it animates, replacing the base animation there.</summary>
	Replacement = 2,
}
