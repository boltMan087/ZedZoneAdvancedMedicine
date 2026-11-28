# Advanced Medicine for ZED ZONE

[Русский](README.md) · [Download the preview](https://github.com/boltMan087/ZedZoneAdvancedMedicine/releases) · [Release notes](docs/releases/v0.10.4-api-preview.1.md#english)

Advanced Medicine adds body-part injuries, heavy bleeding, fractures, blood loss, and field treatment to ZED ZONE. It supports single-player and co-op with BepInEx 6 IL2CPP and Harmony. The mod includes targeted healing, companion care, a medical bench, and Soft, Standard, and Hardcore presets.

## Install the preview

1. Follow the code mod loader's installation instructions. [ZED ZONE Code Mod Loader](https://steamcommunity.com/workshop/filedetails/?id=3834614258)
2. Close the game, download `AdvancedMedicine.dll` from GitHub Releases, and place it in `<game>\BepInEx\plugins\AdvancedMedicine\`. Clear out any older copies of the DLL and resource overrides so the preview uses its bundled data.
3. Run the same mod build on every co-op client. This preview was tested with ZED ZONE build `26956485`. [API acceptance notes](docs/tasks/AM-API-001-acceptance.en.md)

## Plugin API

`AdvancedMedicine.Api.V1` is available as `preview.1`. BepInEx plugins can read health and the patient registry, quote and apply supported medkit treatments, and recover treatment receipts. [Integration guide](docs/tasks/AM-API-001-preview.en.md) · [V1 reference](docs/tasks/AM-API-001-reference.en.md) · [Buildable consumer example](tests/AmApiConsumer/AmApiConsumer.csproj)

## Build and verify

Use the .NET 8 SDK, an installed copy of ZED ZONE with BepInEx, and the project-local tools from `.tools/setup-universal-modder.ps1`. To bootstrap the verified interop cache, place a compatible release DLL in `bin/Release/AdvancedMedicine.dll` and run the refresh script. Supply a local save for the isolated game tests.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .tools/refresh-interop.ps1
powershell -NoProfile -ExecutionPolicy Bypass -Command '. .\.tools\env.ps1; dotnet build -c Release -p:SkipGameDeploy=true'
powershell -NoProfile -ExecutionPolicy Bypass -File .tools/run-verification.ps1
```

The verification command builds the mod, checks its sources and data, and exercises single-player and LAN in isolated game copies. To prepare a Workshop package, generate the local descriptor with `.tools/update-vdf.ps1` and then run `.tools/prepare-workshop.ps1`. Workshop packaging checks the exact-build verification proof before staging the DLL. [Project build and Workshop instructions](README.md#сборка)

Development assisted by OpenAI Codex. [Support the mod on Ko-fi](https://ko-fi.com/P8Q02ATKVK)
