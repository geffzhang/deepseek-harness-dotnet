namespace Dsh.Tools.Tests;

/// <summary>
/// 子进程侧绑定命名空间与宿主回复路由（上游
/// <c>ptc-runtime-node/tests/bootstrap.spec.ts</c> 的 <c>makeNamespaces</c>／
/// <c>wireReplies</c>／<c>makeBindingErrorClasses</c> 判据面）。
/// </summary>
public sealed class PtcProgramBindingsTests
{
    private sealed class FakePort : IPtcProgramPort
    {
        public List<PtcJsonValue> Sent { get; } = [];

        public Func<PtcJsonValue, PtcJsonValue?>? Respond { get; set; }

        public event Action<PtcJsonValue>? Message;

        public void PostMessage(PtcJsonValue message)
        {
            var reply = Respond?.Invoke(message);
            Sent.Add(message);
            if (reply is not null) Deliver(reply);
        }

        public void Deliver(PtcJsonValue reply) => Message?.Invoke(reply);

        public List<PtcJsonValue> Calls => Sent.Where(IsCall).ToList();

        public PtcJsonObject Call(long id) => Calls.Single(frame =>
            frame is PtcJsonObject obj &&
            obj.Entries.TryGetValue("id", out var found) &&
            found is PtcJsonNumber { Value: var number } && number == id) is PtcJsonObject result
            ? result
            : throw new InvalidOperationException($"call {id} not found");

        private static bool IsCall(PtcJsonValue frame) =>
            frame is PtcJsonObject obj &&
            obj.Entries.TryGetValue("type", out var kind) &&
            kind is PtcJsonString { Value: "call" };
    }

