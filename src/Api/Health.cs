using System;
using System.Collections.Generic;
using System.Threading;

[assembly: System.Reflection.AssemblyMetadata("AdvancedMedicine.Api.V1", "preview.1")]

namespace AdvancedMedicine.Api.V1;

public enum ApiStatus
{
    Unknown = 0,
    Ok = 1,
    WorldUnavailable = 2,
    PatientNotFound = 3,
    Unsupported = 4,
    NotAuthorized = 5,
    RevisionConflict = 6,
    OperationConflict = 7,
    Busy = 8,
    InvalidRequest = 9,
    ReceiptNotFound = 10,
    NotApplicable = 11,
}

[Flags]
public enum ApiCapabilities
{
    None = 0, LocalPlayerHealth = 1, Treatments = 2, PatientRegistry = 4, OfflineNpcTreatment = 8, CoopNpcTreatment = 16,
}

public readonly record struct ApiResult<T>(ApiStatus Status, T Value)
{
    public bool IsSuccess => Status == ApiStatus.Ok;
}

public readonly record struct PatientId(Guid Value);
public enum PatientKind { LocalPlayer = 1, NonPlayerCharacter = 2 }
public readonly record struct PatientInfo(PatientId Id, PatientKind Kind, string DisplayName);
public readonly record struct PatientQuery(PatientKind? Kind = null, string NameContains = null);

public sealed class PatientCursor
{
    internal PatientCursor(Guid session, PatientQuery query, PatientId after)
    {
        Session = session;
        Query = query;
        After = after;
    }

    internal Guid Session { get; }
    internal PatientQuery Query { get; }
    internal PatientId After { get; }
}

public sealed record PatientPage(IReadOnlyList<PatientInfo> Patients, PatientCursor NextCursor);
public enum BodyPart { Head = 0, Torso = 1, LeftArm = 2, RightArm = 3, LeftLeg = 4, RightLeg = 5 }

[Flags]
public enum PartConditions
{
    None = 0, Bleeding = 1, HeavyBleeding = 2, Fracture = 4, Critical = 8, Tourniquet = 16, Splint = 32,
}

public readonly record struct PartHealth(BodyPart Part, float Hp, float MaxHp, PartConditions Conditions);

public sealed class HealthSnapshot
{
    internal HealthSnapshot(PatientId patient, long revision, long observedGameMilliseconds, float hp,
        float? bloodMilliliters, ReadOnlySpan<PartHealth> parts)
    {
        Patient = patient;
        Revision = revision;
        ObservedGameMilliseconds = observedGameMilliseconds;
        Hp = hp;
        BloodMilliliters = bloodMilliliters;
        Parts = Array.AsReadOnly(parts.ToArray());
    }

    public PatientId Patient { get; }
    public long Revision { get; }
    public long ObservedGameMilliseconds { get; }
    public float Hp { get; }
    public float? BloodMilliliters { get; }
    public IReadOnlyList<PartHealth> Parts { get; }
}

public static class MedicineApi
{
    public static MedicineConnection Connect() => MedicineConnection.Instance;
}

public sealed class MedicineConnection
{
    internal static readonly MedicineConnection Instance = new();
    private Publication _current;

    private MedicineConnection() { }

    public ApiCapabilities Capabilities => ApiCapabilities.LocalPlayerHealth | ApiCapabilities.Treatments |
        ApiCapabilities.PatientRegistry | ApiCapabilities.OfflineNpcTreatment | ApiCapabilities.CoopNpcTreatment;

    public ApiResult<MedicalWorld> OpenCurrentWorld()
    {
        var current = Current;
        return current == null ? new(ApiStatus.WorldUnavailable, null) : new(ApiStatus.Ok, current.World);
    }

    internal Publication Current => Volatile.Read(ref _current);
    internal void Publish(Publication value) => Volatile.Write(ref _current, value);
}

internal sealed record Publication(MedicalWorld World, PatientIndex Patients);

public sealed class MedicalWorld
{
    private Api.MedkitWorldExecutor _treatments;

    internal MedicalWorld(PatientId localPatient) => LocalPatient = localPatient;

    public Guid SessionId { get; } = Guid.NewGuid();
    public PatientId LocalPatient { get; }
    // Discover extension interfaces independently of the world reader.
    public ApiResult<ITreatments> OpenTreatments()
    {
        if (!ReferenceEquals(MedicineConnection.Instance.Current?.World, this))
            return new(ApiStatus.WorldUnavailable, null);
        var treatments = Volatile.Read(ref _treatments);
        return treatments == null ? new(ApiStatus.Unsupported, null) : new(ApiStatus.Ok, treatments);
    }

    internal void PublishTreatments(Api.MedkitWorldExecutor executor) => Volatile.Write(ref _treatments, executor);

    internal void CloseTreatments() => Interlocked.Exchange(ref _treatments, null)?.Close();

    public ApiResult<HealthSnapshot> Get(PatientId patient)
    {
        var current = MedicineConnection.Instance.Current;
        return ReferenceEquals(current?.World, this)
            ? current.Patients.Get(patient) : new(ApiStatus.WorldUnavailable, null);
    }

    public const int MaxBatchSize = 128;
    public const int MaxPatientPageSize = 128;

    // One publication is captured for the entire batch; input order and duplicate keys are preserved.
    public ApiResult<IReadOnlyList<ApiResult<HealthSnapshot>>> GetMany(ReadOnlySpan<PatientId> patients)
    {
        var current = MedicineConnection.Instance.Current;
        return ReferenceEquals(current?.World, this)
            ? current.Patients.GetMany(patients) : new(ApiStatus.WorldUnavailable, null);
    }

