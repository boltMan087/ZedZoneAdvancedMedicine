using System.Text;
using AdvancedMedicine.Damage;

namespace AdvancedMedicine.Trauma.Conditions;

internal readonly struct ConditionContext
{
    public readonly HumanCharacterController Character;
    public readonly CharacterData Data;
    public readonly CharacterBodyPartsData BodyParts;
    public readonly CharacterTrauma State;
    public readonly bool IsDowned;
    public bool IsLocal => Character == null ? (Data == null || TraumaUi.IsLocal(Data)) : LocalPlayer.Is(Character);

    public ConditionContext(
        HumanCharacterController character,
        CharacterData data,
        CharacterBodyPartsData bodyParts,
        CharacterTrauma state,
        bool isDowned)
    {
        Character = character;
        Data = data;
        BodyParts = bodyParts;
        State = state;
        IsDowned = isDowned;
    }
}

/// <summary>Модульное состояние персонажа (травма, маркер лечения, кровопотеря).</summary>
internal interface ICondition
{
    string Id { get; }
    void OnHitRoll(ConditionContext ctx, int partId, DamageKind kind, float damageRatio, float chanceScale, float thresholdScale, StringBuilder log);
    void Tick(ConditionContext ctx, float dt);
    void ApplyModifiers(ConditionContext ctx, ref CharacterModifiers mods);
    void AppendPanelStatus(ConditionContext ctx, int partId, StringBuilder sb);
    void AppendTooltip(ConditionContext ctx, int partId, StringBuilder sb);
}
