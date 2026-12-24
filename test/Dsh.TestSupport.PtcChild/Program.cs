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

if (Get("persistent") == "1")
{
    // 持久 REPL 夹具（§1142）：发一次 ready，循环收 {type:'run', id, cwd, data} 并以
    // {id, payload} 信封回帧；state 跨求值保留，验证同一内核进程的持久性。
    var state = new Dictionary<string, string>(StringComparer.Ordinal);
    long nextCall = 1;
    var lastReply = "no-reply";
    var idleWritten = false;

    void SendEnvelope(long id, string payloadJson)
    {
        SendJson($"{{\"id\":{id},\"payload\":{payloadJson}}}");
    }

    if (Get("no-ready") != "1")
    {
        SendJson("{\"type\":\"ready\"}");
    }

    while (ReadFrame() is { } frame)
    {
        if (FrameType(frame) != "run")
        {
            continue;
        }

        var runId = frame["id"]!.GetValue<long>();
        var program = frame["data"]!["code"]!.GetValue<string>();
        var doneSent = false;
        var result = "ok";
        string? errorKind = null;
        string? errorMessage = null;
        int? lateExit = null;
        var lateExitMs = 0;

        foreach (var part in program.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = part.IndexOf(':');
            var verb = colon < 0 ? part : part[..colon];
            var arg = colon < 0 ? string.Empty : part[(colon + 1)..];
            switch (verb)
            {
                case "log":
                    SendEnvelope(runId, $"{{\"type\":\"log\",\"text\":{JsonValue(arg)}}}");
                    break;
                case "set":
                {
                    var eq = arg.IndexOf('=');
                    state[arg[..eq]] = arg[(eq + 1)..];
                    break;
                }
                case "get":
                    result = state.TryGetValue(arg, out var found) ? found : "absent";
                    break;
                case "value":
                    result = arg;
                    break;
                case "error":
                {
                    var second = arg.IndexOf(':');
                    errorKind = second < 0 ? arg : arg[..second];
                    errorMessage = second < 0 ? arg : arg[(second + 1)..];
                    break;
                }
                case "call":
                {
                    var pieces = arg.Split(':', 3);
                    var global = pieces[0];
                    var name = pieces[1];
                    var callArg = pieces.Length > 2 ? pieces[2] : string.Empty;
                    SendEnvelope(runId,
                        $"{{\"type\":\"call\",\"id\":{nextCall},\"global\":{JsonValue(global)},\"name\":{JsonValue(name)},\"args\":{Wire(new PtcJsonString(callArg))}}}");
                    nextCall++;
                    while (ReadFrame() is { } replyFrame)
                    {
                        if (FrameType(replyFrame) != "reply")
                        {
                            continue;
                        }

                        lastReply = replyFrame.ToJsonString();
                        break;
                    }

                    result = lastReply;
                    break;
                }
                case "raw":
                    Console.Out.Write(arg);
                    Console.Out.Flush();
                    break;
                case "rawe":
                    Console.Error.Write(arg);
                    Console.Error.Flush();
                    break;
                case "sleep":
                    Thread.Sleep(int.Parse(arg));
                    break;
                case "late-exit":
                {
                    var pieces = arg.Split(':', 2);
                    lateExit = int.Parse(pieces[0]);
                    lateExitMs = pieces.Length > 1 ? int.Parse(pieces[1]) : 0;
                    break;
                }
                case "exit":
                    Console.Out.Flush();
                    return int.Parse(arg);
                case "overflow":
                    SendEnvelope(runId, "{\"type\":\"output-limit\"}");
                    doneSent = true;
                    break;
                case "badframe":
                    SendEnvelope(runId + 99, "{\"type\":\"log\",\"text\":\"stray\"}");
                    break;
                case "nodone":
                    doneSent = true;
                    break;
            }

            if (doneSent)
            {
                break;
            }
        }

        if (!doneSent)
        {
            if (errorKind is not null)
            {
                SendEnvelope(runId,
                    $"{{\"type\":\"done\",\"error\":{{\"kind\":{JsonValue(errorKind)},\"message\":{JsonValue(errorMessage ?? errorKind)}}}}}");
            }
            else
            {
                SendEnvelope(runId, $"{{\"type\":\"done\",\"value\":{Wire(new PtcJsonString(result))}}}");
            }

            if (!idleWritten && Get("idle-write") is { Length: > 0 } idle)
            {
                idleWritten = true;
                Thread.Sleep(int.Parse(Get("idle-delay") ?? "180"));
                Console.Out.Write(idle);
                Console.Out.Flush();
            }
        }

        if (lateExit is { } exitWith)
        {
            if (lateExitMs > 0)
            {
                Thread.Sleep(lateExitMs);
            }

            Console.Out.Flush();
            WriteStderr();
            return exitWith;
        }
    }

    return exitCode;
}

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
