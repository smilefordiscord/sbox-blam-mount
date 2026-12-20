using System;
using System.Collections.Generic;
using System.Linq;
using Blam.Halo3.Tags;

namespace Blam.Halo3;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// The seven Halo: Reach multiplayer armor abilities.
public enum ReachArmorAbilityKind
{
	Sprint = 0,
	Jetpack = 1,
	ArmorLock = 2,
	ActiveCamo = 3,
	Hologram = 4,
	DropShield = 5,
	Evade = 6,
}

// Reach eqip +0x244 equipment flags bitmask.
[Flags]
public enum ReachEquipmentFlags : uint
{
	None = 0,
	PathfindingObstacle = 1u << 0,
	DangerousToAi = 1u << 1,
	NeverDroppedByAi = 1u << 2,
	ProtectsParentFromAoe = 1u << 3,
	ThirdPersonCameraWhileActive = 1u << 4,
	ThirdPersonCameraAlways = 1u << 5,
	HideReticuleWhileActive = 1u << 6,
	CannotBeActiveWhileAirborne = 1u << 7,
	CannotActivateWhileAirborne = 1u << 8,
	CannotActivateWhileStandingOnBiped = 1u << 9,
	CannotBeActiveInVehicle = 1u << 10,
	DeactivatedByFiringWeapon = 1u << 11,
	DeactivatedByMelee = 1u << 12,
	DeactivatedByGrenade = 1u << 13,
	SuppressesDeviceInteraction = 1u << 14,
	UseForcedPrimaryChangeColor = 1u << 15,
	UseForcedSecondaryChangeColor = 1u << 16,
	DuckSoundWhileActive = 1u << 17,
	BlocksTrackingWhileActive = 1u << 18,
	ReadiesWeaponOnDeactivation = 1u << 19,
	DropsSupportWeaponsOnActivation = 1u << 20,
	HidesWeaponOnActivation = 1u << 21,
	CannotBePickedUpByPlayer = 1u << 22,
	DoesNotActivateFromPrediction = 1u << 23,
}

// Reach eqip +0x24A activation mode.
public enum ReachActivationType : sbyte
{
	Toggle = 0,
	Hold = 1,
}

// One object attachment on a Reach equipment tag (obje +0x104, 0x20 bytes).
public sealed record ReachEquipmentAttachment(
	string TagPath,
	string TagClass,
	string Marker,
	byte Flags,
	string PrimaryScale,
	string SecondaryScale );

// Reach eqip +0x280 override camera block (0x78 bytes) and its resolved trak control points.
public sealed record ReachOverrideCamera(
	ushort Flags,
	string Marker,
	float PitchAutoLevelRad,
	float PitchMinRad,
	float PitchMaxRad,
	float OverrideFovRad,
	string TrackTagPath,
	IReadOnlyList<Vector3> TrackPoints );

// Reach eqip +0x298 spawner block (0x34 bytes).
public sealed record ReachSpawnerData(
	string SpawnedObjectTag,
	string SpawnedEffectTag,
	float SpawnRadius,
	float SpawnZOffset,
	float SpawnAreaRadius,
	float SpawnVelocity,
	short Type );

// Reach eqip +0x2A4 proximity mine block (0x30 bytes).
public sealed record ReachProximityMineData(
	string ExplosionEffectTag,
	string ExplosionDamageTag,
	float ArmTime,
	float SelfDestructTime,
	float TriggerTime,
	float TriggerVelocity );

// Reach eqip +0x2B0 motion tracker noise block (0x10 bytes).
public sealed record ReachMotionTrackerNoiseData(
	float ArmTime,
	float NoiseRadius,
	int NoiseCount,
	float FlashRadius );

// Key fields read from a Reach jpt! tag referenced by an armor ability.
public sealed record ReachDamageEffectSummary(
	string TagPath,
	float RadiusMin,
	float RadiusMax,
	float AoeCoreRadius,
	float DamageLower,
	float DamageUpperMin,
	float DamageUpperMax,
	float Stun,
	float StunTime,
	float InstantaneousAcceleration,
	float EmpRadius,
	uint Flags,
	ushort SideEffect,
	string SoundTag )
{
	public bool DoesNotHurtOwner => (Flags & (1u << 0)) != 0;
	public bool DoesNotHurtFriends => (Flags & (1u << 4)) != 0;
	public bool OnlyHurtsShields => (Flags & (1u << 7)) != 0;
	public bool IsEmp => SideEffect == 3;
}

// Key fields read from a Reach cddf tag referenced by an armor ability.
public sealed record ReachCollisionDamageSummary(
	string TagPath,
	float ApplyScale,
	float FriendlyScale,
	float MinVelocityGame,
	float AbsoluteScale,
	float AbsoluteFriendlyScale,
	float MinVelocityAbsolute );

// One entry in Reach eqip invincibility +0x74 threshold effects (0x18 bytes).
public sealed record ReachInvincibilityThreshold(
	float ThresholdEnergyBurned,
	float EnergyAdjustment,
	string EffectTag,
	ReachDamageEffectSummary Damage );

// Reach eqip +0x2C8 invincibility mode block (0x80 bytes).
public sealed record ReachInvincibilityData(
	string MaterialName,
	short MaterialIndex,
	float ShieldRechargeRate,
	float ShieldMaxRecharge,
	ReachCollisionDamageSummary OverrideCollisionDamage,
	ReachDamageEffectSummary AiMeleeReflect,
	ReachDamageEffectSummary PlayerMeleeReflect,
	string LoopShieldName,
	string PostShieldName,
	Halo3Function PostShieldFunction,
	float MaxVerticalVelocity,
	Halo3Function ActiveVerticalDamping,
	IReadOnlyList<ReachInvincibilityThreshold> Thresholds );

