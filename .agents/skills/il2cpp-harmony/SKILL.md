---
name: il2cpp-harmony
description: >-
  Rules and patterns for Unity 2023.1 IL2CPP, BepInEx 6 (be.793), HarmonyX patching,
  and decompiling ZED ZONE assemblies with Cpp2IL and ilspycmd. Use when writing or
  debugging Harmony patches, Unity MonoBehaviours, IL2CPP interop casts, delegates,
  or inspecting Assembly-CSharp.dll.
---

# IL2CPP & HarmonyX Guidelines

ZED ZONE runs on **Unity 2023.1 (IL2CPP, x64)** with **BepInEx 6.0.0-be.793** and **HarmonyX**.

## Mandatory IL2CPP Patterns

1. **Never use C# `is` or `as` on IL2CPP proxy types.**
   Managed proxies wrap native pointers; C# type-checking fails on subclasses/interfaces across the interop boundary. Always use `.TryCast<T>()`:
   ```csharp
   var food = attr?.TryCast<ItemAttr_Food>();
   if (attacker.TryCast<ZombieController>() != null) ...
   ```
2. **Convert managed delegates before passing them to IL2CPP.**
   Use `Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<TTarget>(...)`:
   ```csharp
   DelegateSupport.ConvertDelegate<Il2CppSystem.Func<bool>>(new Func<bool>(() => true))
   btn.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(click));
   ```
3. **Validate cached IL2CPP object references before use.**
   Native Unity/IL2CPP objects can be destroyed between frames:
   ```csharp
   if (obj == null || obj.WasCollected || obj.Pointer == IntPtr.Zero) ...
   ```
4. **Custom `MonoBehaviour` subclasses need the `IntPtr` constructor.**
   Register with `AddComponent<TraumaBehaviour>()` in `Plugin.Load()`, and define:
   ```csharp
   public TraumaBehaviour(IntPtr ptr) : base(ptr) { }
   ```
5. **Isolate every Harmony patch in its own class.**
   `Plugin.PatchAllSafe` (`src/Plugin.cs`) calls `harmony.CreateClassProcessor(t).Patch()` per `[HarmonyPatch]` class inside `try/catch` so a game update renaming one method does not break the entire mod.
   - For coroutine methods (like `BasicExplosion.ExplodeDamage`), locate the compiler-generated nested state machine type and patch its `MoveNext` via `TargetMethod()` + `Prepare()` (see `Src_Explosion` in `src/Damage/DamageSourcePatches.cs`).

## Inspecting Decompiled Game Code

1. Load environment variables first:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -Command ". .\.tools\env.ps1; Get-ChildItem `$env:ZEDZONE_DUMP_CS -Filter *Health*.cs"
   ```
2. Search the decompiled C# reference in `$env:ZEDZONE_DUMP_CS` (falls back to `%TEMP%\claude\dump\cs` if `.tools\dump\cs` has not been generated locally).
3. After a ZED ZONE Steam update, delete `<GameDir>\BepInEx\interop` and run the game once to regenerate interop assemblies, then rebuild `.tools\dump\cs`:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .tools/decompile-game.ps1
   ```
