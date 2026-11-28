---
name: zedzone-game-systems
description: >-
  ZED ZONE internal game APIs and Advanced Medicine integration invariants: local player
  vs network puppets, 6 body parts, CharacterData.propertyPairs persistence, ModHandler_Food
  item registration, ItemData.itemPropertyPairs medkit charges, NPC loot, and co-op damage
  encoding. Use when editing src/Damage, src/Trauma, or src/Items.
---

# ZED ZONE Game Systems & Mod Invariants

## Characters, Body Parts & Co-op Ownership

- **Local player check (`src/LocalPlayer.cs`)**: `LocalPlayer.Is(c)` returns `c != null && c.isPlayer && !c.isNetPuppet`.
  - In ZED ZONE co-op, each player's health and trauma run locally on their own client; never apply local trauma state to remote `isNetPuppet` players.
- **6 body parts (`src/Trauma/TraumaState.cs`)**:
  - `0 = Head`, `1 = Torso`, `2 = LArm`, `3 = RArm`, `4 = LLeg`, `5 = RLeg` (`Count = 6`).
  - `IsLimb(id)` covers `LArm..RLeg`; `IsVital(id)` covers `Head` and `Torso`.
- **Co-op damage kind transport (`src/Damage/DamageContext.cs`, `src/Damage/DamageSourcePatches.cs`)**:
  - Damage source patches push `DamageKind` per frame (`DamageContext.Push` / `Restore`).
  - On the host, `NetCombatSync.InterceptOnHit` encodes `DamageKind` into the low 8 mantissa bits of `MsgDamageEvent.damage` (`Marker = 0xA0`).
  - On the client, `NetCombatSync.OnClientReceiveDamageEvent` decodes it with `DamageContext.TryDecode`.
- **NPC loot (`src/Items/NpcLoot.cs`)**:
  - Bandits (`GOAPAgent_Looter.InitLooterItems`) and survivors (`GOAPNPCManager.InitNPC`) only receive mod items when `!ZedZone.Net.NetworkManager.isClient` (host-authoritative).

## Persistence

- **Player trauma save (`src/Trauma/TraumaPersistence.cs`)**:
  - Stored in `CharacterData.propertyPairs` (`Il2CppSystem.Collections.Generic.List<KeyValueDataPair>`) under key `"zzTrauma"` (`TraumaState.Serialize()` / `Deserialize()`).
  - Re-binds automatically whenever `cd.Pointer` changes (new character or loaded save).
- **Medkit resource points (`src/Items/MedItems.cs`)**:
  - Vanilla `durability` on Food items decays as freshness, so medkit points and a per-item serial are stored in `ItemData.itemPropertyPairs` under keys `"zzMedPts"` and `"zzMedId"`, mirrored in `PointsBySerial`.

## Custom Medical Items (`src/Items/MedItems.cs`, `src/Items/ItemPatches.cs`)

- IDs `777001`–`777010` are registered in `ItemManager.Init` postfix (`MedItems.RegisterAll()`).
- Always check `im.itemAttrDic.ContainsKey(def.Id)` and verify `existing.modGuid == MedItems.ModGuid` to avoid overwriting another mod's item on ID collision.
- Items are cloned from vanilla `ItemAttr_Food` templates (`Bandage = 220`, `FirstAid = 221`, `Painkiller = 222`, `223`) via `ModHandler_Food.ImportFromItemAttr` -> `BuildItemAttr` -> `RegisterToItemManager`, with food/hunger/vanilla bleed effects zeroed so `MedLogic` handles all effects.
- Tinted icons are generated from vanilla sprites and registered via `ModSpriteRegistry.Register` / `RegisterPPU`.
- Loot and NPC healing hooks integrate with `GameConfigs.medicalLootItemIds`, `GameConfigs.IsMedicalLootItem`, `GOAPAgent.healingItemIDs`, and `ItemManager.instance.InitializeLootTable()`.