// Reach eqip +0x2D4 tree of life block (0x0C bytes).
public sealed record ReachTreeOfLifeData(
	uint Flags,
	string OriginMarker,
	float Radius )
{
	public bool UnStunsShields => (Flags & 1u) != 0;
	public bool UnStunsBody => (Flags & 2u) != 0;
}

// Reach eqip +0x2EC player trait field block (0x1C bytes), appearance active camo enum values.
public sealed record ReachPlayerTraitFieldData(
	byte ActiveCamoTrait,
	byte InactiveCamoTrait );

// Reach eqip +0x358 jetpack block (0x2C bytes).
public sealed record ReachJetpackData(
	Halo3Function ThrustToAcceleration,
	float ThrustAttackTime,
	float ThrustDecayTime,
	float NegativeVelocityAccelerationScale,
	float AirborneAccelerationScale,
	float GroundedAccelerationMagnitude,
	float LandingAnticipationTime );

// Reach eqip +0x364 hologram block (0x60 bytes).
public sealed record ReachHologramData(
	float Duration,
	int CollisionGroup,
	string CreationEffectTag,
	string AttachedEffectTag,
	string AttachedEffectMarker,
	string DestructionEffectTag,
	float ShimmerDecreaseRate,
	float ShimmerBulletPing,
	Halo3Function ShimmerToCamo );

// Reach eqip +0x37C special move block (0x10 bytes).
public sealed record ReachSpecialMoveData(
	string Forward,
	string Left,
	string Backward,
	string Right );

// All tag-driven data for one Halo: Reach eqip tag (0x424 bytes).
public sealed record ReachEquipmentDefinition
{
	public required string TagPath { get; init; }
	public string ModelTagPath { get; init; }
	public float BoundingRadius { get; init; }
	public string CreationEffectTag { get; init; }
	public float GroundScale { get; init; }
	public float MediumArmedScale { get; init; }
	public float MediumStowedScale { get; init; }
	public float? PackColorValue { get; init; }
	public IReadOnlyList<ReachEquipmentAttachment> Attachments { get; init; } = [];

	public float WarmupTime { get; init; }
	public float Duration { get; init; }
	public float CooldownTime { get; init; }
	public float PhantomVolumeActivationTime { get; init; }
	public float EnergyRecoveryTime { get; init; }
	public float MinimumActivationEnergy { get; init; }
	public float ActivationEnergyCost { get; init; }
	public float DeactivationEnergyCost { get; init; }
	public float ActiveEnergyRate { get; init; }
	public float RechargeRate { get; init; }
	public Halo3Function MovementSpeedToEnergyRate { get; init; } = Halo3Function.Empty;
	public float MovementSpeedDomain { get; init; }
	public ReachEquipmentFlags Flags { get; init; }
	public short Charges { get; init; }
	public ReachActivationType ActivationType { get; init; }
	public sbyte ObjectNoiseAdjustment { get; init; }
	public string UnitStowMarkerName { get; init; }

	public ReachOverrideCamera OverrideCamera { get; init; }
	public ReachSpawnerData Spawner { get; init; }
	public ReachProximityMineData ProximityMine { get; init; }
	public ReachMotionTrackerNoiseData MotionTrackerNoise { get; init; }
	public ReachInvincibilityData Invincibility { get; init; }
	public ReachTreeOfLifeData TreeOfLife { get; init; }
	public ReachPlayerTraitFieldData PlayerTraitField { get; init; }
	public ReachJetpackData Jetpack { get; init; }
	public ReachHologramData Hologram { get; init; }
	public ReachSpecialMoveData SpecialMove { get; init; }
	public bool HasSprint { get; init; }

	public byte DamageReportingType { get; init; }
	public string HudInterfaceTag { get; init; }
	public string PickupSoundTag { get; init; }
	public string DisabledSoundTag { get; init; }
	public string ActivateEffectTag { get; init; }
	public string LoopingEffectTag { get; init; }
	public string DeactivationEffectTag { get; init; }
	public string EnergyChargedEffectTag { get; init; }
	public string ActivationAnimation { get; init; }
	public string ActiveAnimation { get; init; }
	public string DeactivateAnimation { get; init; }
	public string ActiveAnimationStance { get; init; }

	public bool HasFlag( ReachEquipmentFlags flag ) => (Flags & flag) != 0;

	public float EvaluateMoveSpeedEnergyRate( float speedWuPerSec )
	{
		if ( MovementSpeedToEnergyRate.IsEmpty || !(MovementSpeedDomain > 0f) )
			return 0f;
		return MovementSpeedToEnergyRate.Evaluate( Math.Clamp( speedWuPerSec / MovementSpeedDomain, 0f, 1f ) );
	}
}

// Reach matg +0x468 player information sprint and run fields (element 0xF4 bytes).
public sealed record ReachSprintGlobals(
	float WalkSpeed,
	float RunForward,
	float RunBackward,
	float RunSideways,
	float RunAcceleration,
	float SneakForward,
	float AirborneAcceleration,
	float SecondsToStart,
	float SecondsToFullSpeed,
	float DecayRate,
	float FullSpeedMultiplier,
	float TurnMultiplier,
	float MaxLookYawVelocityRad,
	float MaxLookPitchVelocityRad,
	float MinMomentumVelocity,
	string Stance );

