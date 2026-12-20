using Blam.Gen3;
using Blam.Gen3.Tags;

namespace Sandbox.Mounting.Blam.Gen3;

// Reach water ripples (rwrd): expanding concentric wave slopes and foam injected into halo3_shader's water pass.
sealed partial class Gen3ParticleWorld
{
	const int MaxWaterRipples = 32;
	const int WaterRippleRows = 3;

	sealed class WaterRippleInstance
	{
		public WaterRippleTag Tag;
		public Texture Pattern;
		public Vector2 Position;
		public Vector2 PrevPosition;
		public Vector2 Flow;
		public float Age;
		public float PrevAge;
		public float Duration;
		public float FoamDuration;
		public float Radius;
		public float PrevRadius;
		public float SpreadSpeed;
		public float ScaledAmplitude;
		public float PendulumPhase;
		public float PrevPendulumPhase;
		public float PendulumRevolution;
		public float PendulumRepeat;
	}

	readonly List<WaterRippleInstance> _waterRipples = new();
	readonly float[] _waterRippleData = new float[MaxWaterRipples * WaterRippleRows * 4];
	Texture _waterRippleTable;
	Texture _waterRipplePattern;
	WaterVolumes _waterVolumes;
	bool _waterVolumesLooked;

	void SpawnWaterRipples( EffectInstance effect, EventRun run, Gen3EventDefinition ev )
	{
		if ( ev.WaterRipples is not { Length: > 0 } || run.ReusingParts )
			return;

		var velocity = effect.TotalVelocity;
		var speed = velocity.Length;
		foreach ( var part in ev.WaterRipples )
		{
			var tag = part.Tag;
			var location = part.Location >= 0 && part.Location < effect.Locations.Length ? part.Location : 0;
			foreach ( var place in effect.Locations[location] )
			{
				if ( !place.Valid )
					continue;

				var (pos, rot) = place.Frame;
				if ( part.Offset != Vector3.Zero )
					pos += rot * part.Offset;

				var xy = new Vector2( pos.x, pos.y );
				if ( tag.PositionJitter > 0f )
				{
					xy.x += _random.Range( -tag.PositionJitter, tag.PositionJitter );
					xy.y += _random.Range( -tag.PositionJitter, tag.PositionJitter );
				}

				if ( tag.MinimumDistance > 0f && HasNearbyWaterRipple( xy, tag.MinimumDistance ) )
					continue;

				var speedFactor = 1f;
				if ( tag.SpeedScale > 0f && speed > 1e-3f )
				{
					var v = speed * 0.03f / 0.04f;
					speedFactor = MathF.Sqrt( MathF.Max( 0.05f, 1f + tag.SpeedScale * (v - 1f) ) );
				}

				var r = _random.Next();
				var duration = MathF.Max( tag.DurationMin + (tag.DurationMax - tag.DurationMin) * r * r, 0.1f );
				var amplitude = MathF.Min( 2f, tag.Amplitude * 10f * speedFactor );
				var spread = Math.Clamp( tag.SpreadSpeed * speedFactor, 0f, 0.9f );
				var radius = MathF.Max( tag.Radius, 0.05f );
				var phase = _random.Next() * MathF.Tau;

				var flow = Vector2.Zero;
				if ( tag.DriftWithFlow && WaterVolumeAt( pos ) is { } vol )
				{
					var v = vol.FlowVelocity();
					flow = new Vector2( v.X, v.Y );
				}

				if ( _waterRipples.Count >= MaxWaterRipples )
					_waterRipples.RemoveAt( 0 );

				_waterRipples.Add( new WaterRippleInstance
				{
					Tag = tag,
					Pattern = part.Pattern,
					Position = xy,
					PrevPosition = xy,
					Flow = flow,
					Age = 0f,
					PrevAge = 0f,
					Duration = duration,
					FoamDuration = tag.FoamDuration,
					Radius = radius,
					PrevRadius = radius,
					SpreadSpeed = spread,
					ScaledAmplitude = amplitude,
					PendulumPhase = phase,
					PrevPendulumPhase = phase,
					PendulumRevolution = tag.PendulumRevolution * MathF.Tau,
					PendulumRepeat = tag.PendulumRepeat * MathF.Tau,
				} );
			}
		}
	}

	bool HasNearbyWaterRipple( Vector2 xy, float minDistance )
	{
		var minSq = minDistance * minDistance;
		foreach ( var ripple in _waterRipples )
		{
			if ( (ripple.Position - xy).LengthSquared < minSq )
				return true;
		}
		return false;
	}

	WaterVolumes.Volume WaterVolumeAt( Vector3 positionWu )
	{
		if ( !_waterVolumesLooked )
		{
			_waterVolumesLooked = true;
			var marker = Scene?.FindAllWithTag( HaloSceneMarkers.Gen3Tag ).FirstOrDefault();
			if ( marker is not null && Gen3Mount.Find( HaloSceneMarkers.GameOf( marker ) ) is { } mount )
			{
				var mapName = marker.Name.StartsWith( HaloSceneMarkers.Gen3Prefix, StringComparison.Ordinal )
					? marker.Name[HaloSceneMarkers.Gen3Prefix.Length..]
					: marker.Name;
				if ( mount.GetMap( mapName ) is { } cache )
					_waterVolumes = new WaterVolumes( cache );
			}
		}
		return _waterVolumes?.At( new System.Numerics.Vector3( positionWu.x, positionWu.y, positionWu.z ) );
	}

