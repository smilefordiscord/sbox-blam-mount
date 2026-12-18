using System;
using System.Collections.Generic;
using HaloShared;
using WorldUnits = HaloShared.WorldUnits;

namespace HaloWeapons;

// Makes Halo CE BSP breakable surfaces (glass windows, bridge glass, ice/grate panels split out by
// Halo1/ScenarioSceneLoader with `breakable_<n>` and `bsp_<n>` tags) take damage from bullets, melee,
// explosions and Sandbox weapons, shattering and disabling both renderers and colliders across host & clients.
public sealed class HaloBreakables : GameObjectSystem<HaloBreakables> {
	const float ScanIntervalSeconds = 0.25f;
	const float IgnorePruneIntervalSeconds = 2.0f;
	const int GlassMaterialType = 9;
	const float FallbackVitality = 15f;

	sealed class BreakableMaterialData {
		public float MaximumVitality { get; set; }
		public string Effect { get; set; }
		public string Sound { get; set; }
		public List<BreakableParticleEffectData> ParticleEffects { get; set; } = new();
	}

	sealed class BreakableParticleEffectData {
		public string Particle { get; set; }
		public float Density { get; set; }
		public float[] VelocityScale { get; set; }
		public float VelocityConeAngle { get; set; }
		public float[] AngularVelocity { get; set; }
		public float[] Radius { get; set; }
		public float[] TintLowerBound { get; set; }
		public float[] TintUpperBound { get; set; }
	}

	sealed class BreakableGlobalsData {
		public List<BreakableMaterialData> Materials { get; set; } = new();
	}

	sealed class BreakableGameJson {
		public BreakableGlobalsData Globals { get; set; }
	}

	sealed class BspPathsJson {
		public int BreakableSurfaceCount { get; set; }
		public string BreakableSurfaces { get; set; }
		public string Surfaces { get; set; }
		public string CollisionMaterials { get; set; }
	}

	readonly record struct BspBreakableMeta( Vector3 CentroidInches, float RadiusInches, int MaterialType );

	internal sealed class GroupState {
		public int BspIndex;
		public int BreakableIndex;
		public int MaterialType = GlassMaterialType;
		public Vector3 Centroid;
		public float BoundingRadius;
		public float MaxVitality;
		public float Vitality;
		public bool HasMeta;
		public bool HostBroken;
		public bool Broken;
		public readonly List<ModelRenderer> Renderers = new();
		public readonly List<ModelCollider> Colliders = new();
		public readonly List<HaloBreakableSurface> Surfaces = new();

		public Vector3 Center {
			get {
				if ( HasMeta && Centroid.LengthSquared > 1e-4f ) return Centroid;
				for ( var i = 0; i < Renderers.Count; i++ ) {
					if ( Renderers[i].IsValid() ) return Renderers[i].Bounds.Center;
				}
				for ( var i = 0; i < Colliders.Count; i++ ) {
					if ( Colliders[i].IsValid() )
						return Colliders[i].Model is { } m ? Colliders[i].WorldTransform.PointToWorld( m.Bounds.Center ) : Colliders[i].WorldPosition;
				}
				return Vector3.Zero;
			}
		}

		public void DisableColliders() {
			for ( var i = 0; i < Colliders.Count; i++ ) {
				if ( Colliders[i].IsValid() ) Colliders[i].Enabled = false;
			}
		}

		public void DisableAll() {
			Broken = true;
			HostBroken = true;
			DisableColliders();
			for ( var i = 0; i < Renderers.Count; i++ ) {
				if ( Renderers[i].IsValid() ) Renderers[i].Enabled = false;
			}
			for ( var i = 0; i < Surfaces.Count; i++ ) {
				if ( Surfaces[i].IsValid() ) Surfaces[i].MarkBroken();
			}
		}
	}

	static List<BreakableMaterialData> _materials;
	static int _materialsMountState = -1;

