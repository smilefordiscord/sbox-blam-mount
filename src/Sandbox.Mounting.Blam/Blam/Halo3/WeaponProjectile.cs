using System;
using System.Linq;

namespace Blam.Halo3;

// Halo 3 proj fields, with distances in world units and angles in degrees.
public sealed class WeaponProjectile
{
	public string[] ProjectileFlags { get; set; } = [];
	public string Model { get; set; }
	public string DetonationTimerStarts { get; set; }
	public float[] Timer { get; set; }
	public float ArmingTime { get; set; }
	public float MinimumVelocity { get; set; }
	public float CollisionRadius { get; set; }
	public float GuidedAngularVelocityLower { get; set; }
	public float GuidedAngularVelocityUpper { get; set; }
	public float TargetedLeadingFraction { get; set; }
	public string DetonationStarted { get; set; }
	public string DetonationEffectAirborne { get; set; }
	public string DetonationEffectGround { get; set; }
	public string DetonationDamage { get; set; }
	public string AttachedDetonationDamage { get; set; }
	public string DetonationSound { get; set; }
	public int SuperDetonationProjectileCount { get; set; }
	public float SuperDetonationTime { get; set; }
	public string SuperDetonation { get; set; }
	public string SuperDetonationDamage { get; set; }
	public string SuperAttachedDetonationDamage { get; set; }
	public Response[] MaterialResponses { get; set; } = [];
	public Brute[] BruteGrenade { get; set; } = [];
	public FireBomb[] FireBombGrenade { get; set; } = [];
	public sealed class Brute
	{
		public float AttachSampleRadius { get; set; }
	}
	public sealed class FireBomb
	{
		public float ProjectionOffset { get; set; }
	}
	public string ImpactDamage { get; set; }
	public string ImpactEffect { get; set; }
	public string MaterialEffects { get; set; }
	public string FlybySound { get; set; }
	public float BounceMaximumRange { get; set; }
	public float MaximumLatchTimeToDetonate { get; set; }
	public float MaximumLatchTimeToArm { get; set; }
	public bool SupportsTethering => ProjectileFlags.Contains( "supports tethering" );
	public ReachResponse[] MaterialResponse { get; set; } = [];
	public Attachment[] Attachments { get; set; } = [];
	public Function[] Functions { get; set; } = [];
	public sealed class Function
	{
		public string ImportName { get; set; }
		public string ExportName { get; set; }
		public byte[] DefaultFunction { get; set; }
		public Tags.Halo3Function Curve => field ??= new( DefaultFunction );
	}

	public sealed class Attachment
	{
		public string Type { get; set; }
		public string Marker { get; set; }
		public string PrimaryScale { get; set; }
		public string SecondaryScale { get; set; }

	}

	// The Needler's "attached" function inverts projectile_attach. Other attachments
	// use the unmodified input, or remap acceleration_range to an exhaust scale.
	public float EffectScale( string name, bool attached, float distance )
	{
		if ( string.IsNullOrEmpty( name ) ) return 1;
		var function = Functions.FirstOrDefault( f => f.ExportName == name );
		var input = (function?.ImportName ?? name) switch
		{
			"projectile_attach" => attached ? 1f : 0,
			"range_remaining" when MaximumRange > 0 => Math.Clamp( 1 - distance / MaximumRange, 0, 1 ),
			"acceleration_range" when AccelerationRange is [var start, var end, ..] && end > start =>
				Math.Clamp( (distance - start) / (end - start), 0, 1 ),
			_ => 1
		};
		return function?.Curve is { IsEmpty: false } curve ? curve.Evaluate( input, 0 ) : input;
	}
	public Attachment TrailAttachment( bool resting ) => Attachments.FirstOrDefault( a =>
		a.Type?.EndsWith( ".effe", StringComparison.Ordinal ) == true
		&& (a.PrimaryScale == "projectile_attach" ? resting : EffectScale( a.PrimaryScale, resting, 0 ) > 0
			|| a.PrimaryScale is "acceleration_range" or "exhaust_trail") );
	public Attachment SoundAttachment( bool resting ) => Attachments.FirstOrDefault( a =>
		a.Type?.EndsWith( ".lsnd", StringComparison.Ordinal ) == true
		&& (a.PrimaryScale == "projectile_attach" ? resting : EffectScale( a.PrimaryScale, resting, 0 ) > 0
			|| string.IsNullOrEmpty( a.PrimaryScale )) );
	public string Trail => TrailAttachment( false )?.Type;
	public float MaximumRange { get; set; }
	public float InitialVelocity { get; set; }
	public float FinalVelocity { get; set; }
	public float[] AccelerationRange { get; set; }
	public float AirGravityScale { get; set; }
	public float[] AirDamageRange { get; set; }
	public Cone[] ConicalSpread { get; set; } = [];

