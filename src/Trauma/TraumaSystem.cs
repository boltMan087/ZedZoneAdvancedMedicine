using System;
using System.Text;
using UnityEngine;
using AdvancedMedicine.Core;
using AdvancedMedicine.Damage;
using AdvancedMedicine.Localization;
using AdvancedMedicine.Trauma.Conditions;
using static AdvancedMedicine.Trauma.TraumaState;

namespace AdvancedMedicine.Trauma;

/// <summary>Координатор системы травм: обработка попаданий, тики условий, лечение и смерть.</summary>
internal static class TraumaSystem
{
    /// <summary>Часть тела с HP ниже этого порога считается уничтоженной (игра понемногу регенит дробные значения).</summary>
    public const float DeadHp = 1f;

    /// <summary>true, пока мод сам наносит урон (тик кровотечения, добивание), чтобы не обрабатывать свои же вызовы.</summary>
    public static bool InternalDamage;

    // ---------- снимок перед попаданием ----------
    public struct HitSnapshot
    {
        public bool Valid;
        public float Hp;
        public float[] PartHp;
    }

    public static HitSnapshot Snapshot(HumanCharacterController c)
    {
        var s = new HitSnapshot { Valid = false, PartHp = new float[Count] };
        var parts = c.characterData?.bodypartsData;
        if (parts == null) return s;
        s.Hp = c.hp;
        for (int i = 0; i < Count; i++)
        {
            var d = parts.GetBodyPartDataByID(i);
            s.PartHp[i] = d != null ? d.hp : 0f;
        }
        s.Valid = true;
        return s;
    }

    // ---------- обработка попадания ----------
    public static void OnHit(HumanCharacterController c, float damage, CharacterBodyPart part,
        bool died, HitSnapshot before, DamageKind kind)
    {
        int partId = part != null ? part.bodypartDataID : -1;
        Loc.EnsureLanguage(c);
        var state = For(c);
        var log = Plugin.DebugLog.Value ? new StringBuilder() : null;
        log?.Append($"[Hit] kind={kind} dmg={damage:0.0} part={LocalPlayer.PartName(partId)} hp={before.Hp:0}->{c.hp:0}");

        if (died)
        {
            state.Reset();
            log?.Append(" DIED -> trauma reset");
            Flush(log);
            return;
        }

        var data = c.characterData?.bodypartsData;
        HeavyBleedCondition.RemoveOverlappingBleeds(state, data);

        if (IsDowned(c))
        {
            log?.Append(" (downed: trauma skipped)");
            Flush(log);
            return;
        }

        if (!before.Valid || data == null)
        {
            Flush(log);
            return;
        }

        float globalDrop = Mathf.Max(0f, before.Hp - c.hp);

        // Взрыв без конкретной части тела: делим урон по всему телу и бросаем условия на каждую часть
        if ((partId < 0 || partId >= Count) && kind == DamageKind.Explosion)
        {
            OnExplosionSpread(c, state, data, globalDrop, log);
            Flush(log);
            return;
        }

        if (partId < 0 || partId >= Count)
        {
            if (kind != DamageKind.Unknown || damage >= 5f) Flush(log);
            return;
        }

        // Мелкий урон от среды по части тела (по 1 HP по ногам и т.п.): не логируем и ничего не делаем
        if (kind == DamageKind.Unknown && damage < 5f) return;

        var hitData = data.GetBodyPartDataByID(partId);
        if (IsVital(partId) && hitData != null && CapVitalDrop(hitData, before.PartHp[partId]))
            log?.Append(" vitalCapped");
        float partDrop = Mathf.Max(0f, before.PartHp[partId] - (hitData?.hp ?? 0f));
        bool wasDestroyed = before.PartHp[partId] < DeadHp;
        bool vitalTouched = IsVital(partId);

        // 1) Перенос урона с уничтоженной конечности на остальные части тела
        if (wasDestroyed && TraumaConfig.OverflowEnabled.Value && globalDrop > 0f)
        {
            int alive = 0;
            for (int i = 0; i < Count; i++)
                if (i != partId && data.GetBodyPartDataByID(i)?.hp >= DeadHp) alive++;
            float share = PureLogic.ComputeOverflowShare(
                globalDrop, TraumaConfig.OverflowMultiplier.Value, Balance.LimbDamageReduce, alive);
            if (share > 0f)
            {
                for (int i = 0; i < Count; i++)
                {
                    if (i == partId) continue;
                    var d = data.GetBodyPartDataByID(i);
                    if (d == null || d.hp < DeadHp) continue;
                    float was = d.hp;
                    d.hp = Mathf.Max(0f, d.hp - share);
                    if (IsVital(i)) { CapVitalDrop(d, was); vitalTouched = true; }
                }
                log?.Append($" overflow={share * alive:0.0}/{alive}parts");
            }
        }

        // 2) Броски по реестру условий
        float maxHp = Mathf.Max(1f, hitData?.maxHP ?? 1f);
        float ratio = Mathf.Clamp01((wasDestroyed ? globalDrop : partDrop) / maxHp);
        var ctx = new ConditionContext(c, c.characterData, data, state, false);
        RollConditions(ctx, partId, kind, ratio, 1f, 1f, log);

        // 3) Голова или торс на нуле: состояния (Standard) или смерть (Hardcore)
        if (vitalTouched && CheckVitalZero(c, state, data, log, before.PartHp, partId, kind, globalDrop))
        {
            Flush(log);
            return;
        }

        log?.Append(' ').Append(DumpParts(state, data));
        Flush(log);
    }