// One active camo level entry in Reach matg +0x5E4 -> +0x48 (0x24 bytes).
public sealed record ReachCamoLevel(
	float GrenadePenalty,
	float MeleePenalty,
	float MinDinged,
	float InterpTime,
	Halo3Function SpeedToMaxCamo );

// Reach matg +0x5E4 active camo block (0x54 bytes).
public sealed record ReachActiveCamoGlobals(
	float BipedSpeedReference,
	float VehicleSpeedReference,
	Halo3Function CamoToDistortion,
	Halo3Function CamoToTransparency,
	Halo3Function CamoDistortionTexture,
	IReadOnlyList<ReachCamoLevel> Levels )
{
	// Active camo trait enum values 2..5 map onto CamoLevels[0..3].
	public ReachCamoLevel ForTrait( byte traitValue )
	{
		if ( Levels.Count == 0 )
			return null;
		var index = Math.Clamp( traitValue - 2, 0, Levels.Count - 1 );
		return Levels[index];
	}
}

// One named damage section from a Reach hlmt tag (hlmt +0xCC -> +0xE0, 0xC0 bytes).
public sealed record ReachShieldSection(
	string Name,
	float Vitality,
	string ShieldMaterial,
	float StunTime,
	float RechargeTime,
	float PreDecayTime,
	float DecayTime );

// Decoy biped metadata referenced by spartan bipd +0x170 hologram unit.
public sealed record ReachHologramBipedData(
	string TagPath,
	string ModelTagPath,
	uint ObjectFlags,
	float MaxVitality )
{
	public bool DoesNotCastShadow => (ObjectFlags & 1u) != 0;
}

// Root-motion displacement per 30 Hz frame decoded from spartans.jmad for an evade dive.
public sealed record ReachDiveTrack(
	string AnimationName,
	int FrameCount,
	float DurationSeconds,
	IReadOnlyList<Vector2> FrameDeltasWu )
{
	public Vector2 TotalDisplacementWu
	{
		get
		{
			var sum = Vector2.Zero;
			for ( var i = 0; i < FrameDeltasWu.Count; i++ )
				sum += FrameDeltasWu[i];
			return sum;
		}
	}

	// Horizontal displacement velocity (wu/s) at elapsed seconds into the dive.
	public Vector2 SampleVelocityWuPerSec( float elapsedSeconds )
	{
		if ( FrameDeltasWu.Count == 0 )
			return Vector2.Zero;
		var f = elapsedSeconds * 30f;
		var i0 = Math.Clamp( (int)MathF.Floor( f ), 0, FrameDeltasWu.Count - 1 );
		var i1 = Math.Min( i0 + 1, FrameDeltasWu.Count - 1 );
		var frac = Math.Clamp( f - i0, 0f, 1f );
		var delta = Vector2.Lerp( FrameDeltasWu[i0], FrameDeltasWu[i1], frac );
		return delta * 30f;
	}
}

// Spawned drop_shield_shield dome parameters read from its eqip, hlmt and coll tags.
public sealed record ReachDropShieldDomeData(
	ReachEquipmentDefinition Equipment,
	float MaxVitality,
	float ShieldVitality,
	float StunTime,
	float RechargeTime,
	float CollisionRadiusWu );

// Complete set of Halo: Reach armor ability tag data read from a single cache file.
public sealed class ReachArmorAbilityCatalog
{
	public IReadOnlyDictionary<ReachArmorAbilityKind, ReachEquipmentDefinition> Abilities { get; init; } =
		new Dictionary<ReachArmorAbilityKind, ReachEquipmentDefinition>();
	public ReachDropShieldDomeData DropShieldDome { get; init; }
	public ReachSprintGlobals Sprint { get; init; }
	public ReachActiveCamoGlobals ActiveCamo { get; init; }
	public ReachHologramBipedData HologramBiped { get; init; }
	public ReachShieldSection SpartanBody { get; init; }
	public ReachShieldSection ArmorLockLoopShield { get; init; }
	public ReachShieldSection ArmorLockPostShield { get; init; }
	public float SpartanJumpVelocity { get; init; }
	public float SpartanCapsuleRadius { get; init; }
	public float SpartanHeightStanding { get; init; }
	public float SpartanHeightCrouching { get; init; }
	public string SpartanEquipmentVariant { get; init; }
	public string HealthStationRechargeEffect { get; init; }
	public IReadOnlyDictionary<string, ReachDiveTrack> DiveTracks { get; init; } =
		new Dictionary<string, ReachDiveTrack>( StringComparer.OrdinalIgnoreCase );
	public IReadOnlyDictionary<string, float> AnimationDurations { get; init; } =
		new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );

	public ReachEquipmentDefinition Get( ReachArmorAbilityKind kind ) =>
		Abilities.TryGetValue( kind, out var def ) ? def : null;
}

// Engine-free reader for Halo: Reach armor abilities (eqip, matg, bipd, hlmt, coll, jmad, trak, jpt!, cddf).
public static class ReachArmorAbilityReader
{
	public static readonly (ReachArmorAbilityKind Kind, string TagPath, string Title, string PrefabName)[] Entries =
	[
		(ReachArmorAbilityKind.Sprint, @"objects\equipment\sprint\sprint", "Sprint", "sprint"),
		(ReachArmorAbilityKind.Jetpack, @"objects\equipment\jet_pack\jet_pack", "Jetpack", "jet_pack"),
		(ReachArmorAbilityKind.ArmorLock, @"objects\equipment\armor_lockup\armor_lockup", "Armor Lock", "armor_lock"),
		(ReachArmorAbilityKind.ActiveCamo, @"objects\equipment\active_camouflage\active_camouflage", "Active Camouflage", "active_camo"),
		(ReachArmorAbilityKind.Hologram, @"objects\equipment\hologram\hologram", "Hologram", "hologram"),
		(ReachArmorAbilityKind.DropShield, @"objects\equipment\drop_shield\drop_shield", "Drop Shield", "drop_shield"),
		(ReachArmorAbilityKind.Evade, @"objects\equipment\evade\evade", "Evade", "evade"),
	];

