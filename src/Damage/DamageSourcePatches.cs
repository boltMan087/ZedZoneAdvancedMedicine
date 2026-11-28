using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ZedZone.Net;
using State = System.ValueTuple<AdvancedMedicine.Damage.DamageKind, int>;

namespace AdvancedMedicine.Damage;

// Каждый класс патчится отдельно (см. Plugin.PatchAllSafe): если метод
// переименуют в обновлении, отвалится только он, а не весь мод.

internal static class Src
{
    /// <summary>Человек бьёт оружием или кулаком, зомби и звери кусают или царапают.</summary>
    public static DamageKind MeleeKindOf(BasicCharacterController attacker)
    {
        if (attacker == null) return DamageKind.Melee;
        if (attacker.TryCast<ZombieController>() != null) return DamageKind.Bite;
        if (attacker.TryCast<HumanCharacterController>() != null) return DamageKind.Melee;
        return DamageKind.Bite; // животные, мутанты, ящеры и т.п.
    }
}

[HarmonyPatch(typeof(BasicBullet), "HitCharacter")]
internal static class Src_Bullet
{
    static void Prefix(out State __state) => __state = DamageContext.Push(DamageKind.Gunshot);
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}

[HarmonyPatch(typeof(BasicCharacterController), nameof(BasicCharacterController.OnMeleeWeaponHit))]
internal static class Src_MeleeWeaponHit
{
    static void Prefix(BasicCharacterController __instance, out State __state) =>
        __state = DamageContext.Push(Src.MeleeKindOf(__instance));
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}

[HarmonyPatch(typeof(BasicCharacterController), nameof(BasicCharacterController.ShadowMeleeAttackExecute))]
internal static class Src_ShadowMelee
{
    static void Prefix(BasicCharacterController __instance, out State __state) =>
        __state = DamageContext.Push(Src.MeleeKindOf(__instance));
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}

[HarmonyPatch(typeof(CreatureMeleeDamage), nameof(CreatureMeleeDamage.DealCharacterDamage))]
internal static class Src_CreatureDeal
{
    static void Prefix(BasicCharacterController a, out State __state) =>
        __state = DamageContext.Push(Src.MeleeKindOf(a));
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}

[HarmonyPatch(typeof(CreatureMeleeDamage), nameof(CreatureMeleeDamage.TryDamageCharacterCollider))]
internal static class Src_CreatureCollider
{
    static void Prefix(BasicCharacterController a, out State __state) =>
        __state = DamageContext.Push(Src.MeleeKindOf(a));
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}

[HarmonyPatch(typeof(HordeZombieController), nameof(HordeZombieController.ExecuteMeleeHit))]
internal static class Src_HordeMelee
{
    static void Prefix(out State __state) => __state = DamageContext.Push(DamageKind.Bite);
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}

[HarmonyPatch(typeof(ZombieController), "ExecuteDashContactDamage")]
internal static class Src_ZombieDashContact
{
    static void Prefix(out State __state) => __state = DamageContext.Push(DamageKind.Melee);
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}

[HarmonyPatch(typeof(ZombieController), "ExecuteDashFinishDamage")]
internal static class Src_ZombieDashFinish
{
    static void Prefix(out State __state) => __state = DamageContext.Push(DamageKind.Melee);
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}

[HarmonyPatch(typeof(BasicGrenade), "ApplyDirectHit")]
internal static class Src_GrenadeDirect
{
    static void Prefix(out State __state) => __state = DamageContext.Push(DamageKind.Melee);
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}

/// <summary>Урон взрыва наносится в корутине ExplodeDamage, поэтому патчим её MoveNext.</summary>
[HarmonyPatch]
internal static class Src_Explosion
{
    static MethodBase TargetMethod()
    {
        var t = typeof(BasicExplosion)
            .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(x => x.Name.Contains("ExplodeDamage"));
        return t == null ? null : AccessTools.Method(t, "MoveNext");
    }
    static bool Prepare() => TargetMethod() != null;
    static void Prefix(out State __state) => __state = DamageContext.Push(DamageKind.Explosion);
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}

[HarmonyPatch(typeof(HumanCharacterController), "OnStandLanded")]
internal static class Src_Fall
{
    static void Prefix(float fallHeight, float impactVelocity, HumanCharacterController __instance, out State __state)
    {
        __state = DamageContext.Push(DamageKind.Fall);
        if (Plugin.DebugLog.Value && LocalPlayer.Is(__instance))
            Plugin.Logger.LogInfo($"[Fall] height={fallHeight:0.00} velocity={impactVelocity:0.00}");
    }
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}

// ---------- Кооп: передача типа урона от хоста клиенту ----------

/// <summary>На хосте: перед пересылкой попадания вшиваем тип в число урона.</summary>
[HarmonyPatch(typeof(NetCombatSync), nameof(NetCombatSync.InterceptOnHit))]
internal static class Net_EncodeKind
{
    static void Prefix(ref float damage)
    {
        try { damage = DamageContext.Encode(damage, DamageContext.Current); }
        catch (Exception e) { Plugin.Logger.LogError($"[Net] encode {e}"); }
    }
}

/// <summary>На клиенте: достаём тип из пришедшего MsgDamageEvent.</summary>
[HarmonyPatch(typeof(NetCombatSync), "OnClientReceiveDamageEvent")]
internal static class Net_DecodeKind
{
    static void Prefix(MsgDamageEvent msg, out State __state)
    {
        var kind = DamageKind.Unknown;
        try { if (msg != null) DamageContext.TryDecode(msg.damage, out kind); }
        catch (Exception e) { Plugin.Logger.LogError($"[Net] decode {e}"); }
        __state = DamageContext.Push(kind);
    }
    static void Finalizer(State __state) => DamageContext.Restore(__state);
}