    private static bool CapVitalDrop(CharacterBodyPartData d, float hpBefore)
    {
        if (!PureLogic.CapVitalHp(hpBefore, d.hp, d.maxHP, TraumaConfig.VitalMaxDamagePerHitPercent.Value, out float capped, DeadHp))
            return false;
        d.hp = capped;
        return true;
    }

    private static void RollConditions(ConditionContext ctx, int partId, DamageKind kind, float ratio,
        float chanceScale, float thresholdScale, StringBuilder log)
    {
        foreach (var cond in ConditionRegistry.All)
            cond.OnHitRoll(ctx, partId, kind, ratio, chanceScale, thresholdScale, log);
    }

    private static void OnExplosionSpread(HumanCharacterController c, CharacterTrauma state,
        CharacterBodyPartsData data, float globalDrop, StringBuilder log)
    {
        if (globalDrop <= 0f) return;
        float pool = globalDrop * TraumaConfig.ExplosionSpreadMultiplier.Value;
        float share = pool / Count;
        var beforeHp = new float[Count];
        var ctx = new ConditionContext(c, c.characterData, data, state, false);

        for (int i = 0; i < Count; i++)
        {
            var d = data.GetBodyPartDataByID(i);
            if (d == null) continue;
            beforeHp[i] = d.hp;
            d.hp = Mathf.Max(0f, d.hp - share);
            if (IsVital(i)) CapVitalDrop(d, beforeHp[i]);
            float ratio = Mathf.Clamp01(share / Mathf.Max(1f, d.maxHP));
            RollConditions(ctx, i, DamageKind.Explosion, ratio, TraumaConfig.ExplosionPerPartChanceScale.Value, 0.3f, log);
        }

        log?.Append($" spread={pool:0.0}/{Count}parts");
        if (CheckVitalZero(c, state, data, log, beforeHp, -1, DamageKind.Explosion, globalDrop)) return;
        log?.Append(' ').Append(DumpParts(state, data));
    }

    /// <summary>Максимальный общий HP. FullHP бывает меньше текущего HP, поэтому берём максимум.</summary>
    public static float MaxHp(HumanCharacterController c)
    {
        float m = Mathf.Max(c.maxHP, c.FullHP);
        try { var s = c.characterData?.characterStatusData; if (s != null) m = Mathf.Max(m, s.maxhp); } catch { }
        return m;
    }

    private static bool CheckVitalZero(HumanCharacterController c, CharacterTrauma state,
        CharacterBodyPartsData data, StringBuilder log, float[] beforeHp, int hitPart, DamageKind kind, float globalDrop)
    {
        var preset = Balance.Preset;
        if (preset == TraumaPreset.Soft) return false;
        bool isLocal = LocalPlayer.Is(c);

        for (int i = 0; i <= Torso; i++)
        {
            var d = data.GetBodyPartDataByID(i);
            if (d == null || d.hp >= DeadHp) continue;
            bool crossed = beforeHp != null && beforeHp[i] >= DeadHp;
            bool hitOnZero = !crossed && kind != DamageKind.Unknown && (i == hitPart || (hitPart < 0 && kind == DamageKind.Explosion));
            if (!crossed && !hitOnZero) continue;

            if (preset == TraumaPreset.Hardcore)
            {
                if (!TraumaConfig.LethalHeadTorso.Value) return false;
                log?.Append($" LETHAL({LocalPlayer.PartName(i)}=0)");
                Kill(c);
                return true;
            }

            if (crossed) VitalZeroCondition.EnterVitalState(state, i, d, log, isLocal);
            if (hitOnZero && globalDrop > 0f)
            {
                float extra = globalDrop * TraumaConfig.VitalZeroExtraDamage.Value;
                log?.Append($" vitalZeroExtra={extra:0}");
                float newHp = c.hp - extra;
                if (newHp <= 0f)
                {
                    log?.Append(" -> global HP 0");
                    Kill(c);
                    return true;
                }
                c.hp = newHp;
            }
        }
        return false;
    }