	void UpdateWaterRipples( float dt )
	{
		for ( var i = _waterRipples.Count - 1; i >= 0; i-- )
		{
			var r = _waterRipples[i];
			r.PrevPosition = r.Position;
			r.PrevAge = r.Age;
			r.PrevRadius = r.Radius;
			r.PrevPendulumPhase = r.PendulumPhase;

			r.Age += dt;
			r.Radius += r.SpreadSpeed * dt;
			if ( r.Tag.DriftWithFlow )
				r.Position += r.Flow * dt;
			r.PendulumPhase += r.PendulumRevolution * dt;

			var alive = r.Age < r.Duration || (r.Tag.EmitFoam && r.FoamDuration > 0f && r.Age < r.FoamDuration);
			if ( !alive )
				_waterRipples.RemoveAt( i );
		}
	}

	void SnapshotWaterRipples( float fraction )
	{
		if ( Scene is null || !Scene.IsValid() )
			return;

		var attrs = Scene.RenderAttributes;
		if ( _waterRipples.Count == 0 )
		{
			attrs.Set( "Halo3WaterRippleCount", 0f );
			return;
		}

		Texture pattern = null;
		var count = Math.Min( _waterRipples.Count, MaxWaterRipples );
		const int rowStride = MaxWaterRipples * 4;
		for ( var i = 0; i < count; i++ )
		{
			var r = _waterRipples[i];
			pattern ??= r.Pattern;
			var pos = Vector2.Lerp( r.PrevPosition, r.Position, fraction );
			var age = r.PrevAge + (r.Age - r.PrevAge) * fraction;
			var radius = MathF.Max( r.PrevRadius + (r.Radius - r.PrevRadius) * fraction, 0.05f );
			var phase = r.PrevPendulumPhase + (r.PendulumPhase - r.PrevPendulumPhase) * fraction;

			var ageNorm = r.Duration > 0f ? Math.Clamp( age / r.Duration, 0f, 1f ) : 1f;
			var amp = age < r.Duration ? r.Tag.EvaluateHeight( ageNorm, r.ScaledAmplitude ) : 0f;
			var slice = r.Tag.EvaluatePattern( ageNorm );
			var foamAge = r.FoamDuration > 0f ? Math.Clamp( age / r.FoamDuration, 0f, 1f ) : 1f;
			var foamW = r.Tag.EvaluateFoam( foamAge );
			var foamOut = r.Tag.FoamInWorldUnits ? r.Tag.FoamOutRadius / radius : r.Tag.FoamOutRadius;
			var foamFade = r.Tag.FoamInWorldUnits ? r.Tag.FoamFadeDistance / radius : r.Tag.FoamFadeDistance;

			var o0 = i * 4;
			_waterRippleData[o0 + 0] = pos.x;
			_waterRippleData[o0 + 1] = pos.y;
			_waterRippleData[o0 + 2] = radius;
			_waterRippleData[o0 + 3] = amp;

			var o1 = rowStride + i * 4;
			_waterRippleData[o1 + 0] = slice;
			_waterRippleData[o1 + 1] = r.Tag.Pendulum ? MathF.Abs( phase ) : -1f;
			_waterRippleData[o1 + 2] = r.PendulumRepeat;
			_waterRippleData[o1 + 3] = foamW;

			var o2 = 2 * rowStride + i * 4;
			_waterRippleData[o2 + 0] = foamOut;
			_waterRippleData[o2 + 1] = foamFade;
			_waterRippleData[o2 + 2] = 0f;
			_waterRippleData[o2 + 3] = 0f;
		}

		if ( pattern is null || pattern.IsError )
		{
			attrs.Set( "Halo3WaterRippleCount", 0f );
			return;
		}

		_waterRipplePattern = pattern;
		_waterRipplePattern.MarkUsed( 65535 );

		if ( _waterRippleTable is null )
			_waterRippleTable = Texture.Create( MaxWaterRipples, WaterRippleRows, ImageFormat.RGBA32323232F )
				.WithData( new ReadOnlySpan<float>( _waterRippleData ) )
				.WithDynamicUsage()
				.Finish();
		else
			_waterRippleTable.Update( new ReadOnlySpan<float>( _waterRippleData ), 0, 0, MaxWaterRipples, WaterRippleRows );

		_waterRippleTable.MarkUsed( 65535 );
		attrs.Set( "Halo3WaterRippleCount", (float)count );
		attrs.Set( "Halo3WaterRippleTable", (float)_waterRippleTable.Index );
		attrs.Set( "Halo3WaterRipplePattern", (float)_waterRipplePattern.Index );
	}

	void ClearWaterRipples()
	{
		_waterRipples.Clear();
		_waterRippleTable?.Dispose();
		_waterRippleTable = null;
		_waterRipplePattern = null;
		_waterVolumes = null;
		_waterVolumesLooked = false;
		if ( Scene is not null && Scene.IsValid() )
			Scene.RenderAttributes.Set( "Halo3WaterRippleCount", 0f );
	}
}