	public sealed class Cone
	{
		public int YawCount { get; set; }
		public int PitchCount { get; set; }
		public float DistributionExponent { get; set; }
		public float Spread { get; set; }

		public int Count => (int)Math.Clamp( (long)YawCount * PitchCount, 1, 128 );

		// Stratify the cone into rings and sectors. Exponent zero puts every sample on the rim.
		public (float Radius, float Azimuth) Sample( int index, float radial, float angular )
		{
			var sectors = Math.Max( 1, YawCount );
			var t = (index / sectors + radial) / Math.Max( 1, PitchCount );
			return (Spread * MathF.Pow( t, MathF.Max( 0, DistributionExponent ) ), (index % sectors + angular) * MathF.Tau / sectors);
		}
	}

	public bool Instant => ProjectileFlags.Contains( "travels instantaneously" );

	public sealed class Response
	{
		public string MaterialName { get; set; }
		public string DefaultResponse { get; set; }
		public string PotentialResponse { get; set; }
		public string[] ResponseFlags { get; set; } = [];
		public float ChanceFraction { get; set; }
		public float[] Between { get; set; }
		public float[] And { get; set; }
		public float ParallelFriction { get; set; }
		public float PerpendicularFriction { get; set; }
		public float InitialFriction { get; set; }
		public float AngularNoise { get; set; }
		public float VelocityNoise { get; set; }
		public float MaximumDistance { get; set; }

		static bool Within( float[] range, float value ) =>
			range is not [var low, var high, ..] || high == 0 || value >= low && value <= high;

		public string Select( bool unit, bool biped, float speed, float angle, float roll )
		{
			if ( roll >= ChanceFraction || !Within( Between, angle ) || !Within( And, speed )
				|| unit && ResponseFlags.Contains( "never against units" )
				|| !unit && ResponseFlags.Contains( "only against units" )
				|| !biped && ResponseFlags.Contains( "only against bipeds" ) ) return DefaultResponse;
			return PotentialResponse;
		}
	}

	public sealed class ReachResponse
	{
		public string GlobalMaterialName { get; set; }
		public string[] ResponseFlags { get; set; } = [];
		public float ChanceFraction { get; set; }
		public float[] BetweenAngle { get; set; }
		public float[] AndVelocity { get; set; }
		public string Response { get; set; }
		public float AngularNoise { get; set; }
		public float VelocityNoise { get; set; }
		public float InitialFriction { get; set; }
		public float ParallelFriction { get; set; }
		public float PerpendicularFriction { get; set; }

		static bool Within( float[] range, float value ) =>
			range is not [var low, var high, ..] || high == 0 || (value >= low && value <= high);

		public bool Matches( bool unit, bool biped, bool vehicle, float speed, float angle, float roll, bool tethered )
		{
			if ( ChanceFraction < 1 && roll >= ChanceFraction ) return false;
			if ( !Within( BetweenAngle, angle ) || !Within( AndVelocity, speed ) ) return false;
			foreach ( var flag in ResponseFlags )
			{
				var ok = flag switch
				{
					"only against units (except giants)" => unit,
					"never against units (except giants)" => !unit,
					"only against bipeds" => biped,
					"only against vehicles" => vehicle,
					"only when tethered" => tethered,
					"only when not tethered" => !tethered,
					"only against dead bipeds" => false,
					"only ai projectiles" => false,
					_ => true,
				};
				if ( !ok ) return false;
			}
			return true;
		}
	}

