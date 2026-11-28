using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using AdvancedMedicine.Trauma;

namespace AdvancedMedicine.Api;

// Game-thread state. A staged property is only a proposed checkpoint until the native save is reread.
internal sealed class GameMedkitSave
{
    private const string Key = "zzApiMedkitV1";
    private const string VerifiedNpcKey = "zzApiVerifiedNpcCheckpointV1";
    private static GameMedkitSave _current;
    private readonly IntPtr _character;
    private string _pending;
    private MedkitSaveSnapshot _staged;
    private Task<bool> _verification;

    private GameMedkitSave(CharacterData data, string worldId)
    {
        _character = data.Pointer;
        WorldId = worldId;
        CharacterId = data.characterId;
        Committed = Read(data, worldId);
        if (LatestNpc(Committed) is { } npc)
        {
            string checkpointId = Committed.CheckpointId.ToString("N");
            if (TraumaPersistence.Read(data, VerifiedNpcKey) != checkpointId)
            {
                if (!ContainsNpc(GameController.instance?.gameData, npc))
                    throw new InvalidOperationException("The loaded treatment checkpoint is missing its NPC record.");
                TraumaPersistence.Write(data, checkpointId, VerifiedNpcKey);
            }
        }
    }

    internal string WorldId { get; }
    internal string CharacterId { get; }
    internal MedkitSaveSnapshot Committed { get; private set; }

    internal static void Reset() => _current = null;

    internal static GameMedkitSave Bind()
    {
        var data = LocalPlayer.Alive()?.characterData;
        string worldId = GameController.instance?.gameData?.id;
        if (data == null || string.IsNullOrEmpty(data.characterId) || string.IsNullOrEmpty(worldId))
            throw new InvalidOperationException("Treatment checkpoints require a live local world and character.");
        if (_current == null || !_current.Matches(data, worldId))
            _current = new(data, worldId);
        return _current;
    }

    internal static MedkitSaveSnapshot Read(CharacterData data, string worldId) =>
        MedkitSaveSnapshot.Read(TraumaPersistence.Read(data, Key), worldId, data.characterId);

    internal bool CanStage(MedkitSaveSnapshot basis) =>
        ReferenceEquals(_current, this) && ReferenceEquals(Committed, basis) && _staged == null &&
        Matches(LocalPlayer.Alive()?.characterData, GameController.instance?.gameData?.id);

    internal bool ScopeChanged()
    {
        string worldId = GameController.instance?.gameData?.id;
        var data = LocalPlayer.Alive()?.characterData;
        return !ReferenceEquals(_current, this) || (!string.IsNullOrEmpty(worldId) && worldId != WorldId) ||
            (data != null && data.characterId != CharacterId);
    }

    internal void Stage(MedkitSaveSnapshot basis, MedkitSaveSnapshot snapshot)
    {
        if (!CanStage(basis) || snapshot.ParentCheckpointId != (basis?.CheckpointId ?? Guid.Empty))
            throw new InvalidOperationException("The treatment checkpoint no longer extends the current save.");

        string json = JsonSerializer.Serialize(snapshot);
        MedkitSaveSnapshot.Read(json, WorldId, CharacterId);
        var data = LocalPlayer.Alive()?.characterData;
        if (!TraumaPersistence.FlushForSave(data) || !TraumaPersistence.Write(data, json, Key))
            throw new InvalidOperationException("Could not stage the treatment checkpoint with player data.");
        _pending = json;
        _staged = snapshot;
    }

    internal Task<bool> VerifyAsync(MedkitSaveSnapshot snapshot)
    {
        if (!ReferenceEquals(_current, this) || !ReferenceEquals(_staged, snapshot))
            throw new InvalidOperationException("The treatment checkpoint has no active staged record.");
        string slot = FormattableString.Invariant($"{WorldId}{GameDataManager.slotIndexStr}{GameDataManager.autoSaveSlotIndex}.game");
        string path = Path.Combine(GameConfigs.gameDataSavingPath, slot);
        string expected = _pending;
        var npc = LatestNpc(snapshot);
        return _verification = Task.Run(() => MedkitSlotRecord.Matches(File.ReadAllBytes(path), WorldId, CharacterId, Key, expected, npc));
    }

    internal bool Confirm(MedkitSaveSnapshot snapshot)
    {
        if (!ReferenceEquals(_current, this) || !ReferenceEquals(_staged, snapshot) || ScopeChanged() ||
            _verification?.IsCompletedSuccessfully != true || !_verification.Result) return false;
        Committed = snapshot;
        // Later native saves may legitimately remove the NPC. Preserve the verified receipt in those slots.
        if (LatestNpc(snapshot) != null && LocalPlayer.Alive()?.characterData is { } data)
            TraumaPersistence.Write(data, snapshot.CheckpointId.ToString("N"), VerifiedNpcKey);
        _verification = null;
        _staged = null;
        _pending = null;
        return true;
    }

    private bool Matches(CharacterData data, string worldId) =>
        data != null && data.Pointer == _character && worldId == WorldId && data.characterId == CharacterId;

    private static SavedNpcTreatment LatestNpc(MedkitSaveSnapshot snapshot) =>
        snapshot?.Operations.Length > 0 ? snapshot.Operations[^1].Npc : null;

    internal static bool ContainsNpc(GameData game, SavedNpcTreatment saved)
    {
        var npcs = game?.npcList;
        if (npcs == null) return false;
        foreach (var npc in npcs)
        {
            if (npc?.npcGUID != saved.NativeId) continue;
            var data = npc.characterData;
            return data?.characterId == saved.CharacterId &&
                TraumaPersistence.Read(data, SavedNpcTreatment.PropertyKey) == saved.PropertyValue;
        }
        return false;
    }
}
