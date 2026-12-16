namespace ServiceBusConsole.UI;

/// <summary>A column per transport field the listed entities have, in their order; worked out once per list.</summary>
public sealed class PropertyColumns<T>(Func<T, IReadOnlyList<EntityProperty>> properties)
{
    private (IReadOnlyList<T>? Of, IReadOnlyList<(string Id, string Label)> Columns) _last = (null, []);

    public IReadOnlyList<(string Id, string Label)> Of(IReadOnlyList<T>? items)
    {
        if (items is null) return [];
        if (!ReferenceEquals(items, _last.Of))
            _last = (items, [.. items.SelectMany(properties).Select(p => (p.Id, p.Label)).Distinct()]);
        return _last.Columns;
    }

    /// <summary>The field's value, a status with its health icon; empty when the entity lacks it.</summary>
    public string Text(T item, string id) =>
        properties(item).FirstOrDefault(p => p.Id == id) is { } p ? p.Healthy is { } healthy ? $"{Icons.Health(healthy)} {p.Value}" : p.Value : "";
}