    public static bool Contused(CharacterBodyPartsData data)
    {
        if (Balance.Preset != TraumaPreset.Standard || data == null) return false;
        var d = data.GetBodyPartDataByID(Head);
        return d != null && d.hp < DeadHp;
    }

    // ---------- тик раз в кадр ----------
    public static bool IsDowned(HumanCharacterController c)
    {
        try { return CharacterAidManager.IsDowned(c); }
        catch { return false; }
    }

    public static void Tick(HumanCharacterController c, float dt)
    {
        var state = For(c);
        bool downed = IsDowned(c);
        if (downed != state.WasDowned)
        {
            state.WasDowned = downed;
            if (downed) Plugin.Logger.LogInfo("[Trauma] entered downed state");
            else OnRevived(c, state);
        }

        if (!downed && state.PainkillerLeft > 0f)
        {
            state.PainkillerLeft = Mathf.Max(0f, state.PainkillerLeft - dt);
            if (state.PainkillerWasOn && !state.Painkilled)
            {
                state.PainkillerWasOn = false;
                state.MarkDirty();
                if (LocalPlayer.Is(c) && state.BrokenLegs + state.BrokenArms > 0)
                    TraumaUi.NotifyKey("notify.painkiller.expired");
            }
        }

        var ctx = new ConditionContext(c, c.characterData, c.characterData?.bodypartsData, state, downed);
        foreach (var cond in ConditionRegistry.All)
        {
            cond.Tick(ctx, dt);
            if (IsDowned(c) || c.hp <= 0f) break;
        }
    }

    /// <summary>Подняли из «ранен»: союзник оказал помощь, поэтому голова и торс снова живы, их кровотечения остановлены.</summary>
    private static void OnRevived(HumanCharacterController c, CharacterTrauma state)
    {
        if (c.hp <= 0f) return;
        var data = c.characterData?.bodypartsData;
        if (data == null) return;
        float pct = Mathf.Clamp01(TraumaConfig.ReviveVitalPercent.Value / 100f);
        for (int i = Head; i <= Torso; i++)
        {
            var d = data.GetBodyPartDataByID(i);
            if (d != null) d.hp = Mathf.Max(d.hp, Mathf.Max(d.maxHP * pct,
                CriticalRules.StabilizationHp(d.maxHP, TraumaConfig.StabilizationPercent.Value)));
            if (state.Parts[i].HeavyBleed) HeavyBleedCondition.SetActive(state, i, d, false);
            state.SetCritical(i, false);
        }
        Plugin.Logger.LogInfo($"[Trauma] revived: head/torso restored to >= {pct:P0}, vital heavy bleeds stopped");
    }

    // ---------- лечение ----------
    public static void OnBandage(int partId)
    {
        if (partId < 0 || partId >= Count) return;
        var p = Local.Parts[partId];

        if (p.Fracture && TraumaConfig.BandageSplintsFracture.Value)
        {
            Local.SetFracture(partId, false);
            Plugin.Logger.LogInfo($"[Trauma] splint applied: {LocalPlayer.PartName(partId)}");
            TraumaUi.NotifyKey("notify.bandage.splinted", Loc.Part(partId));
        }

        if (p.HeavyBleed)
        {
            Plugin.Logger.LogInfo($"[Trauma] bandage on {LocalPlayer.PartName(partId)}: heavy bleed NOT stopped");
            TraumaUi.NotifyKey("notify.bandage.heavy_bleed_failed", Loc.Part(partId));
        }
    }

