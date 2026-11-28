using System;
using System.Collections.Generic;
using AdvancedMedicine.Localization;

namespace AdvancedMedicine.Trauma;

/// <summary>
/// Реестр состояний травм персонажей. Локальный игрок использует экземпляр <see cref="Local"/>
/// (синхронизируемый с сейвом в TraumaPersistence), а для остальных персонажей заводится
/// отдельное состояние по ID персонажа в текущей игровой сессии.
/// </summary>
internal static class TraumaState
{
    public const int Head = CharacterTrauma.Head;
    public const int Torso = CharacterTrauma.Torso;
    public const int LArm = CharacterTrauma.LArm;
    public const int RArm = CharacterTrauma.RArm;
    public const int LLeg = CharacterTrauma.LLeg;
    public const int RLeg = CharacterTrauma.RLeg;
    public const int Count = CharacterTrauma.Count;

    public static readonly CharacterTrauma Local = new();
    private static readonly Dictionary<string, CharacterTrauma> ByCharacterId = new(StringComparer.Ordinal);

    public static CharacterTrauma For(HumanCharacterController c)
    {
        if (c == null || c.WasCollected || c.Pointer == IntPtr.Zero) return new CharacterTrauma();
        if (LocalPlayer.Is(c))
        {
            TraumaPersistence.EnsureBound(c.characterData);
            return Local;
        }
        return ForNonLocal(c.characterData);
    }

    public static CharacterTrauma For(CharacterData cd)
    {
        if (cd == null || cd.WasCollected || cd.Pointer == IntPtr.Zero) return new CharacterTrauma();
        if (TraumaUi.IsLocal(cd))
        {
            TraumaPersistence.EnsureBound(cd);
            return Local;
        }
        return ForNonLocal(cd);
    }

    private static CharacterTrauma ForNonLocal(CharacterData data)
    {
        string id = data != null && !data.WasCollected && data.Pointer != IntPtr.Zero ? data.characterId : null;
        if (string.IsNullOrEmpty(id)) return new CharacterTrauma();
        var state = ExistingForNpc(data);
        if (state == null)
        {
            state = new CharacterTrauma();
            ByCharacterId[id] = state;
        }
        return state;
    }

    internal static CharacterTrauma ExistingForNpc(CharacterData data)
    {
        string id = data.characterId;
        if (string.IsNullOrEmpty(id)) return null;
        if (ByCharacterId.TryGetValue(id, out var state)) return state;
        string saved = TraumaPersistence.Read(data, Api.SavedNpcTreatment.PropertyKey);
        if (saved == null || saved.Length <= 33 || saved[32] != ':') return null;
        state = new CharacterTrauma();
        if (!state.Deserialize(saved[33..])) return null;
        ByCharacterId.Add(id, state);
        return state;
    }

    public static void ResetSession()
    {
        Local.Reset();
        ByCharacterId.Clear();
    }

    public static CharacterTrauma.Part[] Parts => Local.Parts;
    public static int HeavyBleedCount => Local.HeavyBleedCount;
    public static int BrokenLegs => Local.BrokenLegs;
    public static int BrokenArms => Local.BrokenArms;
    public static float PainkillerLeft
    {
        get => Local.PainkillerLeft;
        set => Local.PainkillerLeft = value;
    }
    public static bool Painkilled => Local.Painkilled;
    public static bool Any => Local.Any;
    public static int Version => Local.Version;

    public static void MarkDirty() => Local.MarkDirty();
    public static bool IsLimb(int id) => CharacterTrauma.IsLimb(id);
    public static bool IsVital(int id) => CharacterTrauma.IsVital(id);
    public static void Reset() => Local.Reset();
    public static string Serialize() => Local.Serialize();

    public static bool Deserialize(string s)
    {
        bool ok = Local.Deserialize(s);
        if (!ok && !string.IsNullOrEmpty(s))
            Plugin.Logger?.LogWarning($"[Save] bad trauma state '{s}'");
        return ok;
    }

    public static string Ru(int id) => Loc.Get($"part.{id}", true);
}