    private static PtcJsonObject Frame(params (string Key, PtcJsonValue Value)[] entries)
    {
        var map = new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) map[key] = value;
        return new PtcJsonObject(map);
    }

    private static PtcJsonObject Reply(long id, bool ok, PtcJsonValue? value = null, string? message = null) =>
        ok
            ? Frame(("type", new PtcJsonString("reply")), ("id", new PtcJsonNumber(id)),
                ("ok", new PtcJsonBool(true)), ("value", value!))
            : Frame(("type", new PtcJsonString("reply")), ("id", new PtcJsonNumber(id)),
                ("ok", new PtcJsonBool(false)), ("message", new PtcJsonString(message!)));

    private static PtcJsonArray Wire(PtcJsonValue value) => new(PtcJsonWireCodec.Encode(value).ToArray());

    private static PtcNamespaceDeclaration Tools(params string[] names) =>
        new("tools", names, new PtcBindingErrorDescriptor("ToolCallError", "toolName"));

    private static async Task<PtcBindingCallException> RejectionOf(Task<PtcJsonValue> task) =>
        Assert.IsType<PtcBindingCallException>(await Assert.ThrowsAsync<PtcBindingCallException>(() => task));

    [Fact]
    public async Task T2711RejectsMalformedSuccessReplyInsteadOfResolvingLossyBindingValue()
    {
        var port = new FakePort();
        var pending = new Dictionary<long, PtcPendingCall>();
        PtcProgramBindings.WireReplies(port, pending);
        var completion = new TaskCompletionSource<PtcJsonValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[1] = new PtcPendingCall(value => completion.TrySetResult(value), message =>
            completion.TrySetException(new PtcBindingCallException("ToolCallError", "toolName", "x", message)));

        port.Deliver(Reply(1, true, new PtcJsonArray([new PtcJsonUndefined()])));

        var error = await RejectionOf(completion.Task);
        Assert.Equal("binding resolution must be lossless JSON", error.Message);
        Assert.Equal("ToolCallError", error.Name);
        Assert.Equal("toolName", error.MemberNameProperty);
        Assert.Equal("x", error.MemberName);
        Assert.Empty(pending);
    }

    [Fact]
    public async Task T2712ExposesPrototypeCollidingNamesAsOrdinaryOwnMembers()
    {
        var port = new FakePort();
        port.Respond = message => message is PtcJsonObject obj &&
            obj.Entries.TryGetValue("type", out var kind) &&
            kind is PtcJsonString { Value: "call" } &&
            obj.Entries.TryGetValue("id", out var idValue) &&
            idValue is PtcJsonNumber { Value: var id } &&
            obj.Entries.TryGetValue("name", out var nameValue) &&
            nameValue is PtcJsonString name
                ? Reply((long)id, true, Wire(new PtcJsonString($"{name.Value}-ok")))
                : null;
        var pending = new Dictionary<long, PtcPendingCall>();
        PtcProgramBindings.WireReplies(port, pending);
        var namespaces = PtcProgramBindings.MakeNamespaces(
            [Tools("__proto__", "constructor", "toString")], port, pending);

        Assert.True(namespaces.ContainsKey("tools"));
        var tools = namespaces["tools"];
        Assert.Equal(3, tools.Count);
        foreach (var name in new[] { "__proto__", "constructor", "toString" })
        {
            Assert.True(tools.ContainsKey(name));
            var result = await tools[name](new PtcJsonObject(new Dictionary<string, PtcJsonValue>()));
            Assert.Equal(new PtcJsonString($"{name}-ok"), result);
        }

        Assert.Empty(pending);
    }

    [Fact]
    public async Task T2713RejectsPostMessageCloneFailureWithoutLeakingPendingEntry()
    {
        var port = new FakePort();
        var calls = 0;
        port.Respond = _ =>
        {
            calls += 1;
            if (calls == 1) throw new InvalidOperationException("DataCloneError-ish");
            throw new InvalidOperationException("raw-clone-failure");
        };
        var pending = new Dictionary<long, PtcPendingCall>();
        var counter = new PtcCallIdCounter();
        var tools = PtcProgramBindings.MakeNamespaces([Tools("x")], port, pending, nextId: counter)["tools"];
        var args = new PtcJsonObject(new Dictionary<string, PtcJsonValue>());

        var first = await RejectionOf(tools["x"](args));
        var second = await RejectionOf(tools["x"](args));

        Assert.Equal("ToolCallError", first.Name);
        Assert.Equal("x", first.MemberName);
        Assert.Contains("DataCloneError-ish", first.Message);
        Assert.Contains("raw-clone-failure", second.Message);
        Assert.Empty(pending);
        Assert.Equal(1, counter.Value);
        Assert.Empty(port.Calls);
    }

    [Fact]
    public async Task T2714RejectsLossyArgumentsBeforePostingOrAllocatingCallId()
    {
        var port = new FakePort();
        var pending = new Dictionary<long, PtcPendingCall>();
        PtcProgramBindings.WireReplies(port, pending);
        var counter = new PtcCallIdCounter();
        var tools = PtcProgramBindings.MakeNamespaces([Tools("x")], port, pending, nextId: counter)["tools"];

        var lossy = new PtcJsonValue?[]
        {
            null,
            new PtcJsonUndefined(),
            new PtcJsonNumber(-0d),
            new PtcJsonNumber(double.NaN),
            new PtcJsonNumber(double.PositiveInfinity),
            new PtcJsonArray([new PtcJsonNumber(1), new PtcJsonUndefined()]),
            new PtcJsonObject(new Dictionary<string, PtcJsonValue> { ["v"] = new PtcJsonNumber(-0d) }),
        };
        foreach (var value in lossy)
        {
            var error = await RejectionOf(tools["x"](value));
            Assert.Equal("binding arguments must be lossless JSON", error.Message);
            Assert.Equal("ToolCallError", error.Name);
            Assert.Equal("x", error.MemberName);
        }

        Assert.Empty(port.Sent);
        Assert.Empty(pending);
        Assert.Equal(1, counter.Value);
    }

    [Fact]
    public async Task T2715UsesPlainErrorForNamespacesWithoutErrorClass()
    {
        var port = new FakePort();
        port.Respond = message => Reply(CallId(message), false, message: "helper denied");
        var pending = new Dictionary<long, PtcPendingCall>();
        PtcProgramBindings.WireReplies(port, pending);
        var helpers = PtcProgramBindings.MakeNamespaces(
            [new PtcNamespaceDeclaration("helpers", ["x"])], port, pending)["helpers"];
        var args = new PtcJsonObject(new Dictionary<string, PtcJsonValue>());

        var denied = await Assert.ThrowsAsync<InvalidOperationException>(() => helpers["x"](args));
        Assert.Equal("helper denied", denied.Message);

        var lossy = await Assert.ThrowsAsync<InvalidOperationException>(() => helpers["x"](new PtcJsonUndefined()));
        Assert.Equal("binding arguments must be lossless JSON", lossy.Message);

        var clonePort = new FakePort();
        clonePort.Respond = _ => throw new InvalidOperationException("clone failed");
        var cloneHelpers = PtcProgramBindings.MakeNamespaces(
            [new PtcNamespaceDeclaration("helpers", ["x"])], clonePort, new Dictionary<long, PtcPendingCall>())["helpers"];
        var clone = await Assert.ThrowsAsync<InvalidOperationException>(() => cloneHelpers["x"](args));
        Assert.Contains("clone failed", clone.Message);
        Assert.Empty(pending);
    }

    [Fact]
    public async Task T2716IgnoresRepliesForUnknownAndDuplicateIds()
    {
        var port = new FakePort();
        port.Respond = message =>
        {
            port.Deliver(Reply(9_999, true, Wire(new PtcJsonString("stray"))));
            return Reply(CallId(message), true, Wire(new PtcJsonString("real")));
        };
        var pending = new Dictionary<long, PtcPendingCall>();
        PtcProgramBindings.WireReplies(port, pending);
        var tools = PtcProgramBindings.MakeNamespaces([Tools("x")], port, pending)["tools"];
        var args = new PtcJsonObject(new Dictionary<string, PtcJsonValue>());

        var call = tools["x"](args);
        Assert.Equal(new PtcJsonString("real"), await call.WaitAsync(TimeSpan.FromSeconds(5)));
        port.Deliver(Reply(1, false, message: "duplicate"));
        Assert.Empty(pending);
        Assert.Equal(new PtcJsonString("real"), await call.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task T2717WireRepliesSettlesOutOfOrderRepliesWithNestedLosslessValues()
    {
        var port = new FakePort();
        var pending = new Dictionary<long, PtcPendingCall>();
        PtcProgramBindings.WireReplies(port, pending);
        var tools = PtcProgramBindings.MakeNamespaces([Tools("x")], port, pending)["tools"];
        var args = new PtcJsonObject(new Dictionary<string, PtcJsonValue>());

        var first = tools["x"](args);
        var second = tools["x"](args);
        var firstValue = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["a"] = new PtcJsonArray([new PtcJsonNumber(1), new PtcJsonString("two"), new PtcJsonNull()]),
        });
        var secondValue = new PtcJsonNumber(42);
        port.Deliver(Reply(2, true, Wire(secondValue)));
        port.Deliver(Reply(1, true, Wire(firstValue)));

        Assert.Equal(secondValue, await second.WaitAsync(TimeSpan.FromSeconds(5)));
        var actual = Assert.IsType<PtcJsonObject>(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Single(actual.Entries);
        Assert.Equal(3, Assert.IsType<PtcJsonArray>(actual.Entries["a"]).Items.Count);
        Assert.Empty(pending);
    }

    [Fact]
    public void T2718MakeBindingErrorClassesUsesDeclaredDescriptorPerNamespace()
    {
        var declarations = new[]
        {
            Tools("x"),
            new PtcNamespaceDeclaration("helpers", ["y"],
                new PtcBindingErrorDescriptor("HelperCallError", "helperName")),
            new PtcNamespaceDeclaration("plain", ["z"]),
        };
        var classes = PtcProgramBindings.MakeBindingErrorClasses(declarations);
        Assert.Equal(2, classes.Count);
        Assert.Equal(new PtcBindingErrorDescriptor("ToolCallError", "toolName"), classes["tools"]);
        Assert.Equal(new PtcBindingErrorDescriptor("HelperCallError", "helperName"), classes["helpers"]);
        Assert.False(classes.ContainsKey("plain"));
    }

    [Fact]
    public async Task T2719CallFramesCarryWireEncodedArgumentsAndMonotonicIds()
    {
        var port = new FakePort();
        var pending = new Dictionary<long, PtcPendingCall>();
        PtcProgramBindings.WireReplies(port, pending);
        var counter = new PtcCallIdCounter();
        var tools = PtcProgramBindings.MakeNamespaces([Tools("x")], port, pending, nextId: counter)["tools"];
        var args = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["n"] = new PtcJsonNumber(21),
            ["tag"] = new PtcJsonString("€"),
        });
        var expectedWire = PtcJsonWireCodec.Encode(args).ToArray();

        var first = tools["x"](args);
        port.Deliver(Reply(1, true, Wire(new PtcJsonNumber(1))));
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        var second = tools["x"](args);

        Assert.Equal(2, port.Calls.Count);
        var frame1 = port.Call(1);
        Assert.Equal(new PtcJsonString("call"), frame1.Entries["type"]);
        Assert.Equal(new PtcJsonString("tools"), frame1.Entries["global"]);
        Assert.Equal(new PtcJsonString("x"), frame1.Entries["name"]);
        Assert.Equal(expectedWire.Length, Assert.IsType<PtcJsonArray>(frame1.Entries["args"]).Items.Count);
        Assert.Equal(new PtcJsonNumber(1), frame1.Entries["id"]);
        Assert.Equal(new PtcJsonNumber(2), port.Call(2).Entries["id"]);
        Assert.Single(pending);
        Assert.Equal(3, counter.Value); // 计数器指向下一个待分配 id
        port.Deliver(Reply(2, true, Wire(new PtcJsonNumber(2))));
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(pending);
    }

    [Fact]
    public async Task T2720HostFailureReplyWrapsWithMemberNameAndDoesNotAffectSiblings()
    {
        var port = new FakePort();
        port.Respond = message => message is PtcJsonObject obj &&
            obj.Entries.TryGetValue("name", out var member) &&
            member is PtcJsonString { Value: "x" }
                ? Reply(CallId(message), false, message: "denied by host")
                : Reply(CallId(message), true, Wire(new PtcJsonNumber(7)));
        var pending = new Dictionary<long, PtcPendingCall>();
        PtcProgramBindings.WireReplies(port, pending);
        var tools = PtcProgramBindings.MakeNamespaces([Tools("x", "y")], port, pending)["tools"];
        var args = new PtcJsonObject(new Dictionary<string, PtcJsonValue>());

        var failed = tools["x"](args);
        var succeeded = tools["y"](args);

        var error = await RejectionOf(failed);
        Assert.Equal("ToolCallError", error.Name);
        Assert.Equal("x", error.MemberName);
        Assert.Equal("denied by host", error.Message);
        Assert.Equal(new PtcJsonNumber(7), await succeeded.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(pending);
    }

    [Fact]
    public void T2721ReplyWithoutLosslessValueOrValidOkNeverResolvesItsCall()
    {
        var port = new FakePort();
        var pending = new Dictionary<long, PtcPendingCall>();
        PtcProgramBindings.WireReplies(port, pending);
        var tools = PtcProgramBindings.MakeNamespaces([Tools("x")], port, pending)["tools"];
        var args = new PtcJsonObject(new Dictionary<string, PtcJsonValue>());

        var missing = tools["x"](args);
        port.Deliver(Reply(1, true));
        Assert.True(missing.IsFaulted);
        Assert.Equal("binding resolution must be lossless JSON",
            Assert.IsType<PtcBindingCallException>(missing.Exception!.InnerException).Message);

        var invalidOk = tools["x"](args);
        port.Deliver(Frame(
            ("type", new PtcJsonString("reply")),
            ("id", new PtcJsonNumber(2)),
            ("ok", new PtcJsonString("true"))));
        Assert.False(invalidOk.IsCompleted);
        Assert.Empty(pending);
    }

    private static long CallId(PtcJsonValue frame) =>
        frame is PtcJsonObject obj &&
        obj.Entries.TryGetValue("id", out var idValue) &&
        idValue is PtcJsonNumber { Value: var id }
            ? (long)id
            : throw new InvalidOperationException("missing call id");
}
