using System;
using UnityEngine;
using AdvancedMedicine.Core;

namespace AdvancedMedicine.Damage;

/// <summary>
/// "Кто сейчас наносит урон". Патчи на источниках урона (пуля, удар, взрыв)
/// выставляют тип на время своего вызова, а OnHit его читает.
/// Unity работает в одном потоке, поэтому хватает статического поля.
/// Значение старше текущего кадра считается протухшим.
/// </summary>
internal static class DamageContext
{
    private static DamageKind _kind;
    private static int _frame = -1;

    public static DamageKind Current =>
        _frame == Time.frameCount ? _kind : DamageKind.Unknown;

    /// <summary>Выставить тип; вернуть предыдущее состояние для Restore.</summary>
    public static (DamageKind, int) Push(DamageKind kind)
    {
        var prev = (_kind, _frame);
        _kind = kind;
        _frame = Time.frameCount;
        return prev;
    }

    public static void Restore((DamageKind kind, int frame) prev)
    {
        _kind = prev.kind;
        _frame = prev.frame;
    }

    // ---------- Передача типа по сети ----------
    // Хост шлёт жертве MsgDamageEvent без типа урона. Тип прячем в 8 младших
    // битах мантиссы float damage: старшая тетрада — маркер 0xA, младшая — тип.
    // Урон меняется не больше чем на 2^-15 от величины, ванильные клиенты
    // этого не заметят. Unknown также помечается (0xA0), чтобы исходный float
    // случайно не распознался как известный тип. Всем участникам нужен мод.
    public static float Encode(float damage, DamageKind kind) =>
        PureLogic.EncodeDamageKind(damage, (int)kind, (int)DamageKind.Fall);

    public static bool TryDecode(float damage, out DamageKind kind)
    {
        bool ok = PureLogic.TryDecodeDamageKind(damage, (int)DamageKind.Fall, out int k);
        kind = ok ? (DamageKind)k : DamageKind.Unknown;
        return ok;
    }
}
