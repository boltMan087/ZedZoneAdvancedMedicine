using System;
using AdvancedMedicine.Api.V1;
using AdvancedMedicine.Trauma;
using UnityEngine;
using UnityEngine.SceneManagement;
using ZedZone.Net;

namespace AdvancedMedicine.Api;

internal static class GameHealthPublisher
{
    private static IntPtr _character;
    private static int _scene;
    private static string _nativeWorld;
    private static bool _online;
    private static double _openedAt;
    private static double _nextNameRefresh;
    private static GameNpcPatients _npcPatients;

    internal static void Close()
    {
        var connection = MedicineConnection.Instance;
        connection.Current?.World.CloseTreatments();
        connection.Publish(null);
        _npcPatients = null;
        GameCoopNpcTreatment.Reset();
    }

    // Called only on the Unity thread after trauma is bound and the medical tick finishes.
    internal static void Update(HumanCharacterController player)
    {
        var scene = SceneManager.GetActiveScene();
        bool online = NetworkManager.isOnline;
        var worldId = Items.CoopTreatmentTransport.WorldId;
        var data = player?.characterData;
        if (player == null || !scene.isLoaded || scene.name == "MainMenu" || InGameController.instance == null ||
            GameInitPanel._instance?.isIniting == true || (online && !NetworkManager.worldMessagesAllowed) ||
            string.IsNullOrEmpty(worldId) || data == null || data.WasCollected || data.Pointer == IntPtr.Zero)
        {
            Close();
            return;
        }

        var trauma = TraumaState.Local;
        Span<PartHealth> parts = stackalloc PartHealth[CharacterTrauma.Count];
        if (!TryCapture(player, data, trauma, parts, out float hp, out float? blood))
        {
            Close();
            return;
        }

        var connection = MedicineConnection.Instance;
        var current = connection.Current;
        MedicalWorld world;
        PatientEntry? previous = null;
        if (current != null && _character == data.Pointer && _scene == scene.handle && _nativeWorld == worldId && _online == online)
        {
            world = current.World;
            previous = current.Patients.Local;
        }
        else
        {
            current?.World.CloseTreatments();
            _character = data.Pointer;
            _scene = scene.handle;
            _nativeWorld = worldId;
            _online = online;
            _openedAt = Time.timeAsDouble;
            world = new(new PatientId(Guid.NewGuid()));
            _npcPatients = new(worldId);
        }

        long elapsed = (long)Math.Max(0d, (Time.timeAsDouble - _openedAt) * 1000d);
        var snapshot = previous?.Snapshot;
        if (!Matches(snapshot, hp, blood, parts))
            snapshot = new(world.LocalPatient, (snapshot?.Revision ?? 0) + 1, elapsed, hp, blood, parts);
        double now = Time.unscaledTimeAsDouble;
        string name = previous?.Info.DisplayName;
        if (previous == null || now >= _nextNameRefresh)
        {
            name = data.characterName ?? string.Empty;
            _nextNameRefresh = now + .2;
        }
        var local = new PatientEntry(new(world.LocalPatient, PatientKind.LocalPlayer, name), snapshot);
        var others = NetworkManager.isClient ? GameCoopNpcTreatment.GuestPatients(world, Time.unscaledTime) :
            _npcPatients.Update(Time.frameCount, now, elapsed);
        if (previous == local && ReferenceEquals(current.Patients.Others, others)) return;
        connection.Publish(new Publication(world, new PatientIndex(local, others)));
    }

    internal static HealthSnapshot RefreshTreatedNpc(MedicalWorld world, PatientId id, string nativeId,
        HumanCharacterController actor, CharacterData data)
    {
        var connection = MedicineConnection.Instance;
        var current = connection.Current;
        if (current?.World != world || current.Patients.Local is not PatientEntry local)
            throw new InvalidOperationException("The originating medical world has closed.");
        long elapsed = (long)Math.Max(0d, (Time.timeAsDouble - _openedAt) * 1000d);
        var updated = _npcPatients.Refresh(id, nativeId, actor, data, elapsed);
        connection.Publish(new(world, new(local, updated)));
        return world.Get(id).Value;
    }

    internal static bool TryCapture(HumanCharacterController actor, CharacterData data, CharacterTrauma trauma,
        Span<PartHealth> parts, out float hp, out float? blood)
    {
        hp = actor.hp;
        blood = data.characterStatusData?.bloodVolume;
        if (!float.IsFinite(hp) || (blood.HasValue && !float.IsFinite(blood.Value))) return false;
        var body = data.bodypartsData;
        for (int i = 0; i < parts.Length; i++)
        {
            var wound = body?.GetBodyPartDataByID(i);
            if (wound == null || !float.IsFinite(wound.hp) || !float.IsFinite(wound.maxHP) || wound.maxHP <= 0) return false;
            var state = trauma?.Parts[i];
            var conditions = PartConditions.None;
            if (wound.isBleeding) conditions |= PartConditions.Bleeding;
            if (state?.HeavyBleed == true) conditions |= PartConditions.HeavyBleeding;
            if (state?.Fracture == true) conditions |= PartConditions.Fracture;
            if (state?.Critical == true) conditions |= PartConditions.Critical;
            if (state?.Tourniquet == true) conditions |= PartConditions.Tourniquet;
            if (state?.Splinted == true) conditions |= PartConditions.Splint;
            parts[i] = new((BodyPart)i, wound.hp, wound.maxHP, conditions);
        }
        return true;
    }

    internal static bool Matches(HealthSnapshot previous, float hp, float? blood, ReadOnlySpan<PartHealth> parts)
    {
        if (previous == null || previous.Hp != hp || previous.BloodMilliliters != blood) return false;
        for (int i = 0; i < parts.Length; i++)
            if (parts[i] != previous.Parts[i]) return false;
        return true;
    }
}