    public ApiResult<PatientPage> ListPatients(PatientQuery query = default, PatientCursor cursor = null, int pageSize = 32)
    {
        var current = MedicineConnection.Instance.Current;
        return ReferenceEquals(current?.World, this)
            ? current.Patients.List(SessionId, query, cursor, pageSize) : new(ApiStatus.WorldUnavailable, null);
    }
}

internal readonly record struct PatientEntry(PatientInfo Info, HealthSnapshot Snapshot, Api.NpcTreatmentTarget? Treatment = null);

internal sealed class PatientDirectory
{
    internal static readonly PatientDirectory Empty = new(Array.Empty<PatientEntry>());
    private readonly Dictionary<PatientId, PatientEntry> _entries = new();
    private readonly PatientInfo[] _ordered;

    internal PatientDirectory(IEnumerable<PatientEntry> entries)
    {
        foreach (var entry in entries) _entries.Add(entry.Info.Id, entry);
        _ordered = new PatientInfo[_entries.Count];
        int index = 0;
        foreach (var entry in _entries.Values) _ordered[index++] = entry.Info;
        Array.Sort(_ordered, (left, right) => left.Id.Value.CompareTo(right.Id.Value));
    }

    internal int Count => _ordered.Length;
    internal bool TryGet(PatientId id, out PatientEntry entry) => _entries.TryGetValue(id, out entry);
    internal PatientDirectory Replace(PatientEntry updated)
    {
        var entries = new List<PatientEntry>(_entries.Count);
        foreach (var entry in _entries.Values)
            entries.Add(entry.Info.Id == updated.Info.Id ? updated : entry);
        return new(entries);
    }
    internal PatientInfo At(int index) => _ordered[index];

    internal int StartAfter(PatientId? after)
    {
        if (after == null) return 0;
        int low = 0, high = _ordered.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (_ordered[middle].Id.Value.CompareTo(after.Value.Value) <= 0) low = middle + 1;
            else high = middle;
        }
        return low;
    }
}

internal sealed class PatientIndex
{
    internal PatientEntry? Local { get; }
    internal PatientDirectory Others { get; }

    internal PatientIndex(HealthSnapshot snapshot)
        : this(new(new(snapshot.Patient, PatientKind.LocalPlayer, string.Empty), snapshot), PatientDirectory.Empty) { }

    internal PatientIndex(IEnumerable<HealthSnapshot> snapshots)
    {
        var entries = new List<PatientEntry>();
        foreach (var snapshot in snapshots)
            entries.Add(new(new(snapshot.Patient, PatientKind.NonPlayerCharacter, string.Empty), snapshot));
        Others = new(entries);
    }

    internal PatientIndex(PatientEntry local, PatientDirectory others)
    {
        Local = local;
        Others = others;
    }

    internal ApiResult<HealthSnapshot> Get(PatientId patient)
    {
        if (Local is PatientEntry local && local.Info.Id == patient) return new(ApiStatus.Ok, local.Snapshot);
        return Others.TryGet(patient, out var entry) ? new(ApiStatus.Ok, entry.Snapshot) : new(ApiStatus.PatientNotFound, null);
    }

    internal ApiResult<IReadOnlyList<ApiResult<HealthSnapshot>>> GetMany(ReadOnlySpan<PatientId> patients)
    {
        if (patients.Length > MedicalWorld.MaxBatchSize) return new(ApiStatus.InvalidRequest, null);
        var results = new ApiResult<HealthSnapshot>[patients.Length];
        for (int i = 0; i < patients.Length; i++) results[i] = Get(patients[i]);
        return new(ApiStatus.Ok, Array.AsReadOnly(results));
    }

    internal ApiResult<PatientPage> List(Guid session, PatientQuery query, PatientCursor cursor, int pageSize)
    {
        query = query with { NameContains = (query.NameContains ?? string.Empty).Trim() };
        if (pageSize <= 0 || pageSize > MedicalWorld.MaxPatientPageSize || query.NameContains.Length > 128 ||
            query.Kind is not (null or PatientKind.LocalPlayer or PatientKind.NonPlayerCharacter) ||
            (cursor != null && (cursor.Session != session || cursor.Query.Kind != query.Kind ||
                !string.Equals(cursor.Query.NameContains, query.NameContains, StringComparison.OrdinalIgnoreCase))))
            return new(ApiStatus.InvalidRequest, null);

        PatientInfo? local = Local?.Info;
        if (cursor != null && local is PatientInfo info && info.Id.Value.CompareTo(cursor.After.Value) <= 0) local = null;
        int index = query.Kind == PatientKind.LocalPlayer ? Others.Count : Others.StartAfter(cursor?.After);
        var page = new List<PatientInfo>(pageSize);
        while (index < Others.Count || local.HasValue)
        {
            PatientInfo next;
            if (local is PatientInfo view && (index == Others.Count || view.Id.Value.CompareTo(Others.At(index).Id.Value) < 0))
            {
                next = view;
                local = null;
            }
            else next = Others.At(index++);
            if ((query.Kind.HasValue && next.Kind != query.Kind.Value) ||
                !next.DisplayName.Contains(query.NameContains, StringComparison.OrdinalIgnoreCase)) continue;
            if (page.Count == pageSize)
                return new(ApiStatus.Ok, new(page.AsReadOnly(), new(session, query, page[^1].Id)));
            page.Add(next);
        }
        return new(ApiStatus.Ok, new(page.AsReadOnly(), null));
    }
}