	public static ReachArmorAbilityCatalog Read( CacheFile cache )
	{
		if ( cache is null || !cache.HasTags || cache.Game.Ident != Gen3Game.HaloReach.Ident )
			return null;

		var abilities = new Dictionary<ReachArmorAbilityKind, ReachEquipmentDefinition>();
		foreach ( var (kind, tagPath, _, _) in Entries )
		{
			if ( cache.FindTag( tagPath, "eqip" ) is { Address: not 0 } eqip )
				abilities[kind] = ReadEquipment( eqip );
		}

		ReachDropShieldDomeData dome = null;
		if ( abilities.TryGetValue( ReachArmorAbilityKind.DropShield, out var dropDef )
			&& dropDef.Spawner?.SpawnedObjectTag is { Length: > 0 } domePath
			&& cache.FindTag( domePath.Replace( '/', '\\' ), "eqip" ) is { Address: not 0 } domeTag )
		{
			dome = ReadDropShieldDome( domeTag );
		}

		var sprint = ReadSprintGlobals( cache );
		var activeCamo = ReadActiveCamoGlobals( cache );

		ReachHologramBipedData holoBiped = null;
		ReachShieldSection spartanBody = null;
		ReachShieldSection alLoop = null;
		ReachShieldSection alPost = null;
		var jumpVelocity = 0f;
		var capsuleRadius = 0f;
		var heightStanding = 0f;
		var heightCrouching = 0f;
		string equipVariant = null;
		string healthStationFx = null;
		var diveTracks = new Dictionary<string, ReachDiveTrack>( StringComparer.OrdinalIgnoreCase );
		var animDurations = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );

		if ( PlayerRepresentation.SpartanUnit( cache ) is { Address: not 0 } spartan )
		{
			var bd = spartan.Data;
			jumpVelocity = bd.F32( 0x4F0 );
			heightStanding = bd.F32( 0x5EC );
			heightCrouching = bd.F32( 0x5F0 );
			capsuleRadius = bd.F32( 0x5F4 );
			equipVariant = bd.StringId( 0x3F8 );
			healthStationFx = RefPath( bd.Reference( 0x5A8 ) );

			if ( bd.Reference( 0x170 ) is { Address: not 0 } holoUnit )
				holoBiped = ReadHologramBiped( holoUnit );

			if ( bd.Reference( 0x64 ) is { Address: not 0 } hlmtTag )
			{
				var sections = ReadDamageSections( hlmtTag );
				spartanBody = sections.FirstOrDefault( s => string.Equals( s.Name, "body", StringComparison.OrdinalIgnoreCase ) );
				if ( abilities.TryGetValue( ReachArmorAbilityKind.ArmorLock, out var alDef ) && alDef.Invincibility is { } inv )
				{
					alLoop = sections.FirstOrDefault( s => string.Equals( s.Name, inv.LoopShieldName, StringComparison.OrdinalIgnoreCase ) );
					alPost = sections.FirstOrDefault( s => string.Equals( s.Name, inv.PostShieldName, StringComparison.OrdinalIgnoreCase ) );
				}

				if ( new ModelTag( hlmtTag ).Animation is { Address: not 0 } jmadTag )
				{
					var graph = new AnimationGraphTag( jmadTag );
					if ( abilities.TryGetValue( ReachArmorAbilityKind.Evade, out var evadeDef ) && evadeDef.SpecialMove is { } sm )
					{
						foreach ( var name in new[] { sm.Forward, sm.Backward, sm.Left, sm.Right } )
						{
							if ( !string.IsNullOrEmpty( name ) && !diveTracks.ContainsKey( name ) && ReadDiveTrack( graph, name ) is { } track )
								diveTracks[name] = track;
						}
					}

					foreach ( var def in abilities.Values )
					{
						RecordAnimDuration( graph, def.ActivationAnimation, animDurations );
						RecordAnimDuration( graph, def.ActiveAnimation, animDurations );
						RecordAnimDuration( graph, def.DeactivateAnimation, animDurations );
					}
				}
			}
		}

