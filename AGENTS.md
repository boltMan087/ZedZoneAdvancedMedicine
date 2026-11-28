# AGENTS.md

Project guidance for coding agents working in **Advanced Medicine** (`AdvancedMedicine.csproj`).

## Overview

**Advanced Medicine** is a C# (`net6.0`) code mod for **ZED ZONE** (Unity 2023.1 IL2CPP x64, AppID `1211600`) built on **BepInEx 6.0.0-be.793 (IL2CPP)** and **HarmonyX**. It works in single-player and co-op (every player runs the mod; the host encodes damage kinds into network events).

## Toolchain & Commands

PowerShell execution policy on this machine defaults to `Restricted`, so run `.ps1` scripts with `-ExecutionPolicy Bypass`:

- **Load toolchain environment** (`.NET 8 SDK`, `ilspycmd`, `Cpp2IL.exe`, `ZEDZONE_DIR`, `ZEDZONE_DUMP_CS`):
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -Command ". .\.tools\env.ps1; dotnet --version; ilspycmd --version"
  ```
- **Build & deploy to game** (`<GameDir>\BepInEx\plugins\AdvancedMedicine\AdvancedMedicine.dll`):
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -Command ". .\.tools\env.ps1; dotnet build -c Release -nologo"
  ```
- **Run quality gates** (mandatory after any code edit):
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .agents/skills/quality-gates/verify.ps1
  ```
- **Refresh verified interop after a game/loader update** (uses a disposable game/profile; requires an existing Release DLL for the isolated test bridge):
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .tools/refresh-interop.ps1
  ```
  References are cached outside the repo. Ignored `.tools/interop.local.props` binds them to SHA256 fingerprints of the game, metadata and loader. Builds fail on stale references; do not bypass this validation or trust an old decompile after an update.
- **Run exact-build game acceptance before packaging**:
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .tools/run-verification.ps1
  ```
  Runs all quality gates, single-player scenarios, targeted/native co-op and recovery after restarting both test processes. Checks mod errors and failed patches, then writes `bin/Release/game-verification.json`. Packaging requires proof matching the current source, resources, DLL and game.
- **Package Steam Workshop release** (`workshop/content/AdvancedMedicine.dll`, `workshop/AdvancedMedicine.zedmod`, `workshop/workshop.vdf`):
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .tools/prepare-workshop.ps1
  ```
