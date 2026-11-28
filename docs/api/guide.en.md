# Advanced Medicine API

[API documentation](README.md#english) · [Русский](guide.md) · [V1 reference](reference.en.md)

This guide is for BepInEx plugin authors. The current `AdvancedMedicine.Api.V1` contract is `preview.1`.

## Connect

1. Install an Advanced Medicine build that supports `preview.1`.
2. Reference the installed `AdvancedMedicine.dll` in your plugin project. Set `Private="false"` (`Copy Local = False`) to use the DLL from the installed mod.
3. Declare a BepInEx dependency on `advancedmedicine`. For a required integration, add `[BepInDependency("advancedmedicine", BepInDependency.DependencyFlags.HardDependency)]` to your plugin class.
4. Open the medical world after loading a save or joining a game. For an optional integration, check that the provider is loaded and its assembly metadata contains `AdvancedMedicine.Api.V1 = preview.1` before accessing its types. [Plugin loading example](../../tests/AmApiConsumer/Plugin.cs)

The sample project builds in optional mode by default. Pass `-p:Strict=true` to build the hard-dependency variant. Run the build from the Advanced Medicine checkout with the ZED ZONE toolchain configured. Copy the resulting consumer DLL into `BepInEx/plugins` alongside the installed Advanced Medicine mod. The test sample writes its observations when launched by the isolated game harness. [Sample project](../../tests/AmApiConsumer/AmApiConsumer.csproj)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -Command '. .\.tools\env.ps1; dotnet build tests/AmApiConsumer/AmApiConsumer.csproj -c Release'
```

## Find and read patients

- `world.LocalPatient` is the local player’s ID. `world.Get(id)` returns a snapshot with overall HP, body part HP and conditions, and blood volume in millilitres when available.
- `world.ListPatients()` returns a page of patients. Pass `new PatientQuery(PatientKind.NonPlayerCharacter, "name")` to find NPCs by part of their display name. Pass `NextCursor` with the same filter to get the next page.
- `world.GetMany(ids)` reads up to 128 patients from a single registry snapshot. Results follow the input order, with a status for each ID. You can call `Get`, `GetMany`, and `ListPatients` from a background thread.

The local player ID and cursors are scoped to the current session. An NPC’s ID stays the same when you reload the same world. You can read an NPC’s health while it appears in the registry.

## Quote and apply treatment

In single-player, the local player can treat themselves and active NPCs. In co-op, a guest can treat nearby active NPCs on the same level. The host validates the patient and saves the result, and the guest supplies the medkit from their inventory. Check `OpenTreatments()` in the current world before calling the treatment API.

This example picks the first NPC and the first available medkit. In your plugin’s UI, use the patient, medkit, and body part the player selected.

```csharp
using System;
using AdvancedMedicine.Api.V1;

var opened = MedicineApi.Connect().OpenCurrentWorld();
if (!opened.IsSuccess) return;

var world = opened.Value;
var patients = world.ListPatients(new(PatientKind.NonPlayerCharacter));
var treatment = world.OpenTreatments();
if (!patients.IsSuccess || patients.Value.Patients.Count == 0 || !treatment.IsSuccess)
    return;

var api = treatment.Value;
var procedure = new ProcedureId("advancedmedicine:medkit");
var kits = api.ListAvailable(world.LocalPatient, procedure);
if (!kits.IsSuccess || kits.Value.Count == 0) return;

var intent = new TreatmentQuoteRequest(patients.Value.Patients[0].Id,
    world.LocalPatient, procedure, kits.Value[0].Reference, new(BodyPart.LeftArm));
var quote = api.Quote(intent);
if (!quote.IsSuccess) return;

Console.WriteLine($"Cost: {quote.Value.Cost.MedkitPoints} medkit points");
var request = new TreatmentRequest(Guid.NewGuid(),
    intent with { Target = quote.Value.Target }, quote.Value.PatientRevision)
    { SaveGeneration = quote.Value.SaveGeneration };

// After the player confirms, save request for recovery and submit it.
var result = await api.ApplyAsync(request);
Console.WriteLine(result.IsSuccess ? result.Value.Outcome.ToString() : result.Status.ToString());
```

`Quote` estimates the cost and effect. Use the revision and `SaveGeneration` from the quote in `ApplyAsync`. `Cost.MedkitPoints` is the charge cost and `HpGainOnSuccess` is the expected gain in overall HP.

## Receipts and retries

`ApplyAsync` can return `Ok` with a pending receipt. Check its `Outcome` and keep the original `TreatmentRequest` until the result is final.

| Result | What to do |
| --- | --- |
| `Succeeded` | Use `ConfirmedConsumption` and refresh health and inventory. |
| `PendingReconciliation` | Call `GetReceipt(request.OperationId)`. After reconnecting, reopen the API in the same world. |
| `NoEffect` | The treatment had no effect and consumed nothing. `Rejection` explains why when present. |
| `ReceiptNotFound` | Check the ID and world. Consumption remains uncertain until you can reconcile the operation. |
| `RevisionConflict`, `PatientNotFound`, `NotApplicable` | Refresh health and available medkits. For a new intent, get a new quote and create a new ID. |
| `Busy`, `OperationConflict` | For `Busy`, retry the exact request later. For an ID conflict, look up the original request or its receipt. |
| `NotAuthorized`, `InvalidRequest` | Check the doctor, medkit, and request fields before getting a new quote. |
| `WorldUnavailable`, `Unsupported` | Reopen the world after it loads and check treatment availability in the current mode. |

After loading a save containing the confirmed operation, replaying the exact original request returns the same receipt without charging twice. Cancelling `ApplyAsync` cancels the caller's wait. A request already accepted by the provider can continue and be reconciled under the same ID.