		return new ReachArmorAbilityCatalog
		{
			Abilities = abilities,
			DropShieldDome = dome,
			Sprint = sprint,
			ActiveCamo = activeCamo,
			HologramBiped = holoBiped,
			SpartanBody = spartanBody,
			ArmorLockLoopShield = alLoop,
			ArmorLockPostShield = alPost,
			SpartanJumpVelocity = jumpVelocity,
			SpartanCapsuleRadius = capsuleRadius,
			SpartanHeightStanding = heightStanding,
			SpartanHeightCrouching = heightCrouching,
			SpartanEquipmentVariant = equipVariant,
			HealthStationRechargeEffect = healthStationFx,
			DiveTracks = diveTracks,
			AnimationDurations = animDurations,
		};
	}

	public static ReachEquipmentDefinition ReadEquipment( TagEntry tag )
	{
		var d = tag.Data;

		var attachments = new List<ReachEquipmentAttachment>();
		foreach ( var a in d.Block( 0x104, 0x20 ) )
		{
			var target = a.Reference( 0x0 );
			if ( target is not { Address: not 0, Path.Length: > 0 } )
				continue;
			attachments.Add( new ReachEquipmentAttachment(
				NormalizePath( target.Path ),
				target.Class.ToString(),
				a.StringId( 0x10 ),
				a.U8( 0x15 ),
				a.StringId( 0x18 ),
				a.StringId( 0x1C ) ) );
		}

		float? packColor = null;
		foreach ( var fn in d.Block( 0xEC, 0x40 ) )
		{
			if ( string.Equals( fn.StringId( 0x8 ), "color", StringComparison.OrdinalIgnoreCase ) )
			{
				var curve = ReadFunction( fn, 0x18 );
				if ( !curve.IsEmpty )
					packColor = curve.Evaluate( 0f );
				break;
			}
		}

		ReachOverrideCamera overrideCamera = null;
		if ( d.Block( 0x280, 0x78 ).FirstOrDefault() is { IsNull: false } cam )
		{
			string trackPath = null;
			IReadOnlyList<Vector3> trackPoints = [];
			if ( cam.Block( 0x14, 0x20 ).FirstOrDefault() is { IsNull: false } trackEntry
				&& trackEntry.Reference( 0x0 ) is { Address: not 0 } trak )
			{
				trackPath = NormalizePath( trak.Path );
				trackPoints = ReadCameraTrackPoints( trak );
			}
			overrideCamera = new ReachOverrideCamera(
				cam.U16( 0x0 ),
				cam.StringId( 0x4 ),
				cam.F32( 0x8 ),
				cam.F32( 0xC ),
				cam.F32( 0x10 ),
				cam.F32( 0x38 ),
				trackPath,
				trackPoints );
		}

		ReachSpawnerData spawner = null;
		if ( d.Block( 0x298, 0x34 ).FirstOrDefault() is { IsNull: false } sp )
		{
			spawner = new ReachSpawnerData(
				RefPath( sp.Reference( 0x0 ) ),
				RefPath( sp.Reference( 0x10 ) ),
				sp.F32( 0x20 ),
				sp.F32( 0x24 ),
				sp.F32( 0x28 ),
				sp.F32( 0x2C ),
				sp.I16( 0x30 ) );
		}

		ReachProximityMineData proximityMine = null;
		if ( d.Block( 0x2A4, 0x30 ).FirstOrDefault() is { IsNull: false } pm )
		{
			proximityMine = new ReachProximityMineData(
				RefPath( pm.Reference( 0x0 ) ),
				RefPath( pm.Reference( 0x10 ) ),
				pm.F32( 0x20 ),
				pm.F32( 0x24 ),
				pm.F32( 0x28 ),
				pm.F32( 0x2C ) );
		}

		ReachMotionTrackerNoiseData trackerNoise = null;
		if ( d.Block( 0x2B0, 0x10 ).FirstOrDefault() is { IsNull: false } mn )
		{
			trackerNoise = new ReachMotionTrackerNoiseData(
				mn.F32( 0x0 ),
				mn.F32( 0x4 ),
				mn.I32( 0x8 ),
				mn.F32( 0xC ) );
		}

		ReachInvincibilityData invincibility = null;
		if ( d.Block( 0x2C8, 0x80 ).FirstOrDefault() is { IsNull: false } inv )
		{
			var thresholds = new List<ReachInvincibilityThreshold>();
			foreach ( var th in inv.Block( 0x74, 0x18 ) )
			{
				var effTag = th.Reference( 0x8 );
				var dmg = effTag is { Address: not 0 } ? FindEffectDamage( effTag ) : null;
				thresholds.Add( new ReachInvincibilityThreshold(
					th.F32( 0x0 ),
					th.F32( 0x4 ),
					RefPath( effTag ),
					dmg ) );
			}
			invincibility = new ReachInvincibilityData(
				inv.StringId( 0x0 ),
				inv.I16( 0x4 ),
				inv.F32( 0x8 ),
				inv.F32( 0xC ),
				ReadCollisionDamage( inv.Reference( 0x10 ) ),
				ReadDamageEffect( inv.Reference( 0x20 ) ),
				ReadDamageEffect( inv.Reference( 0x30 ) ),
				inv.StringId( 0x40 ),
				inv.StringId( 0x44 ),
				ReadFunction( inv, 0x48 ),
				inv.F32( 0x5C ),
				ReadFunction( inv, 0x60 ),
				thresholds );
		}

		ReachTreeOfLifeData treeOfLife = null;
		if ( d.Block( 0x2D4, 0xC ).FirstOrDefault() is { IsNull: false } tol )
		{
			treeOfLife = new ReachTreeOfLifeData(
				tol.U32( 0x0 ),
				tol.StringId( 0x4 ),
				tol.F32( 0x8 ) );
		}

		ReachPlayerTraitFieldData traitField = null;
		if ( d.Block( 0x2EC, 0x1C ).FirstOrDefault() is { IsNull: false } tf )
		{
			traitField = new ReachPlayerTraitFieldData(
				ReadActiveCamoTrait( tf, 0x4 ),
				ReadActiveCamoTrait( tf, 0x10 ) );
		}

		ReachJetpackData jetpack = null;
		if ( d.Block( 0x358, 0x2C ).FirstOrDefault() is { IsNull: false } jp )
		{
			jetpack = new ReachJetpackData(
				ReadFunction( jp, 0x0 ),
				jp.F32( 0x14 ),
				jp.F32( 0x18 ),
				jp.F32( 0x1C ),
				jp.F32( 0x20 ),
				jp.F32( 0x24 ),
				jp.F32( 0x28 ) );
		}

		ReachHologramData hologram = null;
		if ( d.Block( 0x364, 0x60 ).FirstOrDefault() is { IsNull: false } holo )
		{
			hologram = new ReachHologramData(
				holo.F32( 0x0 ),
				holo.I32( 0x4 ),
				RefPath( holo.Reference( 0x8 ) ),
				RefPath( holo.Reference( 0x18 ) ),
				holo.StringId( 0x28 ),
				RefPath( holo.Reference( 0x34 ) ),
				holo.F32( 0x44 ),
				holo.F32( 0x48 ),
				ReadFunction( holo, 0x4C ) );
		}

		ReachSpecialMoveData specialMove = null;
		if ( d.Block( 0x37C, 0x10 ).FirstOrDefault() is { IsNull: false } sm )
		{
			specialMove = new ReachSpecialMoveData(
				sm.StringId( 0x0 ),
				sm.StringId( 0x4 ),
				sm.StringId( 0x8 ),
				sm.StringId( 0xC ) );
		}

		return new ReachEquipmentDefinition
		{
			TagPath = NormalizePath( tag.Path ),
			ModelTagPath = RefPath( d.Reference( 0x64 ) ),
			BoundingRadius = d.F32( 0xC ),
			CreationEffectTag = RefPath( d.Reference( 0xB0 ) ),
			GroundScale = d.F32( 0x1D0 ),
			MediumArmedScale = d.F32( 0x1DC ),
			MediumStowedScale = d.F32( 0x1E0 ),
			PackColorValue = packColor,
			Attachments = attachments,
			WarmupTime = d.F32( 0x204 ),
			Duration = d.F32( 0x208 ),
			CooldownTime = d.F32( 0x20C ),
			PhantomVolumeActivationTime = d.F32( 0x210 ),
			EnergyRecoveryTime = d.F32( 0x214 ),
			MinimumActivationEnergy = d.F32( 0x218 ),
			ActivationEnergyCost = d.F32( 0x21C ),
			DeactivationEnergyCost = d.F32( 0x220 ),
			ActiveEnergyRate = d.F32( 0x224 ),
			RechargeRate = d.F32( 0x228 ),
			MovementSpeedToEnergyRate = ReadFunction( d, 0x22C ),
			MovementSpeedDomain = d.F32( 0x240 ),
			Flags = (ReachEquipmentFlags)d.U32( 0x244 ),
			Charges = d.I16( 0x248 ),
			ActivationType = (ReachActivationType)d.I8( 0x24A ),
			ObjectNoiseAdjustment = d.I8( 0x24B ),
			UnitStowMarkerName = d.StringId( 0x24C ),
			OverrideCamera = overrideCamera,
			Spawner = spawner,
			ProximityMine = proximityMine,
			MotionTrackerNoise = trackerNoise,
			Invincibility = invincibility,
			TreeOfLife = treeOfLife,
			PlayerTraitField = traitField,
			Jetpack = jetpack,
			Hologram = hologram,
			SpecialMove = specialMove,
			HasSprint = d.Count( 0x394 ) > 0,
			DamageReportingType = d.U8( 0x3A0 ),
			HudInterfaceTag = RefPath( d.Reference( 0x3A4 ) ),
			PickupSoundTag = RefPath( d.Reference( 0x3B4 ) ),
			DisabledSoundTag = RefPath( d.Reference( 0x3C4 ) ),
			ActivateEffectTag = RefPath( d.Reference( 0x3D4 ) ),
			LoopingEffectTag = RefPath( d.Reference( 0x3E4 ) ),
			DeactivationEffectTag = RefPath( d.Reference( 0x3F4 ) ),
			EnergyChargedEffectTag = RefPath( d.Reference( 0x404 ) ),
			ActivationAnimation = d.StringId( 0x414 ),
			ActiveAnimation = d.StringId( 0x418 ),
			DeactivateAnimation = d.StringId( 0x41C ),
			ActiveAnimationStance = d.StringId( 0x420 ),
		};
	}

	static ReachSprintGlobals ReadSprintGlobals( CacheFile cache )
	{
		if ( cache.Globals is not { Address: not 0 } globals )
			return null;
		var at = cache.Game.Offsets.Globals;
		var pi = globals.Data.Element( at.Move( 0x434 ), at.PlayerInformationSize, 0 );
		if ( pi.IsNull )
			return null;
		return new ReachSprintGlobals(
			WalkSpeed: pi.F32( 0x0 ),
			RunForward: pi.F32( 0x4 ),
			RunBackward: pi.F32( 0x8 ),
			RunSideways: pi.F32( 0xC ),
			RunAcceleration: pi.F32( 0x10 ),
			SneakForward: pi.F32( 0x14 ),
			AirborneAcceleration: pi.F32( 0x24 ),
			SecondsToStart: pi.F32( 0xCC ),
			SecondsToFullSpeed: pi.F32( 0xD0 ),
			DecayRate: pi.F32( 0xD4 ),
			FullSpeedMultiplier: pi.F32( 0xD8 ),
			TurnMultiplier: pi.F32( 0xDC ),
			MaxLookYawVelocityRad: pi.F32( 0xE0 ),
			MaxLookPitchVelocityRad: pi.F32( 0xE4 ),
			MinMomentumVelocity: pi.F32( 0xE8 ),
			Stance: pi.StringId( 0xF0 ) );
	}

	static ReachActiveCamoGlobals ReadActiveCamoGlobals( CacheFile cache )
	{
		if ( cache.Globals is not { Address: not 0 } globals )
			return null;
		var ac = globals.Data.Block( 0x5E4, 0x54 ).FirstOrDefault();
		if ( ac.IsNull )
			return null;
		var levels = new List<ReachCamoLevel>();
		foreach ( var lv in ac.Block( 0x48, 0x24 ) )
		{
			levels.Add( new ReachCamoLevel(
				lv.F32( 0x0 ),
				lv.F32( 0x4 ),
				lv.F32( 0x8 ),
				lv.F32( 0xC ),
				ReadFunction( lv, 0x10 ) ) );
		}
		return new ReachActiveCamoGlobals(
			ac.F32( 0x0 ),
			ac.F32( 0x4 ),
			ReadFunction( ac, 0xC ),
			ReadFunction( ac, 0x20 ),
			ReadFunction( ac, 0x34 ),
			levels );
	}

	static ReachHologramBipedData ReadHologramBiped( TagEntry biped )
	{
		var d = biped.Data;
		var flags = d.U32( 0x4 );
		var model = d.Reference( 0x64 );
		var maxVitality = 0f;
		if ( model is { Address: not 0 } )
		{
			var dm = model.Cache.Game.Offsets.Model.DamageModel;
			if ( dm >= 0 )
				maxVitality = model.Data.F32( dm + 0x4 );
		}
		return new ReachHologramBipedData( NormalizePath( biped.Path ), RefPath( model ), flags, maxVitality );
	}

	static ReachDropShieldDomeData ReadDropShieldDome( TagEntry domeEqip )
	{
		var def = ReadEquipment( domeEqip );
		var maxVitality = 0f;
		var shieldVitality = 0f;
		var stunTime = 0f;
		var rechargeTime = 0f;
		var radiusWu = 0f;

		if ( domeEqip.Data.Reference( 0x64 ) is { Address: not 0 } hlmtTag )
		{
			var dm = hlmtTag.Cache.Game.Offsets.Model.DamageModel;
			if ( dm >= 0 )
				maxVitality = hlmtTag.Data.F32( dm + 0x4 );
			var sections = ReadDamageSections( hlmtTag );
			if ( sections.FirstOrDefault() is { } sec )
			{
				shieldVitality = sec.Vitality;
				stunTime = sec.StunTime;
				rechargeTime = sec.RechargeTime;
			}
			if ( new ModelTag( hlmtTag ).CollisionModel is { Address: not 0 } collTag )
				radiusWu = ReadCollisionSphereRadius( new CollisionModelTag( collTag ) );
		}

		return new ReachDropShieldDomeData( def, maxVitality, shieldVitality, stunTime, rechargeTime, radiusWu );
	}

	static float ReadCollisionSphereRadius( CollisionModelTag coll )
	{
		var maxSq = 0f;
		foreach ( var r in coll.Regions )
		{
			foreach ( var p in r.Permutations )
			{
				foreach ( var b in p.Bsps )
				{
					foreach ( var v in b.Bsp.Vertices )
					{
						var sq = v.LengthSquared();
						if ( sq > maxSq )
							maxSq = sq;
					}
				}
			}
		}
		return maxSq > 0f ? MathF.Sqrt( maxSq ) : 0f;
	}

	static List<ReachShieldSection> ReadDamageSections( TagEntry hlmtTag )
	{
		var result = new List<ReachShieldSection>();
		var dm = hlmtTag.Cache.Game.Offsets.Model.DamageModel;
		if ( dm < 0 )
			return result;
		var model = hlmtTag.Data.At( dm );
		var maxVitality = model.F32( 0x4 );
		foreach ( var sec in model.Block( 0x14, 0xC0 ) )
		{
			result.Add( new ReachShieldSection(
				sec.StringId( 0x0 ),
				maxVitality * sec.F32( 0x8 ),
				sec.StringId( 0xC ),
				sec.F32( 0x10 ),
				sec.F32( 0x18 ),
				sec.F32( 0x78 ),
				sec.F32( 0x7C ) ) );
		}
		return result;
	}

	static ReachDiveTrack ReadDiveTrack( AnimationGraphTag graph, string labelName )
	{
		// Prefer combat:rifle:<label>, falling back to any animation matching the label name.
		var candidate = graph.Labels.FirstOrDefault( l =>
			string.Equals( l.Label, labelName, StringComparison.OrdinalIgnoreCase )
			&& string.Equals( l.Mode, "combat", StringComparison.OrdinalIgnoreCase )
			&& string.Equals( l.WeaponClass, "rifle", StringComparison.OrdinalIgnoreCase )
			&& !l.Animation.IsNone );
		candidate ??= graph.Labels.FirstOrDefault( l =>
			string.Equals( l.Label, labelName, StringComparison.OrdinalIgnoreCase ) && !l.Animation.IsNone );

		var anim = ResolveAnimation( graph, candidate?.Animation );
		anim ??= graph.Animations.FirstOrDefault( a =>
			a.Name.EndsWith( ":" + labelName, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( a.Name, labelName, StringComparison.OrdinalIgnoreCase ) );
		if ( anim is null || !anim.HasData )
			return null;

		try
		{
			var data = anim.Decode();
			if ( data.Movement.Length == 0 )
				return null;
			var deltas = new Vector2[data.Movement.Length];
			for ( var i = 0; i < deltas.Length; i++ )
				deltas[i] = new Vector2( data.Movement[i].Translation.X, data.Movement[i].Translation.Y );
			var duration = Math.Max( 1, anim.FrameCount - 1 ) / anim.FrameRate;
			return new ReachDiveTrack( anim.Name, anim.FrameCount, duration, deltas );
		}
		catch
		{
			return null;
		}
	}

	static void RecordAnimDuration( AnimationGraphTag graph, string labelName, Dictionary<string, float> durations )
	{
		if ( string.IsNullOrEmpty( labelName ) || durations.ContainsKey( labelName ) )
			return;
		var label = graph.Labels.FirstOrDefault( l =>
			string.Equals( l.Label, labelName, StringComparison.OrdinalIgnoreCase ) && !l.Animation.IsNone );
		var anim = ResolveAnimation( graph, label?.Animation )
			?? graph.Animations.FirstOrDefault( a =>
				a.Name.EndsWith( ":" + labelName, StringComparison.OrdinalIgnoreCase )
				|| string.Equals( a.Name, labelName, StringComparison.OrdinalIgnoreCase ) );
		if ( anim is { FrameCount: > 1 } )
			durations[labelName] = (anim.FrameCount - 1) / anim.FrameRate;
	}

	static GraphAnimation ResolveAnimation( AnimationGraphTag graph, AnimationReference? reference )
	{
		if ( reference is not { IsNone: false } r )
			return null;
		if ( !r.IsInherited )
			return r.Animation >= 0 && r.Animation < graph.Animations.Count ? graph.Animations[r.Animation] : null;
		if ( r.Graph >= 0 && r.Graph < graph.Inheritance.Count && AnimationGraphTag.IsGraph( graph.Inheritance[r.Graph].Graph ) )
		{
			var other = new AnimationGraphTag( graph.Inheritance[r.Graph].Graph );
			return r.Animation >= 0 && r.Animation < other.Animations.Count ? other.Animations[r.Animation] : null;
		}
		return null;
	}

	static IReadOnlyList<Vector3> ReadCameraTrackPoints( TagEntry trak )
	{
		var points = new List<Vector3>();
		foreach ( var cp in trak.Data.Block( 0x4, 0x1C ) )
			points.Add( cp.Vec3( 0x0 ) );
		return points;
	}

	static ReachDamageEffectSummary FindEffectDamage( TagEntry effeTag )
	{
		string sound = null;
		TagEntry jptTag = null;
		foreach ( var (part, _) in EffectTag.EnabledParts( effeTag ) )
		{
			if ( part.Type is not { Address: not 0 } t )
				continue;
			var cls = t.Class.ToString();
			if ( cls == "jpt!" && jptTag is null )
				jptTag = t;
			else if ( cls == "snd!" && sound is null )
				sound = NormalizePath( t.Path );
		}
		if ( jptTag is null )
			return null;
		var dmg = ReadDamageEffect( jptTag );
		return sound is not null && string.IsNullOrEmpty( dmg.SoundTag ) ? dmg with { SoundTag = sound } : dmg;
	}

	static ReachDamageEffectSummary ReadDamageEffect( TagEntry jpt )
	{
		if ( jpt is not { Address: not 0 } )
			return null;
		var d = jpt.Data;
		string sound = null;
		if ( d.Block( 0xC4, 0x14 ).FirstOrDefault() is { IsNull: false } ds )
			sound = RefPath( ds.Reference( 0x0 ) );
		sound ??= RefPath( d.Reference( 0xB4 ) );
		return new ReachDamageEffectSummary(
			TagPath: NormalizePath( jpt.Path ),
			RadiusMin: d.F32( 0x0 ),
			RadiusMax: d.F32( 0x4 ),
			AoeCoreRadius: d.F32( 0x1C ),
			DamageLower: d.F32( 0x20 ),
			DamageUpperMin: d.F32( 0x24 ),
			DamageUpperMax: d.F32( 0x28 ),
			Stun: d.F32( 0x4C ),
			StunTime: d.F32( 0x54 ),
			InstantaneousAcceleration: d.F32( 0x5C ),
			EmpRadius: d.F32( 0x94 ),
			Flags: d.U32( 0x18 ),
			SideEffect: d.U16( 0x10 ),
			SoundTag: sound );
	}

	static ReachCollisionDamageSummary ReadCollisionDamage( TagEntry cddf )
	{
		if ( cddf is not { Address: not 0 } )
			return null;
		var d = cddf.Data;
		return new ReachCollisionDamageSummary(
			TagPath: NormalizePath( cddf.Path ),
			ApplyScale: d.F32( 0x0 ),
			FriendlyScale: d.F32( 0x4 ),
			MinVelocityGame: d.F32( 0x8 ),
			AbsoluteScale: d.F32( 0x28 ),
			AbsoluteFriendlyScale: d.F32( 0x2C ),
			MinVelocityAbsolute: d.F32( 0x30 ) );
	}

	static byte ReadActiveCamoTrait( TagView traitField, int blockOffset )
	{
		var traits = traitField.Block( blockOffset, 0x3C ).FirstOrDefault();
		if ( traits.IsNull )
			return 0;
		var appearance = traits.Block( 0x24, 0x8 ).FirstOrDefault();
		return appearance.IsNull ? (byte)0 : appearance.U8( 0x0 );
	}

	static Halo3Function ReadFunction( TagView view, int dataRefOffset )
	{
		var bytes = view.Data( dataRefOffset );
		return bytes.Length >= 0x20 ? new Halo3Function( bytes.ToArray() ) : Halo3Function.Empty;
	}

	static string RefPath( TagEntry tag ) => tag is { Address: not 0, Path.Length: > 0 } ? NormalizePath( tag.Path ) : null;

	static string NormalizePath( string path ) => path?.Replace( '\\', '/' );
}
