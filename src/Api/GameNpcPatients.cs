using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Items;
using AdvancedMedicine.Trauma;

namespace AdvancedMedicine.Api;

// Unity-thread capture. The published directory contains no native references.
internal sealed class GameNpcPatients(string worldId)
{
    private const double RefreshInterval = .2;
    private const int CapturesPerFrame = 8;
    private readonly List<string> _pending = new();
    private readonly Dictionary<PatientId, PatientEntry> _captured = new();
    private readonly HashSet<PatientId> _duplicateIds = new();
    private readonly byte[] _worldHash = SHA256.HashData(Encoding.UTF8.GetBytes(worldId));
    private PatientDirectory _published = PatientDirectory.Empty;
    private double _nextSweep;
    private int _cursor;
    private int _lastFrame = -1;
    private long _revision;

    internal PatientDirectory Update(int frame, double now, long observedGameMilliseconds)
    {
        if (_lastFrame == frame) return _published;
        _lastFrame = frame;
        var active = GOAPNPCManager.instance?.activeNPCs;
        if (active == null || active.Count == 0)
        {
            _pending.Clear();
            _captured.Clear();
            _duplicateIds.Clear();
            return _published = PatientDirectory.Empty;
        }
        if (_pending.Count == 0)
        {
            if (now < _nextSweep) return _published;
            _nextSweep = now + RefreshInterval;
            _cursor = 0;
            _captured.Clear();
            _duplicateIds.Clear();
            foreach (var entry in active)
                _pending.Add(entry.Key);
        }

        Span<PartHealth> parts = stackalloc PartHealth[CharacterTrauma.Count];
        int end = Math.Min(_cursor + CapturesPerFrame, _pending.Count);
        while (_cursor < end)
        {
            string nativeId = _pending[_cursor++];
            if (!Guid.TryParse(nativeId, out var stableId) ||
                !TryResolve(nativeId, out var actor, out var data, out var persisted)) continue;
            var id = CreateId(stableId);
            if (_duplicateIds.Contains(id)) continue;
            if (_captured.Remove(id))
            {
                _duplicateIds.Add(id);
                continue;
            }
            if (Observe(id, nativeId, actor, data, persisted, parts, observedGameMilliseconds, out var entry))
                _captured.Add(id, entry);
        }
        if (_cursor < _pending.Count) return _published;
        _pending.Clear();
        if (_captured.Count == _published.Count)
        {
            bool same = true;
            foreach (var entry in _captured)
                if (!_published.TryGet(entry.Key, out var previous) || previous != entry.Value)
                {
                    same = false;
                    break;
                }
            if (same) return _published;
        }
        return _published = new PatientDirectory(_captured.Values);
    }

    internal static bool TryResolve(string nativeId, out HumanCharacterController actor, out CharacterData data,
        out CharacterData persisted)
    {
        actor = null;
        data = persisted = null;
        var active = GOAPNPCManager.instance?.activeNPCs;
        if (active == null || !active.TryGetValue(nativeId, out var agent) ||
            agent == null || agent.WasCollected || agent.Pointer == IntPtr.Zero) return false;
        var npc = agent.npcData;
        actor = agent.humanCharacter;
        if (npc == null || npc.WasCollected || npc.Pointer == IntPtr.Zero || npc.npcGUID != nativeId ||
            actor == null || actor.WasCollected || actor.Pointer == IntPtr.Zero || !actor.isActiveAndEnabled ||
            actor.isPlayer || actor.isNetPuppet || actor.deadFlag || actor.hp <= 0f) return false;
        data = actor.characterData;
        persisted = npc.characterData;
        return data != null && !data.WasCollected && data.Pointer != IntPtr.Zero &&
            persisted != null && !persisted.WasCollected && persisted.Pointer != IntPtr.Zero &&
            !string.IsNullOrEmpty(data.characterId) && data.characterId == persisted.characterId;
    }

    internal static NpcTreatmentTarget Treatment(string nativeId, HumanCharacterController actor,
        CharacterData data, CharacterData persisted, CharacterTrauma trauma) =>
        new(nativeId, data.characterId, actor.Pointer, data.Pointer,
            GameMedkitCapture.ReadRules(actor, data, trauma, data.Pointer == persisted.Pointer &&
                CompanionTreatment.CanAct(actor) && !actor.netBeingAidedFlag && !CharacterAidManager.IsBeingRescued(actor)));

    private bool Observe(PatientId id, string nativeId, HumanCharacterController actor, CharacterData data,
        CharacterData persisted, Span<PartHealth> parts, long elapsed, out PatientEntry entry)
    {
        entry = default;
        var trauma = TraumaState.ExistingForNpc(data);
        if (!GameHealthPublisher.TryCapture(actor, data, trauma, parts, out float hp, out float? blood)) return false;
        var treatment = Treatment(nativeId, actor, data, persisted, trauma);
        _published.TryGet(id, out var previous);
        var snapshot = previous.Snapshot;
        if (previous.Treatment != treatment || !GameHealthPublisher.Matches(snapshot, hp, blood, parts))
            snapshot = new(id, ++_revision, elapsed, hp, blood, parts);
        entry = new(new(id, PatientKind.NonPlayerCharacter, data.characterName ?? string.Empty), snapshot, treatment);
        return true;
    }

    internal PatientDirectory Refresh(PatientId id, string nativeId, HumanCharacterController actor,
        CharacterData data, long elapsed)
    {
        Span<PartHealth> parts = stackalloc PartHealth[CharacterTrauma.Count];
        if (!_published.TryGet(id, out _) || !Observe(id, nativeId, actor, data, data, parts, elapsed, out var entry))
            throw new InvalidOperationException("Could not publish the treated NPC.");
        _pending.Clear(); // A partially captured sweep could contain the pre-treatment health.
        return _published = _published.Replace(entry);
    }

    internal PatientId CreateId(Guid stableId)
    {
        Span<byte> input = stackalloc byte[48];
        Span<byte> digest = stackalloc byte[32];
        _worldHash.CopyTo(input);
        stableId.TryWriteBytes(input[32..]);
        SHA256.HashData(input, digest);
        return new(new Guid(digest[..16]));
    }
}
