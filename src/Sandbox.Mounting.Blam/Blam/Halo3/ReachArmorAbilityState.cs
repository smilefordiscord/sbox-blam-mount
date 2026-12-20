using System;

namespace Blam.Halo3;

public enum ReachAbilityPhase : byte
{
	Idle = 0,
	Warmup = 1,
	Active = 2,
	Deactivating = 3,
}

public readonly record struct ReachAbilityStepInput(
	float Dt,
	bool Pressed,
	bool Held,
	bool Grounded,
	bool InVehicle,
	bool StandingOnBiped,
	float HorizontalSpeedWu,
	bool CombatCancelFired = false,
	bool CombatCancelMelee = false,
	bool CombatCancelGrenade = false,
	bool AbilityFinished = false,
	bool IgnoreRelease = false,
	float DeactivateDuration = 0f );

public readonly record struct ReachAbilityStepResult(
	bool WarmupStarted,
	bool WarmupCancelled,
	bool Activated,
	bool Deactivated,
	bool DeactivateCompleted,
	bool Blocked,
	float EnergyBurned,
	ReachInvincibilityThreshold TriggeredThreshold );

// Shared energy, warmup, active drain, recovery delay and recharge state machine driven by Reach eqip tag values.
public sealed class ReachArmorAbilityState
{
	public ReachAbilityPhase Phase { get; private set; } = ReachAbilityPhase.Idle;
	public float Energy { get; private set; } = 1f;
	public float EnergyBurned { get; private set; }
	public float WarmupTimer { get; private set; }
	public float ActiveTime { get; private set; }
	public float DeactivateTimer { get; private set; }
	public float DeactivateDuration { get; private set; }
	public float RecoveryTimer { get; private set; }
	public float CooldownTimer { get; private set; }

	public bool IsRunning => Phase is ReachAbilityPhase.Warmup or ReachAbilityPhase.Active or ReachAbilityPhase.Deactivating;

	public void Reset( float energy = 1f )
	{
		Phase = ReachAbilityPhase.Idle;
		Energy = Math.Clamp( energy, 0f, 1f );
		EnergyBurned = 0f;
		WarmupTimer = 0f;
		ActiveTime = 0f;
		DeactivateTimer = 0f;
		DeactivateDuration = 0f;
		RecoveryTimer = 0f;
		CooldownTimer = 0f;
	}

	public void ConsumeAllEnergy()
	{
		EnergyBurned += Energy;
		Energy = 0f;
	}

	public ReachAbilityStepResult Step( ReachEquipmentDefinition def, in ReachAbilityStepInput input )
	{
		if ( def is null || !(input.Dt > 0f) )
			return default;

		var dt = input.Dt;
		var warmupStarted = false;
		var warmupCancelled = false;
		var activated = false;
		var deactivated = false;
		var deactivateCompleted = false;
		var blocked = false;
		var burnedOnExit = 0f;
		ReachInvincibilityThreshold threshold = null;

		switch ( Phase )
		{
			case ReachAbilityPhase.Idle:
			{
				if ( CooldownTimer > 0f )
					CooldownTimer = MathF.Max( 0f, CooldownTimer - dt );

				var rechargeDt = dt;
				if ( RecoveryTimer > 0f )
				{
					var used = MathF.Min( RecoveryTimer, dt );
					RecoveryTimer -= used;
					rechargeDt -= used;
				}
				if ( rechargeDt > 0f && Energy < 1f && def.RechargeRate > 0f )
				{
					Energy = MathF.Min( 1f, Energy + def.RechargeRate * rechargeDt );
				}

				if ( input.Pressed )
				{
					if ( CanActivate( def, input ) )
					{
						WarmupTimer = 0f;
						ActiveTime = 0f;
						EnergyBurned = 0f;
						if ( def.WarmupTime > 0f )
						{
							Phase = ReachAbilityPhase.Warmup;
							warmupStarted = true;
						}
						else
						{
							EnterActive( def );
							activated = true;
						}
					}
					else
					{
						blocked = true;
					}
				}
				break;
			}

			case ReachAbilityPhase.Warmup:
			{
				if ( (def.HasFlag( ReachEquipmentFlags.CannotBeActiveWhileAirborne ) && !input.Grounded)
					|| (def.HasFlag( ReachEquipmentFlags.CannotBeActiveInVehicle ) && input.InVehicle) )
				{
					Phase = ReachAbilityPhase.Idle;
					WarmupTimer = 0f;
					warmupCancelled = true;
					break;
				}

				WarmupTimer += dt;
				if ( WarmupTimer >= def.WarmupTime )
				{
					EnterActive( def );
					activated = true;
				}
				break;
			}

			case ReachAbilityPhase.Active:
			{
				ActiveTime += dt;

				var rate = def.ActiveEnergyRate + def.EvaluateMoveSpeedEnergyRate( input.HorizontalSpeedWu );
				if ( rate < 0f )
				{
					var drain = -rate * dt;
					var actual = MathF.Min( Energy, drain );
					Energy = MathF.Max( 0f, Energy - drain );
					EnergyBurned += actual;
				}
				else if ( rate > 0f )
				{
					Energy = MathF.Min( 1f, Energy + rate * dt );
				}

				var drainsContinuously = def.ActiveEnergyRate < 0f || !def.MovementSpeedToEnergyRate.IsEmpty;
				var shouldDeactivate = input.AbilityFinished
					|| (drainsContinuously && Energy <= 0f)
					|| (def.Duration > 0f && ActiveTime >= def.Duration)
					|| (def.HasFlag( ReachEquipmentFlags.CannotBeActiveInVehicle ) && input.InVehicle)
					|| (def.HasFlag( ReachEquipmentFlags.CannotBeActiveWhileAirborne ) && !input.Grounded)
					|| (def.ActivationType == ReachActivationType.Hold && !input.IgnoreRelease && !input.Held)
					|| (def.ActivationType == ReachActivationType.Toggle && input.Pressed);

				if ( !shouldDeactivate && !def.HasFlag( ReachEquipmentFlags.HidesWeaponOnActivation ) )
				{
					if ( (def.HasFlag( ReachEquipmentFlags.DeactivatedByFiringWeapon ) && input.CombatCancelFired)
						|| (def.HasFlag( ReachEquipmentFlags.DeactivatedByMelee ) && input.CombatCancelMelee)
						|| (def.HasFlag( ReachEquipmentFlags.DeactivatedByGrenade ) && input.CombatCancelGrenade) )
						shouldDeactivate = true;
				}

				if ( shouldDeactivate )
				{
					ExitActive( def, input.DeactivateDuration, out burnedOnExit, out threshold );
					deactivated = true;
					if ( Phase == ReachAbilityPhase.Idle )
						deactivateCompleted = true;
				}
				break;
			}

			case ReachAbilityPhase.Deactivating:
			{
				DeactivateTimer += dt;
				if ( DeactivateTimer >= DeactivateDuration )
				{
					Phase = ReachAbilityPhase.Idle;
					DeactivateTimer = 0f;
					deactivateCompleted = true;
				}
				break;
			}
		}

		return new ReachAbilityStepResult(
			warmupStarted,
			warmupCancelled,
			activated,
			deactivated,
			deactivateCompleted,
			blocked,
			burnedOnExit,
			threshold );
	}