	readonly Dictionary<(int Bsp, int Breakable), GroupState> _groups = new();
	readonly Dictionary<int, BspBreakableMeta[]> _bspMeta = new();
	readonly HashSet<GameObject> _seenObjects = new();
	readonly HashSet<GameObject> _ignored = new();
	readonly List<GameObject> _pruneBuffer = new();
	string _mapName;
	TimeUntil _nextScan;
	TimeUntil _nextIgnorePrune;

	public HaloBreakables( Scene scene ) : base( scene ) {
		Listen( Stage.StartUpdate, 0, Update, "Halo.Breakables" );
	}

	void Update() {
		if ( !Game.IsPlaying || Scene.IsEditor ) return;
		if ( _nextScan > 0 ) return;
		_nextScan = ScanIntervalSeconds;

		Prune();
		Scan();
	}

	void Prune() {
		if ( _seenObjects.Count > 0 ) {
			_pruneBuffer.Clear();
			foreach ( var go in _seenObjects ) {
				if ( !go.IsValid() ) _pruneBuffer.Add( go );
			}
			if ( _pruneBuffer.Count > 0 ) {
				for ( var i = 0; i < _pruneBuffer.Count; i++ ) _seenObjects.Remove( _pruneBuffer[i] );
				_pruneBuffer.Clear();

				foreach ( var group in _groups.Values ) {
					group.Renderers.RemoveAll( r => !r.IsValid() );
					group.Colliders.RemoveAll( c => !c.IsValid() );
					group.Surfaces.RemoveAll( s => !s.IsValid() );
				}
			}
		}

		if ( _ignored.Count > 0 && _nextIgnorePrune <= 0 ) {
			_nextIgnorePrune = IgnorePruneIntervalSeconds;
			_pruneBuffer.Clear();
			foreach ( var go in _ignored ) {
				if ( !go.IsValid() ) _pruneBuffer.Add( go );
			}
			for ( var i = 0; i < _pruneBuffer.Count; i++ ) _ignored.Remove( _pruneBuffer[i] );
			_pruneBuffer.Clear();
		}
	}