- **Decompile ZED ZONE `Assembly-CSharp.dll`** into `.tools/dump/cs` (run after game updates once BepInEx has regenerated `BepInEx/interop`):
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .tools/decompile-game.ps1
  ```

## Workspace Skills (`.agents/skills/`)

Load the matching `SKILL.md` before editing or releasing:

| Skill | When to use |
| --- | --- |
| `quality-gates` | After any edit in `src/`, before commits or releases (`verify.ps1`). |
| `il2cpp-harmony` | Writing Harmony patches, `MonoBehaviour`s, IL2CPP casts/delegates, or decompiling `Assembly-CSharp.dll`. |
| `zedzone-game-systems` | Modifying trauma rules, save persistence, custom items, NPC loot, or co-op damage sync. |
| `steam-workshop-release` | Packaging `.zedmod` / SteamCMD artifacts and configuring dependency `3834614258`. |

## Architecture Summary

- `src/Plugin.cs` — BepInEx entry point (`Guid = "advancedmedicine"`), binds `LogHealthEvents`, runs `PatchAllSafe(new Harmony(Guid))` (isolates each `[HarmonyPatch]` class), registers `TraumaBehaviour`.
- `src/LocalPlayer.cs` — `LocalPlayer.Is(c)` (`c != null && c.isPlayer && !c.isNetPuppet`) and safe alive-reference checks (`!c.WasCollected && c.Pointer != IntPtr.Zero`).
- `src/Core/PureLogic.cs` — Unity/IL2CPP-free math and rules (trauma chances, caps, overflow, blood stages, fracture penalties, medkit point allocation, mantissa damage encoding).
- `src/Core/CoopJournal.cs` — Unity-free multi-world/per-patient escrow, legacy migration, immutable operation receipts and replay/receipt validation. Transport uses the host's world ID from native `NetCharacterSave.BeginSession`: a guest's `GameData.id` is temporary and differs from the host's. Cross-world reconciliation queries receipts without applying treatment; absence of a receipt never authorizes a refund.
- `src/Localization/Loc.cs` — loads `data/lang/ru.json` and `data/lang/en.json` (embedded fallback + disk override) and `data/items.json`.
- `src/Damage/` — `DamageKind`, `DamageContext` (per-frame stack + float mantissa `0xA0` co-op encoding), and `DamageSourcePatches` (bullets, melee, zombies, explosions, falls, `NetCombatSync`).
- `src/Trauma/` — `CharacterTrauma` (per-character trauma state + `Version` cache invalidation), `TraumaState` (`Local` + `For(character)`), `Conditions/` (`ICondition`, `ConditionRegistry`, `HeavyBleedCondition`, `FractureCondition`, `VitalZeroCondition`, `BloodLossCondition`, `TreatedMarkersCondition`), `CharacterModifiers` (`ModifierPipeline`), `TraumaSystem`, `BloodState`, `Balance`, `TraumaConfig`, `TraumaPersistence` (`CharacterData.propertyPairs["zzTrauma"]`), `TraumaPatches`, `UiPatches` (cached tooltip suffixes), `TestMode`, `TraumaBehaviour`.
- `src/Items/` — `MedItems` (10 items IDs `777001`–`777010` from `data/items.json`, `zzMedPts`/`zzMedId` pairs), `MedLogic`, `ItemPatches`, `ItemUiPatches`, `NpcLoot` (host-only NPC loot + healing lists).
- `src/Debug/` — `DataDump` (dumps perks, skills, items when `AutoDumpGameData` is enabled or via `zz dump`).
- `data/` — `items.json`, `lang/ru.json`, `lang/en.json` (embedded into DLL and deployed to `BepInEx/plugins/AdvancedMedicine/data/`).
- `tests/AdvancedMedicine.Tests/` — standalone `net8.0` unit test runner for `PureLogic`, `CharacterTrauma`, and `data/` JSON validation.

## Critical Invariants

1. **IL2CPP casts**: Never use raw C# `is` / `as` on IL2CPP proxy types; always use `.TryCast<T>()`.
2. **IL2CPP delegates**: Wrap managed delegates with `DelegateSupport.ConvertDelegate<TTarget>(...)`.
3. **Co-op boundaries**: Trauma simulation runs only on `LocalPlayer.Is(c)`; NPC loot injection runs only when `!ZedZone.Net.NetworkManager.isClient`.
4. **Release hygiene**: `[Debug]` entries (`LogHealthEvents`, `EnableTestTools`, `AutoDumpGameData`) must remain `false` by default in source.
5. **Workshop dependencies**: Package only `AdvancedMedicine.dll` (all `BepInEx/*` and `interop/*` references are `Private="false"`). Workshop requires `3834614258` (**ZED ZONE code mod loader**).
6. Every mod item must have a visible entry in the native **Item Codex** and a name and description in every supported `data/lang/*.json` file. Follow the style of vanilla item descriptions. Explain what the item is, what it does, and any practical limitations. Keep balance values such as treatment costs and failure rates in the item data and gameplay UI. Confirm that the entry opens in-game and that craftable items show their recipe and crafting station.

## MCP

- `.mcp.json` configures the `context7` MCP server (`https://mcp.context7.com/mcp`) for live BepInEx / Harmony / Unity / .NET documentation lookups.

## Universal Modder

The project includes the upstream Universal Modder skills in `.agents/skills/` from commit
`3c4ac6c38e411b8c543bce217eae197039516bfc`. Follow the Advanced Medicine workflow above for
ZED ZONE, including its IL2CPP, co-op, and Workshop requirements.

On Windows, run the project-local CLI from the repository root:

```powershell
& .\.tools\universal-modder\venv\Scripts\um.exe --help
```

To recreate the local environment, run the setup script. It downloads a pinned project-local uv
and installs the pinned Universal Modder revision:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .tools/setup-universal-modder.ps1
```

The fal MCP configuration lives in `.codex/config.toml`. Launch Codex with `FAL_KEY`
in its environment for fal asset generation. Video workflows require FFmpeg on PATH.
