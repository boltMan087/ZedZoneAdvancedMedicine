namespace AdvancedMedicine.Damage;

/// <summary>Тип урона. Значения передаются по сети, поэтому не переставлять (0..14).</summary>
public enum DamageKind : byte
{
    Unknown = 0,
    Gunshot = 1,   // пуля (BasicBullet)
    Bite = 2,      // зомби или существо в ближнем бою: укусы и царапины
    Melee = 3,     // оружие ближнего боя или кулаки человека
    Explosion = 4, // взрыв
    Fall = 5,      // падение с высоты
}