	public bool ForceDeactivate( ReachEquipmentDefinition def, float deactivateDuration, out float energyBurned, out ReachInvincibilityThreshold threshold )
	{
		energyBurned = 0f;
		threshold = null;
		if ( Phase == ReachAbilityPhase.Active )
		{
			ExitActive( def, deactivateDuration, out energyBurned, out threshold );
			return true;
		}
		if ( Phase is ReachAbilityPhase.Warmup or ReachAbilityPhase.Deactivating )
		{
			Phase = ReachAbilityPhase.Idle;
			WarmupTimer = 0f;
			DeactivateTimer = 0f;
			return true;
		}
		return false;
	}

	bool CanActivate( ReachEquipmentDefinition def, in ReachAbilityStepInput input )
	{
		if ( Energy + 1e-4f < def.MinimumActivationEnergy || CooldownTimer > 0f )
			return false;
		if ( def.HasFlag( ReachEquipmentFlags.CannotBeActiveInVehicle ) && input.InVehicle )
			return false;
		if ( (def.HasFlag( ReachEquipmentFlags.CannotBeActiveWhileAirborne ) || def.HasFlag( ReachEquipmentFlags.CannotActivateWhileAirborne )) && !input.Grounded )
			return false;
		if ( def.HasFlag( ReachEquipmentFlags.CannotActivateWhileStandingOnBiped ) && input.StandingOnBiped )
			return false;
		return true;
	}

	void EnterActive( ReachEquipmentDefinition def )
	{
		Phase = ReachAbilityPhase.Active;
		ActiveTime = 0f;
		if ( def.ActivationEnergyCost < 0f )
		{
			var cost = -def.ActivationEnergyCost;
			var actual = MathF.Min( Energy, cost );
			Energy = MathF.Max( 0f, Energy - cost );
			EnergyBurned += actual;
		}
		else if ( def.ActivationEnergyCost > 0f )
		{
			Energy = MathF.Min( 1f, Energy + def.ActivationEnergyCost );
		}

		if ( def.Spawner is not null )
			ConsumeAllEnergy();
	}

	void ExitActive( ReachEquipmentDefinition def, float deactivateDuration, out float energyBurned, out ReachInvincibilityThreshold threshold )
	{
		energyBurned = EnergyBurned;
		threshold = SelectInvincibilityThreshold( def.Invincibility, energyBurned );

		if ( def.DeactivationEnergyCost != 0f )
			Energy = Math.Clamp( Energy + def.DeactivationEnergyCost, 0f, 1f );

		if ( threshold is not null && threshold.EnergyAdjustment != 0f )
			Energy = Math.Clamp( Energy + threshold.EnergyAdjustment, 0f, 1f );

		RecoveryTimer = MathF.Max( 0f, def.EnergyRecoveryTime );
		CooldownTimer = MathF.Max( 0f, def.CooldownTime );

		if ( deactivateDuration > 0f )
		{
			Phase = ReachAbilityPhase.Deactivating;
			DeactivateTimer = 0f;
			DeactivateDuration = deactivateDuration;
		}
		else
		{
			Phase = ReachAbilityPhase.Idle;
			DeactivateTimer = 0f;
			DeactivateDuration = 0f;
		}
	}

	public static ReachInvincibilityThreshold SelectInvincibilityThreshold( ReachInvincibilityData inv, float energyBurned )
	{
		if ( inv is null || inv.Thresholds.Count == 0 )
			return null;
		ReachInvincibilityThreshold best = null;
		for ( var i = 0; i < inv.Thresholds.Count; i++ )
		{
			var t = inv.Thresholds[i];
			if ( energyBurned + 1e-5f >= t.ThresholdEnergyBurned && (best is null || t.ThresholdEnergyBurned >= best.ThresholdEnergyBurned) )
				best = t;
		}
		return best;
	}
}
