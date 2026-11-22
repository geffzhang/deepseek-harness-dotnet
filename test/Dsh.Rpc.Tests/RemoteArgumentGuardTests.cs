namespace Dsh.Rpc.Tests;

using System.Text.Json;

/// <summary>
/// 参数准入判据（准入流水第 4–5 步：<c>assertExactArguments</c> 与 <c>validateArguments</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判据的核心是"三档缺席规则"</b>——它是上游 <c>acceptsMissing</c> 那段逻辑里
/// 唯一不好推的地方，也是最容易抄错的地方。
/// </para>
/// </remarks>
public sealed class RemoteArgumentGuardTests
{
    private const string Endpoint = "llm/discoverModels";

    /// <summary>把一组键值对做成线上 args。</summary>
    private static Dictionary<string, JsonElement> Args(params (string Key, string Json)[] entries)
    {
        var args = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (key, json) in entries)
        {
            args[key] = JsonDocument.Parse(json).RootElement.Clone();
        }

        return args;
    }

    private static RemoteParameterDescriptor Json(string wire, bool acceptsUndefined = false) => new()
    {
        Name = wire,
        AcceptsUndefined = acceptsUndefined,
    };

    private static RemoteParameterDescriptor Lookup(string wire) => new()
    {
        Name = wire,
        Source = RemoteParameterSource.Lookup,
    };

    private static RemoteMethodDescriptor Descriptor(params RemoteParameterDescriptor[] parameters) => new()
    {
        Service = "llm",
        Method = "discoverModels",
        Parameters = parameters,
    };

    [Fact]
    public void AcceptsAnExactMatch()
    {
        var descriptor = Descriptor(Json("settingsNs"), Json("request"));

        // 不抛就是通过——这一条是"守卫不会乱报"的正对照。
        RemoteArgumentGuard.AssertExactArguments(
            Args(("settingsNs", "\"ns\""), ("request", "{\"a\":1}")), descriptor, Endpoint);
    }

    [Fact]
    public void RejectsAnExtraField()
    {
        // ⚠️ "多一个字段"必须拒——否则一个拼错名字的参数会被静默接受，
        //    而调用方以为它生效了。
        var descriptor = Descriptor(Json("settingsNs"));

        var error = Assert.Throws<RemoteArgumentsException>(() =>
            RemoteArgumentGuard.AssertExactArguments(
                Args(("settingsNs", "\"ns\""), ("extra", "1")), descriptor, Endpoint));

        Assert.Contains("unexpected \"extra\"", error.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("missing", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAMissingRequiredJsonField()
    {
        var descriptor = Descriptor(Json("settingsNs"), Json("request"));

        var error = Assert.Throws<RemoteArgumentsException>(() =>
            RemoteArgumentGuard.AssertExactArguments(Args(("settingsNs", "\"ns\"")), descriptor, Endpoint));

        Assert.Contains("missing \"request\"", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void AllowsAMissingFieldDeclaredAcceptsUndefined()
    {
        // 档 1：显式声明可缺。
        var descriptor = Descriptor(Json("settingsNs"), Json("note", acceptsUndefined: true));

        RemoteArgumentGuard.AssertExactArguments(Args(("settingsNs", "\"ns\"")), descriptor, Endpoint);
    }

    [Fact]
    public void NeverAllowsAMissingLookupId()
    {
        // ⚠️ 档 3：lookup id **永不可缺**——缺了就没有东西可查，不是"用默认值"。
        //    这条最容易抄错：把 lookup 参数也当"可缺的 JSON"放过去。
        var descriptor = Descriptor(Json("settingsNs"), Lookup("session"));

        var error = Assert.Throws<RemoteArgumentsException>(() =>
            RemoteArgumentGuard.AssertExactArguments(Args(("settingsNs", "\"ns\"")), descriptor, Endpoint));

        Assert.Contains("missing \"session\"", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void AllowsAMissingLookupIdWhenItIsAlsoDeclaredAcceptsUndefined()
    {
        // 边界：即使标了 AcceptsUndefined，lookup 也仍然必填——两个属性不是叠加关系，
        // lookup 的规则优先。上游 acceptsMissing 的过滤器只收 source === 'json'。
        var descriptor = Descriptor(new RemoteParameterDescriptor
        {
            Name = "session",
            Source = RemoteParameterSource.Lookup,
            AcceptsUndefined = true,
        });

        Assert.Throws<RemoteArgumentsException>(() =>
            RemoteArgumentGuard.AssertExactArguments(Args(), descriptor, Endpoint));
    }

    [Fact]
    public void ReportsBothProblemsInOneMessage()
    {
        // 上游把两类问题拼在一条消息里（`clauses.join('; ')`），而不是先报一个。
        var descriptor = Descriptor(Json("settingsNs"));

        var error = Assert.Throws<RemoteArgumentsException>(() =>
            RemoteArgumentGuard.AssertExactArguments(Args(("other", "1")), descriptor, Endpoint));

        Assert.Contains("missing \"settingsNs\"", error.Problem, StringComparison.Ordinal);
        Assert.Contains("unexpected \"other\"", error.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidatesInDescriptorOrderNotArgumentOrder()
    {
        // ⚠️ 返回顺序按 **descriptor** 的参数顺序，不按调用方给的键顺序——
        //    参数最终要塞进方法的参数列表，顺序错位就等于类型串台。
        var descriptor = Descriptor(Json("first"), Json("second"), Json("third"));

        var validated = RemoteArgumentGuard.ValidateArguments(
            Args(("third", "3"), ("first", "1"), ("second", "2")), descriptor, Endpoint);

        Assert.Equal(["first", "second", "third"], validated.Select(entry => entry.Wire));
    }

    [Fact]
    public void OmitsAbsentParametersFromTheValidatedList()
    {
        var descriptor = Descriptor(Json("present"), Json("absent", acceptsUndefined: true));

        var validated = RemoteArgumentGuard.ValidateArguments(Args(("present", "1")), descriptor, Endpoint);

        Assert.Equal(["present"], validated.Select(entry => entry.Wire));
    }

    [Fact]
    public void SkipsLookupParametersWhenValidatingValues()
    {
        // ⚠️ lookup 的值由查找器解析，不来自线上 JSON——塞进 JSON 校验会得出
        //    "lookup id 必须是 JSON-safe"这种无意义结论。
        var descriptor = Descriptor(Json("settingsNs"), Lookup("session"));

        var validated = RemoteArgumentGuard.ValidateArguments(
            Args(("settingsNs", "\"ns\""), ("session", "\"abc\"")), descriptor, Endpoint);

        Assert.Equal(["settingsNs"], validated.Select(entry => entry.Wire));
    }

    [Fact]
    public void KeepsJsonValuesUntouched()
    {
        // 不反序列化成具体类型——上游 src-json 那条路只检查"是不是无损 JSON"。
        var descriptor = Descriptor(Json("payload"));

        var validated = RemoteArgumentGuard.ValidateArguments(
            Args(("payload", "{\"nested\":[1,2,{\"deep\":true}],\"s\":\"x\"}")), descriptor, Endpoint);

        var payload = Assert.Single(validated).Value;
        Assert.Equal(JsonValueKind.Object, payload.ValueKind);
        Assert.Equal(1, payload.GetProperty("nested")[0].GetInt32());
        Assert.True(payload.GetProperty("nested")[2].GetProperty("deep").GetBoolean());
    }

    [Fact]
    public void RejectsAnUndefinedJsonValue()
    {
        // JsonElement 不会出现 NaN/循环引用/稀疏数组（JSON 文本里写不出来），
        // 唯一能出现的"非 JSON"是 Undefined 这个占位符。
        var descriptor = Descriptor(Json("payload"));
        var args = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["payload"] = default,
        };

        var error = Assert.Throws<RemoteArgumentsException>(() =>
            RemoteArgumentGuard.ValidateArguments(args, descriptor, Endpoint));

        Assert.Contains("undefined has no JSON representation", error.Problem, StringComparison.Ordinal);
    }
}