	void Scan() {
		DetectMapName();

		foreach ( var collider in Scene.GetAllComponents<ModelCollider>() ) {
			if ( !collider.IsValid() || !collider.Active ) continue;
			RegisterObject( collider.GameObject, collider, null );
		}

		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() ) {
			if ( !renderer.IsValid() || !renderer.Active ) continue;
			RegisterObject( renderer.GameObject, null, renderer );
		}
	}

	void DetectMapName() {
		if ( _mapName is not null ) return;
		foreach ( var go in Scene.FindAllWithTag( "halo_map" ) ) {
			if ( !go.IsValid() ) continue;
			foreach ( var tag in go.Tags.TryGetAll() ) {
				if ( tag.StartsWith( "halo_map_", StringComparison.OrdinalIgnoreCase ) && tag.Length > "halo_map_".Length ) {
					_mapName = tag["halo_map_".Length..];
					return;
				}
			}
		}
	}

	GroupState RegisterObject( GameObject go, ModelCollider collider, ModelRenderer renderer ) {
		if ( !go.IsValid() || _ignored.Contains( go ) ) return null;
		if ( IntTag( go, "breakable_" ) is not int breakableIndex ) {
			_ignored.Add( go );
			return null;
		}

		var bspIndex = IntTag( go, "bsp_" ) ?? 0;
		var group = GetOrCreateGroup( bspIndex, breakableIndex );
		_seenObjects.Add( go );

		if ( collider.IsValid() && !group.Colliders.Contains( collider ) ) {
			group.Colliders.Add( collider );
			if ( group.Broken ) collider.Enabled = false;

			var surface = go.Components.Get<HaloBreakableSurface>() ?? go.AddComponent<HaloBreakableSurface>();
			surface.Initialize( this, group );
			if ( !group.Surfaces.Contains( surface ) ) group.Surfaces.Add( surface );
		}

		if ( renderer.IsValid() && !group.Renderers.Contains( renderer ) ) {
			group.Renderers.Add( renderer );
			if ( group.Broken ) renderer.Enabled = false;
		}

		return group;
	}

	GroupState GetOrCreateGroup( int bspIndex, int breakableIndex ) {
		var key = (bspIndex, breakableIndex);
		if ( _groups.TryGetValue( key, out var existing ) ) return existing;

		var group = new GroupState {
			BspIndex = bspIndex,
			BreakableIndex = breakableIndex,
			MaterialType = GlassMaterialType,
		};

		var metas = GetBspMeta( bspIndex );
		if ( metas is not null && breakableIndex >= 0 && breakableIndex < metas.Length ) {
			var meta = metas[breakableIndex];
			group.Centroid = meta.CentroidInches;
			group.BoundingRadius = meta.RadiusInches;
			if ( meta.MaterialType >= 0 ) group.MaterialType = meta.MaterialType;
			group.HasMeta = true;
		}

		var mat = GetMaterialData( group.MaterialType );
		group.MaxVitality = mat is { MaximumVitality: > 0 } ? mat.MaximumVitality : FallbackVitality;
		group.Vitality = group.MaxVitality;

		_groups[key] = group;
		return group;
	}

	// Returns the breakable surface component on go or an ancestor, registering its (bsp, breakable) group immediately if needed.
	public static HaloBreakableSurface FindOrAttach( GameObject go ) {
		if ( !go.IsValid() ) return null;
		if ( go.GetComponentInParent<HaloBreakableSurface>() is { IsValid: true } existing ) return existing;

		var system = go.Scene?.GetSystem<HaloBreakables>();
		if ( system is null ) return null;

		for ( var cur = go; cur.IsValid(); cur = cur.Parent ) {
			if ( IntTag( cur, "breakable_" ) is not int ) continue;
			system.Scan();
			if ( cur.Components.Get<HaloBreakableSurface>() is { IsValid: true } attached ) return attached;
			var collider = cur.Components.Get<ModelCollider>();
			if ( collider.IsValid() ) {
				var group = system.RegisterObject( cur, collider, cur.Components.Get<ModelRenderer>() );
				if ( group?.Surfaces.FirstOrDefault( s => s.IsValid() ) is { } surface ) return surface;
			}
			break;
		}

		return null;
	}

	internal GroupState FindGroup( int bspIndex, int breakableIndex ) {
		if ( !_groups.TryGetValue( (bspIndex, breakableIndex), out var group ) ) {
			Scan();
			_groups.TryGetValue( (bspIndex, breakableIndex), out group );
		}
		return group;
	}

	internal void BreakLocal( int bspIndex, int breakableIndex, int materialType, Vector3 position, Vector3 normal ) {
		var group = FindGroup( bspIndex, breakableIndex );
		if ( group is not null ) {
			if ( group.Broken ) return;
			group.DisableAll();
			if ( position.LengthSquared < 1e-4f ) position = group.Center;
		}

		PlayBreakEffects( materialType, position, normal );
	}

	static void PlayBreakEffects( int materialType, Vector3 position, Vector3 normal ) {
		var dir = normal.LengthSquared > 1e-4f ? normal.Normal : Vector3.Up;
		var mat = GetMaterialData( materialType );

		if ( !string.IsNullOrEmpty( mat?.Effect ) ) {
			Halo.Combat.HaloEffects.Play( mat.Effect, position, dir );
		}

		var sound = !string.IsNullOrEmpty( mat?.Sound )
			? mat.Sound
			: Halo.Data.HaloDataStore.Game?.Globals?.Material( materialType )?.Sound;

		if ( !string.IsNullOrEmpty( sound ) ) {
			Halo.Combat.HaloSounds.Play( sound, position );
		}
	}

	static BreakableMaterialData GetMaterialData( int materialType ) {
		var list = LoadMaterials();
		if ( list is not null && materialType >= 0 && materialType < list.Count )
			return list[materialType];

		// Fallback to HaloDataStore's GlobalsMaterialTag when raw game.json isn't parsed yet.
		if ( Halo.Data.HaloDataStore.Game?.Globals?.Material( materialType ) is { } tag ) {
			return new BreakableMaterialData {
				MaximumVitality = tag.MaximumVitality,
				Sound = tag.Sound,
			};
		}

		return null;
	}

	static List<BreakableMaterialData> LoadMaterials() {
		var state = Halo.Data.HaloMountCheck.MountState;
		if ( _materials is not null ) return _materials;
		if ( _materialsMountState == state ) return null;
		_materialsMountState = state;

		var json = Halo.Data.HaloDataStore.ReadMount( "game.json" );
		if ( string.IsNullOrEmpty( json ) ) return null;

		try {
			var parsed = Json.Deserialize<BreakableGameJson>( json );
			_materials = parsed?.Globals?.Materials;
			return _materials;
		}
		catch ( Exception e ) {
			Log.Warning( $"HaloBreakables: couldn't parse globals material breakable data: {e.Message}" );
			return null;
		}
	}

	BspBreakableMeta[] GetBspMeta( int bspIndex ) {
		if ( _bspMeta.TryGetValue( bspIndex, out var cached ) ) return cached;
		DetectMapName();
		if ( string.IsNullOrEmpty( _mapName ) ) return null;

		BspBreakableMeta[] parsed = null;
		var json = Halo.Data.HaloDataStore.ReadMount( $"maps/{_mapName}.paths.{bspIndex}.json" );
		if ( !string.IsNullOrEmpty( json ) ) {
			try {
				var doc = Json.Deserialize<BspPathsJson>( json );
				if ( doc is { BreakableSurfaceCount: > 0 } && !string.IsNullOrEmpty( doc.BreakableSurfaces ) ) {
					var breakables = Convert.FromBase64String( doc.BreakableSurfaces );
					var surfaces = string.IsNullOrEmpty( doc.Surfaces ) ? Array.Empty<byte>() : Convert.FromBase64String( doc.Surfaces );
					var materials = string.IsNullOrEmpty( doc.CollisionMaterials ) ? Array.Empty<byte>() : Convert.FromBase64String( doc.CollisionMaterials );

					var count = Math.Min( doc.BreakableSurfaceCount, breakables.Length / 48 );
					parsed = new BspBreakableMeta[count];
					for ( var i = 0; i < count; i++ ) {
						var o = i * 48;
						var cx = BitConverter.ToSingle( breakables, o + 0 );
						var cy = BitConverter.ToSingle( breakables, o + 4 );
						var cz = BitConverter.ToSingle( breakables, o + 8 );
						var radius = BitConverter.ToSingle( breakables, o + 12 );
						var surfaceIdx = BitConverter.ToInt32( breakables, o + 16 );

						var matType = GlassMaterialType;
						if ( surfaceIdx >= 0 && (surfaceIdx + 1) * 12 <= surfaces.Length ) {
							var colMatIdx = BitConverter.ToInt16( surfaces, surfaceIdx * 12 + 10 );
							if ( colMatIdx >= 0 && (colMatIdx + 1) * 20 <= materials.Length ) {
								var mt = BitConverter.ToInt16( materials, colMatIdx * 20 + 18 );
								if ( mt >= 0 ) matType = mt;
							}
						}

						var centroid = new Vector3( WorldUnits.ToInches( cx ), WorldUnits.ToInches( cy ), WorldUnits.ToInches( cz ) );
						parsed[i] = new BspBreakableMeta( centroid, WorldUnits.ToInches( radius ), matType );
					}
				}
			}
			catch ( Exception e ) {
				Log.Warning( $"HaloBreakables: couldn't parse breakable metadata for {_mapName} bsp {bspIndex}: {e.Message}" );
			}
		}

		_bspMeta[bspIndex] = parsed;
		return parsed;
	}

	static int? IntTag( GameObject go, string prefix ) {
		foreach ( var tag in go.Tags.TryGetAll() ) {
			if ( tag.StartsWith( prefix, StringComparison.Ordinal ) && int.TryParse( tag[prefix.Length..], out var value ) )
				return value;
		}
		return null;
	}
}

