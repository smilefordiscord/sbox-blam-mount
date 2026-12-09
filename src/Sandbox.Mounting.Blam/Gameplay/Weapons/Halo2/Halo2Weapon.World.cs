using System;
using Halo2.Combat;
using Halo2.Data;
using HaloShared;

namespace HaloWeapons;

// The weapon's models outside first person, on every machine: the one held in third person and the one lying in the world.
// Each carries its tag's attachments (the sword's blade glow and hum, the plasma weapons' lights) and follows its object functions,
// as the first person view does, from what every machine knows of the weapon: its synced battery, heat and rounds and how long it has been in hand.
public sealed partial class Halo2Weapon {
	ObjectAttachments _heldAttachments, _droppedAttachments;
	ModelRenderer _heldFor, _droppedFor;
	ObjectFunctions _worldFunctions;
	WeaponTag _worldFunctionsTag;
	TimeSince _sinceEquipped;

	protected override void OnEquipped() {
		_sinceEquipped = 0;
		base.OnEquipped();
	}

	protected override void UpdateWorldModels() {
		// The owner's held weapon follows its combat state, as the first person one does.
		var functions = (!IsProxy && !IsDropped && Owner is not null ? WeaponFunctions.For( this ) : null) ?? WorldFunctions();

		var held = WorldModel.IsValid() && !IsDropped ? WorldModel.GetComponent<ModelRenderer>() : null;
		if ( held != _heldFor ) {
			_heldAttachments?.Destroy();
			_heldAttachments = held.IsValid() ? ObjectAttachments.Create( WeaponTag, held, firstPerson: false ) : null;
			_heldFor = held;
		}
		if ( held.IsValid() ) {
			// The owner in first person sees the first person weapon's own attachments instead.
			_heldAttachments?.SetVisible( IsProxy || Owner is null || SeenFromOutside( Owner.Controller, Scene ) );
			_heldAttachments?.Update( functions );
			ShaderFunctions.Apply( held.GameObject, HaloResources.ModelPath( Tag?.Model ), functions );
		}

		var dropped = DroppedGameObject.IsValid() && IsDropped ? DroppedGameObject.GetComponent<ModelRenderer>() : null;
		if ( dropped != _droppedFor ) {
			_droppedAttachments?.Destroy();
			_droppedAttachments = dropped.IsValid() ? ObjectAttachments.Create( WeaponTag, dropped, firstPerson: false ) : null;
			_droppedFor = dropped;
		}
		if ( dropped.IsValid() ) {
			_droppedAttachments?.Update( functions );
			ShaderFunctions.Apply( dropped.GameObject, HaloResources.ModelPath( Tag?.Model ), functions );
		}
	}

	ObjectFunctions WorldFunctions() {
		var tag = Tag;
		if ( tag is null ) return null;
		if ( _worldFunctionsTag != tag ) {
			_worldFunctionsTag = tag;
			_worldFunctions = new ObjectFunctions( tag.Functions, WorldInput, (uint)GameObject.Id.GetHashCode() / (float)uint.MaxValue );
		}
		return _worldFunctions;
	}

	// Halo 2's weapon inputs from the synced state.
	float? WorldInput( string name ) {
		var tag = Tag;
		if ( tag is null ) return null;
		var held = !IsDropped && Owner is not null;
		var magazine = tag.Magazine( 0 );
		return name switch {
			"age" => Age,
			"heat" => Heat,
			"ready" => held ? 1 : 0,
			"turned_on" => WeaponFunctions.TurnedOn( tag, held, _sinceEquipped, Age ),
			"primary_ammunition" => magazine is { RoundsLoadedMaximum: > 0 } && Loaded >= 0 ? (float)Loaded / magazine.RoundsLoadedMaximum : 0,
			_ => null,
		};
	}
}
