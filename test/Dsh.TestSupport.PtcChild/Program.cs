using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

using Dsh.Tools;

// 真进程 PTC 子进程夹具（§1138）：跑产品自己的继承控制通道与 wire 编解码，
// 与宿主完成 ready→boot→log/call→done 握手。参数均为 --key value；重复键取最后一次。
var options = new Dictionary<string, string>(StringComparer.Ordinal);
for (var i = 0; i < args.Length;)
{
    if (!args[i].StartsWith("--", StringComparison.Ordinal))
    {
        i++;
        continue;
    }
    var key = args[i][2..];
    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
    {
        options[key] = args[i + 1];
        i += 2;
    }
    else
    {
        options[key] = "1";
        i++;
    }
}

string? Get(string key) => options.TryGetValue(key, out var value) ? value : null;
var outbound = Get("stdout");
var errput = Get("stderr");
var exitCode = int.TryParse(Get("exit"), out var code) ? code : 0;

if (outbound is not null)
{
    Console.Out.Write(outbound);
    Console.Out.Flush();
}
void WriteStderr()
{
    if (errput is null) return;
    Console.Error.Write(errput);
    Console.Error.Flush();
}

if (Get("stderr-now") == "1") WriteStderr();

if (Get("skip-open") == "1")
{
    return exitCode;
}

using var control = PtcOsControlChannel.OpenInherited();
var toParent = control.ToParent;
var fromParent = control.FromParent;

void SendJson(string json)
{
    var body = Encoding.UTF8.GetBytes(json);
    var frame = new byte[4 + body.Length];
    BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(0, 4), (uint)body.Length);
    body.CopyTo(frame, 4);
    toParent.Write(frame);
    toParent.Flush();
}

void SendObject(Dictionary<string, string> entries)
{
    var parts = entries.Select(pair => $"{JsonValue(pair.Key)}:{pair.Value}");
    SendJson("{" + string.Join(",", parts) + "}");
}

static string JsonValue(string text) => System.Text.Json.JsonSerializer.Serialize(text);

string Wire(PtcJsonValue value)
{
    var tokens = PtcJsonWireCodec.Encode(value);
    return "[" + string.Join(",", tokens.Select(token => Encoding.UTF8.GetString(PtcJsonValueBytes.Serialize(token)))) + "]";
}

JsonNode? ReadFrame()
{
    var header = new byte[4];
    var read = 0;
    while (read < 4)
    {
        var n = fromParent.Read(header, read, 4 - read);
        if (n == 0) return null;
        read += n;
    }
    var length = (int)BinaryPrimitives.ReadUInt32BigEndian(header);
    var body = new byte[length];
    read = 0;
    while (read < length)
    {
        var n = fromParent.Read(body, read, length - read);
        if (n == 0) return null;
        read += n;
    }
    return JsonNode.Parse(Encoding.UTF8.GetString(body));
}

string FrameType(JsonNode? node) =>
    node is JsonObject obj && obj["type"] is JsonValue value && value.TryGetValue<string>(out var kind)
        ? kind
        : string.Empty;

if (Get("exit-before-ready") == "1")
{
    if (int.TryParse(Get("hold-ms"), out var holdEarly) && holdEarly > 0)
    {
        Thread.Sleep(holdEarly);
    }
    WriteStderr();
    return exitCode;
}

if (Get("bad-utf8") == "1")
{
    var bad = new byte[] { 0, 0, 0, 1, 0xff };
    toParent.Write(bad);
    toParent.Flush();
    return exitCode;
}

if (Get("no-ready") != "1")
{
    SendObject(new Dictionary<string, string>(StringComparer.Ordinal) { ["type"] = JsonValue("ready") });
}

while (ReadFrame() is { } frame)
{
    if (FrameType(frame) == "boot") break;
}

if (Get("env-keys") is { Length: > 0 } envKeys)
{
    foreach (var key in envKeys.Split(',', StringSplitOptions.RemoveEmptyEntries))
    {
        var value = Environment.GetEnvironmentVariable(key) ?? "absent";
        SendObject(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = JsonValue("log"),
            ["text"] = JsonValue($"env:{key}={value}"),
        });
    }
}

foreach (var log in options.Where(pair => pair.Key.StartsWith("log", StringComparison.Ordinal))
             .OrderBy(pair => pair.Key, StringComparer.Ordinal))
{
    SendObject(new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["type"] = JsonValue("log"),
        ["text"] = JsonValue(log.Value),
    });
}

if (Get("call-id") is { Length: > 0 } callId)
{
    SendObject(new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["type"] = JsonValue("call"),
        ["id"] = callId,
        ["global"] = JsonValue(Get("call-global") ?? "tools"),
        ["name"] = JsonValue(Get("call-name") ?? "test"),
        ["args"] = Wire(new PtcJsonString(Get("call-arg") ?? "")),
    });
    while (ReadFrame() is { } reply)
    {
        if (FrameType(reply) != "reply") continue;
        SendObject(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type"] = JsonValue("log"),
            ["text"] = JsonValue("reply:" + reply.ToJsonString()),
        });
        break;
    }
}

if (Get("no-done") == "1")
{
    WriteStderr();
    if (int.TryParse(Get("hold-ms"), out var holdBefore) && holdBefore > 0)
    {
        Thread.Sleep(holdBefore);
    }
    return exitCode;
}

WriteStderr();
if (Get("error-kind") is { Length: > 0 } kind)
{
    SendObject(new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["type"] = JsonValue("done"),
        ["error"] = "{" +
            $"\"kind\":{JsonValue(kind)}," +
            $"\"message\":{JsonValue(Get("error-message") ?? kind)}" + "}",
    });
}
else
{
    SendObject(new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["type"] = JsonValue("done"),
        ["value"] = Wire(new PtcJsonString(Get("value") ?? "ok")),
    });
}

if (int.TryParse(Get("hold-ms"), out var hold) && hold > 0)
{
    Thread.Sleep(hold);
}

return exitCode;