// Attached to each Halo CE BSP breakable surface collider so bullets, melee, explosions and Sandbox weapons can shatter it.
public sealed class HaloBreakableSurface : Component, Component.IDamageable {
	const float HaloDamagePerSandboxPoint = 150f / 100f;

	HaloBreakables _system;
	HaloBreakables.GroupState _group;

	public int BspIndex => _group?.BspIndex ?? 0;
	public int BreakableIndex => _group?.BreakableIndex ?? -1;
	public int MaterialType => _group?.MaterialType ?? 9;
	public bool Broken { get; private set; }

	internal void Initialize( HaloBreakables system, HaloBreakables.GroupState group ) {
		_system = system;
		_group = group;
		Broken = group.Broken;
	}

	internal void MarkBroken() {
		Broken = true;
	}

	public void OnDamage( in DamageInfo damage ) {
		if ( Broken || _group is null || !(damage.Damage > 0) ) return;

		var haloPoints = damage.Damage * HaloDamagePerSandboxPoint;
		var attackerId = damage.Attacker.IsValid() ? damage.Attacker.Id : Guid.Empty;
		var dir = damage.Position != damage.Origin ? (damage.Position - damage.Origin).Normal : Vector3.Up;

		if ( Networking.IsHost ) {
			ApplyHaloDamage( haloPoints, damage.Position, dir, attackerId );
		}
		else {
			HaloBreakablesNet.ReportDamage( _group.BspIndex, _group.BreakableIndex, haloPoints, damage.Position, dir, attackerId );
		}
	}

