namespace Dsh.Session;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>title 投影的 v1 字符串 checkpoint 读取与客户端视图（上游 <c>titleViewSchema</c>）。</summary>
public static class SessionTitleCheckpoint
{
    /// <summary>只认 version 1，值必须是 null 或非空字符串；其余形状按「这行不属于本单元」跳过。</summary>
    public static bool TryReadTitle(JsonNode? row, out string? title)
    {
        title = null;
        if (row is not JsonObject value) return false;
        if (value["ver"] is not JsonValue ver
            || ver.GetValueKind() != JsonValueKind.Number
            || !ver.TryGetValue<int>(out var version)
            || version != 1
            || !value.ContainsKey("val"))
        {
            return false;
        }

        if (value["val"] is null) return true;
        if (value["val"] is JsonValue text
            && text.GetValueKind() == JsonValueKind.String
            && text.GetValue<string>() is { Length: > 0 } titleText)
        {
            title = titleText;
            return true;
        }
        return false;
    }

    /// <summary>宿主视图就是一个字符串或 null，不带 seq/ver。</summary>
    public static JsonNode? View(string? title) =>
        title is null ? null : JsonValue.Create(title);
}