    /// <summary>Предмет со stopBleeding снимает одно сильное кровотечение, самое опасное.</summary>
    public static bool StopOneHeavyBleed(HumanCharacterController c)
    {
        var state = For(c);
        var data = c.characterData?.bodypartsData;
        int[] order = { Torso, Head, LLeg, RLeg, LArm, RArm };
        foreach (int i in order)
        {
            if (!state.Parts[i].HeavyBleed) continue;
            HeavyBleedCondition.SetActive(state, i, data?.GetBodyPartDataByID(i), false);
            Plugin.Logger.LogInfo($"[Trauma] heavy bleed stopped: {LocalPlayer.PartName(i)}");
            int left = state.HeavyBleedCount;
            if (left > 0) TraumaUi.NotifyKey("notify.bleed.stopped_remaining", Loc.Part(i), left);
            else TraumaUi.NotifyKey("notify.bleed.stopped", Loc.Part(i));
            return true;
        }
        return false;
    }

    public static void UsePainkiller(string itemName, float baseMinutes = -1f)
    {
        float rawMin = baseMinutes > 0f ? baseMinutes : TraumaConfig.PainkillerMinutes.Value;
        float sec = PureLogic.ComputePainkillerSeconds(rawMin, Balance.DebuffResist);
        float min = sec / 60f;
        Local.SetPainkiller(sec);
        Plugin.Logger.LogInfo($"[Trauma] painkiller '{itemName}' for {min:0.##} min");
        TraumaUi.NotifyKey("notify.painkiller.used", $"{min:0}");
    }

    public static bool IsPainkiller(ItemAttr attr) => attr != null && TraumaConfig.PainkillerIds.Contains(attr.itemId);

    public static bool PenaltiesSuppressed(HumanCharacterController c, CharacterTrauma state) =>
        (state != null && state.Painkilled) || Balance.AdrenalineActive(c);

    public static void HealAll(string reason)
    {
        if (Any) Plugin.Logger.LogInfo($"[Trauma] all trauma healed ({reason})");
        Local.Reset();
    }

    // ---------- вспомогательное ----------
    public static void KillPublic(HumanCharacterController c, string reason)
    {
        Plugin.Logger.LogInfo($"[Trauma] death: {reason}");
        Kill(c);
    }

    internal static void Kill(HumanCharacterController c, bool allowForceDeath = true)
    {
        if (TestMode.On)
        {
            Plugin.Logger.LogInfo("[Test] WOULD DIE (god mode: death skipped)");
            if (c.hp < 1f) c.hp = 1f;
            return;
        }
        if (InternalDamage) return;
        InternalDamage = true;
        try
        {
            var pos = c.transform.position;
            c.OnHit(c.hp + 100000f, new Vector2(pos.x, pos.y), Vector2.zero, null, 1f, false, false, false, true);
            if (allowForceDeath && TraumaConfig.LethalSkipsDowned.Value && IsDowned(c))
                c.ForceDeathFromDowned();
        }
        catch (Exception e) { Plugin.Logger.LogError($"[Trauma] kill failed: {e}"); }
        finally { InternalDamage = false; }
        if (!IsDowned(c)) For(c).Reset();
    }

    private static void Flush(StringBuilder log)
    {
        if (log != null) Plugin.Logger.LogInfo(log.ToString());
    }

    private static string DumpParts(CharacterTrauma state, CharacterBodyPartsData data)
    {
        var sb = new StringBuilder("parts=[");
        for (int i = 0; i < Count; i++)
        {
            var d = data.GetBodyPartDataByID(i);
            if (d == null) continue;
            sb.Append($"{LocalPlayer.PartName(i)}:{d.hp:0}/{d.maxHP:0}");
            if (d.isBleeding) sb.Append("*b");
            if (state.Parts[i].HeavyBleed) sb.Append("*HB");
            if (state.Parts[i].Fracture) sb.Append("*FX");
            sb.Append(' ');
        }
        return sb.Append(']').ToString();
    }

    public static string HudText()
    {
        if (!Any) return null;
        var sb = new StringBuilder();
        if (Local.Critical && Balance.Preset == TraumaPreset.Standard)
            sb.Append(Loc.Format("status.critical.hint", TraumaConfig.CriticalHpDrain.Value,
                TraumaConfig.StabilizationPercent.Value)).Append('\n');
        for (int i = 0; i < Count; i++)
        {
            if (Parts[i].HeavyBleed) sb.Append(Loc.Get("status.heavy_bleed")).Append(": ").Append(Loc.Part(i)).Append('\n');
            if (Parts[i].Fracture) sb.Append(Loc.Get("status.fracture")).Append(": ").Append(Loc.Part(i)).Append('\n');
        }
        return sb.ToString();
    }
}