	public readonly record struct ContactRule( string Action, float ParallelFriction, float PerpendicularFriction,
		float InitialFriction, float AngularNoise, float VelocityNoise, float MaximumDistance );

	// Matches Halo 3's default/potential response table or Reach's ordered material response list.
	public ContactRule MatchResponse( string name, Func<string, string> parent, bool unit, bool biped, bool vehicle,
		float speed, float angle, float roll, bool tethered )
	{
		if ( MaterialResponses.Length > 0 )
		{
			if ( Material( name, parent ) is not { } rule )
				return new( "impact (detonate)", 0, 0, 0, 0, 0, 0 );
			var action = rule.Select( unit, biped, speed, angle, roll ) ?? "impact (detonate)";
			return new( action, rule.ParallelFriction, rule.PerpendicularFriction, rule.InitialFriction,
				rule.AngularNoise, rule.VelocityNoise, rule.MaximumDistance );
		}
		if ( MaterialResponse.Length > 0 )
		{
			for ( var depth = 0; depth < 32 && !string.IsNullOrEmpty( name ); depth++ )
			{
				var matchedMaterial = false;
				foreach ( var entry in MaterialResponse )
				{
					if ( entry.GlobalMaterialName != name ) continue;
					matchedMaterial = true;
					if ( entry.Matches( unit, biped, vehicle, speed, angle, roll, tethered ) )
						return new( entry.Response ?? "impact (detonate)", entry.ParallelFriction, entry.PerpendicularFriction,
							entry.InitialFriction, entry.AngularNoise, entry.VelocityNoise, 0 );
				}
				if ( matchedMaterial ) break;
				name = parent( name );
			}
			foreach ( var entry in MaterialResponse )
			{
				if ( entry.GlobalMaterialName == "default_material" && entry.Matches( unit, biped, vehicle, speed, angle, roll, tethered ) )
					return new( entry.Response ?? "impact (detonate)", entry.ParallelFriction, entry.PerpendicularFriction,
						entry.InitialFriction, entry.AngularNoise, entry.VelocityNoise, 0 );
			}
		}
		return new( "impact (detonate)", 0, 0, 0, 0, 0, 0 );
	}

	public Response Material( string name, Func<string, string> parent )
	{
		for ( var depth = 0; depth < 32 && !string.IsNullOrEmpty( name ); depth++ )
		{
			foreach ( var response in MaterialResponses )
				if ( response.MaterialName == name ) return response;
			name = parent( name );
		}
		return MaterialResponses.FirstOrDefault( x => x.MaterialName == "default_material" );
	}

	// A zero timer means contact or range alone decides the lifetime. Some tags store reversed bounds.
	public float Fuse( float roll, bool attached ) => Timer is [var low, var high, ..]
		? attached && ProjectileFlags.Contains( "detonation maximum time if attached" )
			? MathF.Max( low, high ) : low + (high - low) * roll
		: 0;

	public bool StartsTimer( bool contact, bool floor, bool resting ) => resting || DetonationTimerStarts switch
	{
		"after first bounce off floor" => floor,
		"after first bounce off any surface" => contact,
		"when at rest" => false,
		_ => true
	};

	public float Speed( float distance )
	{
		if ( FinalVelocity <= 0 || AccelerationRange is not [var start, var end, ..] || end <= start ) return InitialVelocity;
		return InitialVelocity + (FinalVelocity - InitialVelocity) * Math.Clamp( (distance - start) / (end - start), 0, 1 );
	}

	public float DamageScale( float distance )
	{
		if ( !ProjectileFlags.Contains( "damage scales based on distance" ) || AirDamageRange is not [var start, var end, ..] || end <= start ) return 1;
		return Math.Clamp( (end - distance) / (end - start), 0, 1 );
	}
}
