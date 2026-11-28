using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace AdvancedMedicine.Core;

internal static class MedicalItemCatalog
{
    internal sealed class Definition
    {
        public int Id { get; set; }
        public string Kind { get; set; }
        public int BaseItemId { get; set; }
        public int SpriteItemId { get; set; }
        public float[] Tint { get; set; }
        public int Capacity { get; set; }
        public float Rarity { get; set; }
        public bool LimbTarget { get; set; }
        public float FailChance { get; set; }
        public float PainkillerMinutes { get; set; }
        public string Platform { get; set; }
        public bool MedicalLoot { get; set; }
        public Ingredient[] Recipe { get; set; }
        public string NameRu { get; set; }
        public string NameEn { get; set; }
        public string DescRu { get; set; }
        public string DescEn { get; set; }
    }

    internal sealed class Ingredient
    {
        public int Id { get; set; }
        public float Count { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    internal static IEnumerable<Definition> Load(string embedded, string overrides,
        Func<Definition, bool> validGameValues, Action<string> warn)
    {
        var baseRows = ReadRows(embedded, "Embedded", warn);
        var overrideRows = ReadRows(overrides, "Override", warn);
        var ids = baseRows.Keys.Concat(overrideRows.Keys).Distinct();
        foreach (int id in ids)
        {
            baseRows.TryGetValue(id, out var baseRow);
            if (overrideRows.TryGetValue(id, out var overrideRow))
            {
                var merged = baseRow != null ? new Dictionary<string, JsonElement>(baseRow, StringComparer.OrdinalIgnoreCase) :
                    new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var (name, value) in overrideRow) merged[name] = value;
                var definition = ReadDefinition(merged, validGameValues);
                if (definition != null)
                {
                    yield return definition;
                    continue;
                }
                warn($"Override item {id} has invalid values.");
            }

            if (baseRow == null) continue;
            var fallback = ReadDefinition(baseRow, validGameValues);
            if (fallback != null) yield return fallback;
            else warn($"Embedded item {id} has invalid values.");
        }
    }

    private static Dictionary<int, Dictionary<string, JsonElement>> ReadRows(string json, string source, Action<string> warn)
    {
        var rows = new Dictionary<int, Dictionary<string, JsonElement>>();
        if (string.IsNullOrWhiteSpace(json)) return rows;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                warn($"{source} item data must contain a JSON array.");
                return rows;
            }
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                var properties = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                if (row.ValueKind == JsonValueKind.Object)
                    foreach (var property in row.EnumerateObject()) properties[property.Name] = property.Value.Clone();
                if (!properties.TryGetValue("Id", out var token) || token.ValueKind != JsonValueKind.Number ||
                    !token.TryGetInt32(out int id) || id <= 0)
                    warn($"{source} item entry has no valid ID.");
                else if (!rows.TryAdd(id, properties))
                    warn($"{source} item {id} is duplicated.");
            }
        }
        catch (JsonException e) { warn($"{source} item data: {e.Message}"); }
        return rows;
    }

    private static Definition ReadDefinition(Dictionary<string, JsonElement> row, Func<Definition, bool> validGameValues)
    {
        try
        {
            var item = JsonSerializer.SerializeToElement(row).Deserialize<Definition>(Options);
            if (item == null || string.IsNullOrWhiteSpace(item.Kind) || item.Capacity < 0 || item.SpriteItemId < 0 ||
                !float.IsFinite(item.PainkillerMinutes) || item.PainkillerMinutes < 0f ||
                !UnitValue(item.Rarity) || !UnitValue(item.FailChance) ||
                (item.Tint != null && (item.Tint.Length < 3 || item.Tint.Any(value => !UnitValue(value)))) ||
                (item.Recipe != null && item.Recipe.Any(ingredient => ingredient == null || ingredient.Id <= 0 ||
                    !float.IsFinite(ingredient.Count) || ingredient.Count <= 0f)) ||
                !validGameValues(item))
                return null;
            return item;
        }
        catch (JsonException) { return null; }
    }

    private static bool UnitValue(float value) => float.IsFinite(value) && value >= 0f && value <= 1f;
}
