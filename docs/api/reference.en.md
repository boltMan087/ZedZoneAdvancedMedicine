# Advanced Medicine API V1 reference

[API documentation](README.md#english) · [Русский](reference.md) · [Integration guide](guide.en.md)

The public surface is in `AdvancedMedicine.Api.V1` in `AdvancedMedicine.dll`. The BepInEx plugin ID is `advancedmedicine`, the CLR assembly version is `1.0.0.0`, and the assembly metadata key `AdvancedMedicine.Api.V1` has the value `preview.1`. Keep this metadata value when making a binary-compatible update for existing `preview.1` consumers. An incompatible contract requires a new API namespace. For compatibility, preserve the exported signatures, constructors, enum values and meanings, and the behavior of requests and receipts already in use.

## Reading health

| Type or member | Contract |
| --- | --- |
| `MedicineApi.Connect()` / `MedicineConnection` | Get the process-wide connection. `Capabilities` advertises `LocalPlayerHealth` (1), `Treatments` (2), `PatientRegistry` (4), `OfflineNpcTreatment` (8), and `CoopNpcTreatment` (16). `None` is 0. Check availability in the current world separately. |
| `OpenCurrentWorld()` / `MedicalWorld` | Open the current session. `SessionId` and `LocalPatient` change across session boundaries. Open the world again after a load or disconnect. |
| `PatientId`, `PatientInfo`, `PatientKind` | A GUID, the listed patient's ID, kind and display name, and the kind values `LocalPlayer` (1) and `NonPlayerCharacter` (2). A native NPC retains the same key across reloads of the same world. |
| `Get`, `GetMany` / `HealthSnapshot`, `PartHealth` | Immutable observations. A batch observes a single publication, preserves order and duplicates, and returns one `ApiResult` per key. HP is in game units, blood is in millilitres when supplied, and `ObservedGameMilliseconds` is game time relative to the session. `Revision` is an opaque freshness token. |
| `BodyPart` | `Head` (0), `Torso` (1), `LeftArm` (2), `RightArm` (3), `LeftLeg` (4), `RightLeg` (5). Parts use that order in a complete snapshot. |
| `PartConditions` | Bit flags `None` (0), `Bleeding` (1), `HeavyBleeding` (2), `Fracture` (4), `Critical` (8), `Tourniquet` (16), and `Splint` (32). |
| `ListPatients` / `PatientQuery`, `PatientPage`, `PatientCursor` | Filter by kind and by case-insensitive substring of the display name. Pass the opaque `NextCursor` with the same filter in the same session. A null cursor ends paging. Pages see current publications as the registry changes. |

`Get`, `GetMany`, and `ListPatients` can run from worker threads. Absence from the registry means `PatientNotFound` for that read. The registry contains the local player and visible active NPCs. A co-op guest can see up to 12 nearby eligible NPCs. The guest requests updates about once per second and drops the remote view after three seconds without a refresh. Sessions may change while a consumer holds an old world or cursor.

## Treatment

| Type or member | Contract |
| --- | --- |
| `OpenTreatments()` / `ITreatments.List()` | Discover treatment in the current world and list its procedures. The supported `ProcedureId` is `advancedmedicine:medkit`. |
| `ListAvailable` / `AvailableItem`, `ItemRef`, `ItemCost` | Read eligible carried medkits for the local doctor. `ItemDefinitionId` identifies the kind of item. Retain the full item reference with its `Key`, `Version`, and `SaveGeneration` for the quote. Costs and availability use item units and medkit charge points. |
| `Quote` / `TreatmentQuoteRequest`, `TreatmentTarget`, `TreatmentQuote` | Supply the patient, local doctor, procedure, medkit and body part. The quote provides the effective target, revision, save generation, cost, failure probability in the range 0–1, and expected HP and blood gains on success. The medkit procedure currently uses charge points with zero failure probability. |
| `ApplyAsync` / `TreatmentRequest` | Use a new nonempty operation GUID for each new intent and keep the entire request, including quoted revision, target and generation, for recovery. The provider revalidates the patient, item and authority before execution. Cancelling the wait can leave an accepted operation in progress. |
| `GetReceipt` / `TreatmentReceipt` | Look up an operation using its GUID in the appropriate world. Check `Outcome`, optional `Rejection`, and `ConfirmedConsumption`. The receipt also carries the save generation and can carry a result revision or failure roll. Replaying an identical retained request returns its known result. |

| Mode | Treatment targets |
| --- | --- |
| Single-player | Local player and eligible active NPCs. |
| Co-op guest | Active eligible NPCs within two game units at the same level and height. The host authorizes and saves the effect. The guest uses a medkit from their own inventory. |
| Co-op host | Health reads. The public treatment interface can return `Unsupported`. |

The batch and page size limits are both 128. Pages default to 32 and name filters accept up to 128 characters. The treatment executor takes up to eight queued requests and tracks up to 128 operation IDs, including IDs recovered from saved receipts. A full queue, a full operation table or an in-progress settlement can produce `Busy`. The executor retains tracked IDs for replay, so waiting only helps while the queue or a settlement is busy. Keep unresolved requests with their original IDs. Native world saving can delay receipts and game frames. Treatment timing depends on the world and the machine.

## Status and outcomes

`ApiResult<T>.IsSuccess` is true for `Ok`. `ApplyAsync` can return `Ok` while the receipt is still pending.

| `ApiStatus` | Meaning |
| --- | --- |
| `Unknown` (0) | Default or unknown operation status. |
| `Ok` (1) | The call returned a value. Check the receipt's outcome for a treatment. |
| `WorldUnavailable` (2) | Open the world again after it is ready. |
| `PatientNotFound` (3) | The patient is absent from the current view or unavailable for treatment. |
| `Unsupported` (4) | The current mode, extension or procedure lacks support. |
| `NotAuthorized` (5) | The doctor, patient or item fails an authority or eligibility check. |
| `RevisionConflict` (6) | Refresh the patient and item and quote again. |
| `OperationConflict` (7) | This ID belongs to an existing request with different fields. |
| `Busy` (8) | The executor currently cannot accept another request. |
| `InvalidRequest` (9) | Check IDs, field values, batch or page limits, and cursor scope. |
| `ReceiptNotFound` (10) | The current view has no receipt for this ID. Keep the request for reconciliation. |
| `NotApplicable` (11) | The procedure and current target or medkit charge yield no treatment. |

| `TreatmentOutcome` | Meaning |
| --- | --- |
| `PendingReconciliation` (1) | Continue checking the original operation ID for the final result. |
| `NoEffect` (2) | The treatment had no effect and consumed nothing. A `Rejection` may explain why. |
| `Succeeded` (3) | Apply the receipt's confirmed consumption to your display and refresh health. |
| `FailedWithConsumption` (4) | Defined for a treatment failure that consumes a resource. The current medkit procedure has zero failure probability. |
| `Cancelled` (5) | The provider abandoned the queued operation. Caller cancellation of the wait is separate. |
