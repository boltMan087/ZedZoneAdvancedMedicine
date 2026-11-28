---
name: quality-gates
description: >-
  Runs build and static verification gates for Advanced Medicine (Release build with
  warnings as errors, IL2CPP TryCast check, debug flag hygiene, and unique item IDs).
  Use after any code edit in src/, before committing, or before packaging a Workshop release.
---

# Quality Gates

Run the verification script from the repository root after every code change:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .agents/skills/quality-gates/verify.ps1
```

## Gates Checked

1. **`build`**: `dotnet build AdvancedMedicine.csproj -c Release -nologo -warnaserror` (must finish with 0 warnings and 0 errors).
2. **`il2cpp-casts`**: Scans `src/**/*.cs` to block raw C# `is` / `as` casts on IL2CPP proxy types (`BasicCharacterController`, `HumanCharacterController`, `ZombieController`, `HordeZombieController`, `ItemAttr`, `ItemAttr_Food`, `BasicItemUI`, `CharacterBodyPartUI`, `CharacterData`). Use `.TryCast<T>()` instead.
3. **`release-hygiene`**: Confirms `[Debug]` config entries in `src/Plugin.cs` (`LogHealthEvents`) and `src/Trauma/TraumaConfig.cs` (`EnableTestTools`, `AutoDumpGameData`) default to `false`.
4. **`item-ids`**: Confirms all `Id = 777...` entries in `src/Items/MedItems.cs` are unique.
5. **`unit-tests`**: Runs `dotnet run --project tests/AdvancedMedicine.Tests/AdvancedMedicine.Tests.csproj -c Release -nologo` to verify pure logic, trauma serialization, damage encoding, and JSON data/localization consistency.
6. **`game-harness`**: Runs deterministic Python regressions for cold startup/world budgets and release proof/archive validation. No real game is launched by this gate.

The build itself validates game/loader/interop fingerprints from the ignored `.tools/interop.local.props`.
After a game update run `.tools/refresh-interop.ps1`; it regenerates references in a copied installation/profile.
For packaging, `.tools/run-verification.ps1` must also pass against the exact build. `.tools/prepare-workshop.ps1`
runs all gates and rejects stale/missing game-test proof before changing staging.

## Rules

- Do not mark a task complete if any gate prints `[FAIL]`.
- Do not suppress compiler warnings or bypass `verify.ps1` checks instead of fixing the underlying issue.
- If `DeployToGame` fails because the DLL is locked by `ZEDZONE.exe`, close that game instance and rebuild before final verification. Do not ignore the copy error.
