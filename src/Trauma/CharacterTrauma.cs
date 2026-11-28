using System;
using System.Globalization;
using System.Text;

namespace AdvancedMedicine.Trauma;

/// <summary>
/// Изолированное состояние травм одного персонажа (игрока или NPC).
/// Не зависит от Unity/IL2CPP, чтобы сериализацию и мутации можно было тестировать автономно.
/// </summary>
public sealed class CharacterTrauma
{
    public const int Head = 0, Torso = 1, LArm = 2, RArm = 3, LLeg = 4, RLeg = 5, Count = 6;

    public sealed class Part
    {
        public bool HeavyBleed;
        public bool Critical;
        public bool Fracture;
        public float FractureHealLeft; // секунд игрового времени до самостоятельного срастания (0 = не срастается сам)
        public bool Tourniquet;        // наложен жгут (метка, снимается когда часть тела вылечена)
        public bool Splinted;          // наложена шина (метка, снимается когда часть тела вылечена)
        public bool HasAnything => Critical || HeavyBleed || Fracture || Tourniquet || Splinted;
    }

    public readonly Part[] Parts = { new(), new(), new(), new(), new(), new() };

    public float PainkillerLeft;
    public bool PainkillerWasOn;
    public int BloodStage;
    public float BloodAccum;
    public float BleedAccum;
    public bool WasDowned;

    /// <summary>Счётчик изменений для инвалидации UI-кэша.</summary>
    public int Version { get; private set; }

    public void MarkDirty() => Version++;

    public static bool IsLimb(int id) => id >= LArm && id <= RLeg;
    public static bool IsVital(int id) => id == Head || id == Torso;

    public int HeavyBleedCount
    {
        get { int n = 0; foreach (var p in Parts) if (p.HeavyBleed) n++; return n; }
    }

    public int BrokenLegs =>
        (Parts[LLeg].Fracture ? 1 : 0) + (Parts[RLeg].Fracture ? 1 : 0);

    public int BrokenArms =>
        (Parts[LArm].Fracture ? 1 : 0) + (Parts[RArm].Fracture ? 1 : 0);

    public bool Painkilled => PainkillerLeft > 0f;

    public bool Any
    {
        get { foreach (var p in Parts) if (p.HasAnything) return true; return false; }
    }

    public void SetHeavyBleed(int partId, bool value)
    {
        if (partId < 0 || partId >= Count) return;
        if (Parts[partId].HeavyBleed == value) return;
        Parts[partId].HeavyBleed = value;
        MarkDirty();
    }

    public void SetCritical(int partId, bool value)
    {
        if (!IsVital(partId) || Parts[partId].Critical == value) return;
        Parts[partId].Critical = value;
        MarkDirty();
    }

    public bool Critical => Parts[Head].Critical || Parts[Torso].Critical;

    public void SetFracture(int partId, bool value, float healLeft = 0f)
    {
        if (partId < 0 || partId >= Count) return;
        var p = Parts[partId];
        if (p.Fracture == value && (!value || Math.Abs(p.FractureHealLeft - healLeft) < 0.01f)) return;
        p.Fracture = value;
        p.FractureHealLeft = value ? healLeft : 0f;
        MarkDirty();
    }

    public void SetTourniquet(int partId, bool value)
    {
        if (partId < 0 || partId >= Count) return;
        if (Parts[partId].Tourniquet == value) return;
        Parts[partId].Tourniquet = value;
        MarkDirty();
    }

    public void SetSplinted(int partId, bool value)
    {
        if (partId < 0 || partId >= Count) return;
        if (Parts[partId].Splinted == value) return;
        Parts[partId].Splinted = value;
        MarkDirty();
    }

    public void SetPainkiller(float seconds)
    {
        float next = Math.Max(PainkillerLeft, seconds);
        if (next > 0f) PainkillerWasOn = true;
        if (Math.Abs(next - PainkillerLeft) > 0.01f)
        {
            PainkillerLeft = next;
            MarkDirty();
        }
    }

    public void SetBloodStage(int stage)
    {
        if (BloodStage == stage) return;
        BloodStage = stage;
        MarkDirty();
    }

    public void Reset()
    {
        foreach (var p in Parts)
        {
            p.HeavyBleed = false;
            p.Critical = false;
            p.Fracture = false;
            p.FractureHealLeft = 0f;
            p.Tourniquet = false;
            p.Splinted = false;
        }
        PainkillerLeft = 0f;
        PainkillerWasOn = false;
        BloodStage = 0;
        BloodAccum = 0f;
        BleedAccum = 0f;
        WasDowned = false;
        MarkDirty();
    }

    // v2 adds a per-part critical flag; v1 saves remain readable.
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public string Serialize()
    {
        var sb = new StringBuilder("2|");
        for (int i = 0; i < Count; i++)
        {
            var p = Parts[i];
            if (i > 0) sb.Append('/');
            sb.Append(p.HeavyBleed ? '1' : '0').Append(',')
              .Append(p.Fracture ? '1' : '0').Append(',')
              .Append(p.FractureHealLeft.ToString("R", Inv)).Append(',')
              .Append(p.Tourniquet ? '1' : '0').Append(',')
              .Append(p.Splinted ? '1' : '0').Append(',')
              .Append(p.Critical ? '1' : '0');
        }
        sb.Append('|').Append(PainkillerLeft.ToString("R", Inv));
        return sb.ToString();
    }

    public bool Deserialize(string s)
    {
        Reset();
        if (string.IsNullOrEmpty(s)) return false;
        try
        {
            var top = s.Split('|');
            if (top.Length != 3 || (top[0] != "1" && top[0] != "2")) return false;
            bool v2 = top[0] == "2";
            var parts = top[1].Split('/');
            if (parts.Length != Count) return false;
            var parsed = new Part[Count];
            for (int i = 0; i < Count; i++)
            {
                var f = parts[i].Split(',');
                if (f.Length != (v2 ? 6 : 5) || !IsBit(f[0]) || !IsBit(f[1]) || !IsBit(f[3]) || !IsBit(f[4]))
                    return false;
                if (v2 && (!IsBit(f[5]) || (f[5] == "1" && !IsVital(i)))) return false;
                if (!TryReadSeconds(f[2], out float healLeft)) return false;
                parsed[i] = new Part
                {
                    HeavyBleed = f[0] == "1",
                    Critical = v2 && f[5] == "1",
                    Fracture = f[1] == "1",
                    FractureHealLeft = f[1] == "1" ? healLeft : 0f,
                    Tourniquet = f[3] == "1",
                    Splinted = f[4] == "1",
                };
            }
            if (!TryReadSeconds(top[2], out float painkillerLeft)) return false;
            for (int i = 0; i < Count; i++)
            {
                var p = Parts[i];
                p.HeavyBleed = parsed[i].HeavyBleed;
                p.Critical = parsed[i].Critical;
                p.Fracture = parsed[i].Fracture;
                p.FractureHealLeft = parsed[i].FractureHealLeft;
                p.Tourniquet = parsed[i].Tourniquet;
                p.Splinted = parsed[i].Splinted;
            }
            PainkillerLeft = painkillerLeft;
            PainkillerWasOn = PainkillerLeft > 0f;
            MarkDirty();
            return true;
        }
        catch
        {
            Reset();
            return false;
        }
    }

    private static bool IsBit(string value) => value == "0" || value == "1";

    private static bool TryReadSeconds(string value, out float seconds) =>
        float.TryParse(value, NumberStyles.Float, Inv, out seconds) && float.IsFinite(seconds) && seconds >= 0f;
}
