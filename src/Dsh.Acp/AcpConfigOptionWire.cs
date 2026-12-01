namespace Dsh.Acp;

using System.Text.Json.Nodes;

/// <summary>把 <see cref="AcpConfigOption"/> 投影成上游 ACP 的 wire 形状。</summary>
/// <remarks>
/// 只钉 <c>id/name/category/type/currentValue/options</c> 与可选 description；
/// 不造 <c>_meta</c>，也不把 host 私有的元数据带上线。
/// </remarks>
public static class AcpConfigOptionWire
{
    /// <summary>把一组标准选项序列化成 <c>configOptions</c> 数组。</summary>
    public static JsonArray ToJsonArray(IEnumerable<AcpConfigOption> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new JsonArray(options.Select(ToJsonObject).Cast<JsonNode?>().ToArray());
    }

    private static JsonObject ToJsonObject(AcpConfigOption option)
    {
        var wire = new JsonObject
        {
            ["id"] = option.Id,
            ["name"] = option.Name,
            ["category"] = option.Category,
            ["type"] = option.Type,
            ["currentValue"] = option.CurrentValue,
        };

        wire["options"] = option switch
        {
            AcpModelConfigOption model => new JsonArray(model.Groups.Select(group =>
                (JsonNode?)new JsonObject
                {
                    ["group"] = group.Group,
                    ["name"] = group.Name,
                    ["options"] = Values(group.Options),
                }).ToArray()),
            AcpReasoningConfigOption reasoning => Values(reasoning.Values),
            _ => throw new ArgumentOutOfRangeException(
                nameof(option), option.GetType().FullName, "unknown ACP config option shape"),
        };

        return wire;
    }

    private static JsonArray Values(IEnumerable<AcpConfigOptionValue> values) =>
        new(values.Select(value =>
        {
            var node = new JsonObject
            {
                ["value"] = value.Value,
                ["name"] = value.Name,
            };
            if (value.Description is not null) node["description"] = value.Description;
            return (JsonNode?)node;
        }).ToArray());
}
