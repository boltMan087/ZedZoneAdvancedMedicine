using System.Collections.Generic;

namespace AdvancedMedicine.Trauma.Conditions;

internal static class ConditionRegistry
{
    public static readonly List<ICondition> All = new()
    {
        new VitalZeroCondition(),
        new HeavyBleedCondition(),
        new FractureCondition(),
        new TreatedMarkersCondition(),
        new BloodLossCondition(),
    };

    public static void Register(ICondition condition)
    {
        if (condition != null) All.Add(condition);
    }
}
