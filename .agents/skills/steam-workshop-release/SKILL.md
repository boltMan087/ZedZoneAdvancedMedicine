---
name: steam-workshop-release
description: >-
  How to package and publish Advanced Medicine to Steam Workshop for ZED ZONE (AppID 1211600)
  and declare its mandatory dependency on ZED ZONE code mod loader (ID 3834614258). Use when
  preparing a release, updating workshop.vdf, or building .zedmod archives.
---

# Steam Workshop Release (ZED ZONE, AppID 1211600)

ZED ZONE's built-in Workshop system natively executes only data mods (`.json` / `.zedmod`). C# DLL mods run via **ZED ZONE code mod loader (BepInEx IL2CPP / DLL Mods)** (`https://steamcommunity.com/sharedfiles/filedetails/?id=3834614258`, Workshop ID `3834614258`), which scans subscribed Workshop folders and `.zedmod` (zip) archives for `.dll` plugins.

## 1. Run Quality Gates First

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .agents/skills/quality-gates/verify.ps1
```

Confirm `[Debug]` flags (`LogHealthEvents`, `EnableTestTools`, `AutoDumpGameData`) default to `false` and the Release build succeeds with 0 warnings.

## 2. Stage Workshop Files

Before staging, run `.tools/run-verification.ps1`. It records the exact DLL, source/resource and game hashes
after single-player, targeted/native co-op and process-restart recovery pass without mod errors. Packaging requires this proof and reruns
the complete quality gates. If interop is stale, refresh it with `.tools/refresh-interop.ps1` first.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .tools/prepare-workshop.ps1
```

This builds `-c Release` and generates:
- `workshop/content/AdvancedMedicine.dll` — include **only** this DLL (all `BepInEx/*` and `interop/*` references in `AdvancedMedicine.csproj` use `Private="false"` and are supplied at runtime by the loader).
- `workshop/AdvancedMedicine.zedmod` — zip archive containing `AdvancedMedicine.dll`, usable with ZED ZONE's in-game Workshop uploader or manual install.
- `workshop/workshop.vdf` — SteamCMD item descriptor (only created if absent so an existing `"publishedfileid"` is preserved).

## 3. Upload to Steam Workshop

- **Option A (SteamCMD)**:
  1. Add a cover image at `workshop/preview.png` (< 1 MB).
  2. Update `"title"`, `"description"`, and `"changenote"` in `workshop/workshop.vdf` (`"publishedfileid"` stays `"0"` for the initial upload, then SteamCMD writes the assigned ID back into the VDF).
  3. Run:
     ```powershell
     steamcmd.exe +login <STEAM_USER> +workshop_build_item "C:\projects\advanced medicine\workshop\workshop.vdf" +quit
     ```
- **Option B (In-game uploader)**: Package or inject `AdvancedMedicine.dll` inside the `.zedmod` zip archive and upload through ZED ZONE's Workshop UI.

## 4. Declare Mandatory Dependency on Steam

1. Open the published item page on Steam Workshop.
2. Under **Owner Controls -> Add/edit required items**, add **ZED ZONE code mod loader (BepInEx IL2CPP / DLL Mods)** (`3834614258`).
3. Include brief instructions in the Workshop description telling subscribers to install `3834614258` once via its `install.cmd` (`steamapps/workshop/content/1211600/3834614258/install.cmd`) before launching the game from Steam, and note that in co-op all players must have the mod installed.