	// Host only. Applies Halo damage points directly to this breakable surface group.
	public void ApplyHaloDamage( float haloPoints, Vector3 hitPosition, Vector3 hitDirection, Guid attackerId = default ) {
		if ( !Networking.IsHost || _group is null || _group.Broken || _group.HostBroken || !(haloPoints > 0) ) return;

		_group.Vitality -= haloPoints;
		if ( _group.Vitality > 0 ) return;

		_group.HostBroken = true;
		var pos = hitPosition.LengthSquared > 1e-4f ? hitPosition : _group.Center;
		var normal = hitDirection.LengthSquared > 1e-4f ? -hitDirection.Normal : Vector3.Up;

		// Disable colliders on host immediately so subsequent rays/pellets on the same tick pass straight through;
		// BroadcastBreak finishes disabling renderers and plays shatter effects/sounds on host & clients alike.
		_group.DisableColliders();
		HaloBreakablesNet.BroadcastBreak( _group.BspIndex, _group.BreakableIndex, _group.MaterialType, pos, normal );
	}
}

// Network RPCs for Halo CE BSP breakable surfaces.
public static class HaloBreakablesNet {
	[Rpc.Host]
	public static void ReportDamage( int bspIndex, int breakableIndex, float haloPoints, Vector3 hitPosition, Vector3 hitDirection, Guid attackerId ) {
		var group = Game.ActiveScene?.GetSystem<HaloBreakables>()?.FindGroup( bspIndex, breakableIndex );
		var surface = group?.Surfaces.FirstOrDefault( s => s.IsValid() );
		surface?.ApplyHaloDamage( haloPoints, hitPosition, hitDirection, attackerId );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void BroadcastBreak( int bspIndex, int breakableIndex, int materialType, Vector3 position, Vector3 normal ) {
		Game.ActiveScene?.GetSystem<HaloBreakables>()?.BreakLocal( bspIndex, breakableIndex, materialType, position, normal );
	}
}
