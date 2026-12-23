namespace Dsh.Tools;

using Dsh.Ptc.Runtime;

/// <summary>
/// 子进程侧的宿主端口接缝（上游 <c>ptc-runtime-node/src/bootstrap.ts</c> 的 <c>BootstrapPort</c>）。
/// </summary>
/// <remarks>
/// <b>形状差：</b> Node 的 <c>EventEmitter.on('message', ...)</c> 换成 C# 事件；
/// <c>postMessage</c> 的 structured-clone 失败换成 <see cref="PostMessage"/> 抛异常。
/// </remarks>
public interface IPtcProgramPort
{
    /// <summary>向宿主发一帧程序控制消息；克隆失败时抛异常。</summary>
    void PostMessage(PtcJsonValue message);

    /// <summary>宿主回复帧的投递事件。</summary>
    event Action<PtcJsonValue>? Message;
}

/// <summary>命名空间声明的拒绝类契约（上游 <c>{ name, memberNameProperty }</c>）。</summary>
/// <param name="Name">程序可见的错误类名称，例如 <c>ToolCallError</c>。</param>
/// <param name="MemberNameProperty">承载成员名的字段名，例如 <c>toolName</c>。</param>
public sealed record PtcBindingErrorDescriptor(string Name, string MemberNameProperty);

/// <summary>带命名空间拒绝类契约的绑定调用失败（上游 <c>makeBindingErrorClass</c> 的实例）。</summary>
public sealed class PtcBindingCallException : Exception
{
    public PtcBindingCallException(
        string name,
        string memberNameProperty,
        string memberName,
        string message) : base(message)
    {
        Name = name;
        MemberNameProperty = memberNameProperty;
        MemberName = memberName;
    }

    /// <summary>程序可见的错误类名称。</summary>
    public string Name { get; }

    /// <summary>承载成员名的字段名。</summary>
    public string MemberNameProperty { get; }

    /// <summary>失败的成员名（如工具名）。</summary>
    public string MemberName { get; }
}

/// <summary>一个命名空间的绑定声明（上游 <c>ProgramBootData.namespaces</c> 的单条）。</summary>
public sealed record PtcNamespaceDeclaration(
    string Global,
    IReadOnlyList<string> Names,
    PtcBindingErrorDescriptor? ErrorClass = null);

/// <summary>程序侧共享的可变调用 id 计数器（上游 <c>nextId: { value: 1 }</c>）。</summary>
public sealed class PtcCallIdCounter
{
    public long Value { get; set; } = 1;
}

/// <summary>一条在途绑定调用的结算句柄（上游 <c>PendingCall</c>）。</summary>
/// <param name="Resolve">按无损值结算成功。</param>
/// <param name="Reject">按错误文本结算失败，已由命名空间拒绝类包装。</param>
public sealed record PtcPendingCall(Action<PtcJsonValue> Resolve, Action<string> Reject);

/// <summary>
/// 子进程侧绑定命名空间与宿主回复路由（上游 <c>bootstrap.ts</c> 的
/// <c>makeBindingErrorClasses</c>／<c>wireReplies</c>／<c>makeNamespaces</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>命名空间是无原型、按序例举的普通成员表。</b> C# 用 <see cref="StringComparer.Ordinal"/>
/// 字典表达，<c>__proto__</c>／<c>constructor</c>／<c>toString</c> 与普通键完全同权，
/// 不存在原型链碰撞。
/// </para>
/// <para>
/// <b>三次结算守卫：</b> 有损参数在分配 id 与发帧之前直接拒绝；发帧失败立即从
/// <c>pending</c> 摘除且不推进计数器；宿主回复先摘除再结算，未知 id／重复回复一律忽略，
/// 成功回复的 wire 不是无损 JSON 时折成 <c>binding resolution must be lossless JSON</c>。
/// </para>
/// <para>
/// <b>形状差：</b> 上游捕获 <c>CapturedError</c> 与动态构造的 Error 子类来表达
/// <c>instanceof</c>；本仓以 <see cref="PtcBindingCallException"/>（有 errorClass 声明时）
/// 与 <see cref="InvalidOperationException"/>（无声明时）区分两类拒绝。
/// </para>
/// </remarks>
public static class PtcProgramBindings
{
    /// <summary>把命名空间的拒绝类契约按 global 建表（上游 <c>makeBindingErrorClasses</c>）。</summary>
    public static IReadOnlyDictionary<string, PtcBindingErrorDescriptor> MakeBindingErrorClasses(
        IReadOnlyList<PtcNamespaceDeclaration> declarations)
    {
        var classes = new Dictionary<string, PtcBindingErrorDescriptor>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            if (declaration.ErrorClass is { } descriptor)
            {
                classes[declaration.Global] = descriptor;
            }
        }

        return classes;
    }

    /// <summary>
    /// 订阅宿主回复并路由到在途调用表；每条回复最多结算一次，未知／重复 id 忽略。
    /// </summary>
    public static void WireReplies(IPtcProgramPort port, IDictionary<long, PtcPendingCall> pending)
    {
        ArgumentNullException.ThrowIfNull(port);
        ArgumentNullException.ThrowIfNull(pending);
        port.Message += message =>
        {
            if (message is not PtcJsonObject obj ||
                !obj.Entries.TryGetValue("id", out var idValue) ||
                idValue is not PtcJsonNumber { Value: var idNumber } ||
                !PtcHostControl.IsSafeInteger(idNumber))
            {
                return;
            }

            var id = (long)idNumber;
            if (!pending.TryGetValue(id, out var entry)) return;
            pending.Remove(id);

            if (!obj.Entries.TryGetValue("ok", out var okValue) || okValue is not PtcJsonBool ok) return;
            if (ok.Value)
            {
                var value = PtcJsonWireCodec.Decode(
                    obj.Entries.TryGetValue("value", out var wire) ? wire : null);
                if (value is null) entry.Reject("binding resolution must be lossless JSON");
                else entry.Resolve(value);
            }
            else
            {
                var reason = obj.Entries.TryGetValue("message", out var messageValue) &&
                             messageValue is PtcJsonString text
                    ? text.Value
                    : string.Empty;
                entry.Reject(reason);
            }
        };
    }

    /// <summary>
    /// 构造程序可见的绑定命名空间；每个成员都是按 <see cref="PtcJsonWireCodec"/> 编解码的异步函数。
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue?, Task<PtcJsonValue>>>> MakeNamespaces(
        IReadOnlyList<PtcNamespaceDeclaration> declarations,
        IPtcProgramPort port,
        IDictionary<long, PtcPendingCall> pending,
        IReadOnlyDictionary<string, PtcBindingErrorDescriptor>? errorClasses = null,
        PtcCallIdCounter? nextId = null)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        ArgumentNullException.ThrowIfNull(port);
        ArgumentNullException.ThrowIfNull(pending);
        var classes = errorClasses ?? MakeBindingErrorClasses(declarations);
        var counter = nextId ?? new PtcCallIdCounter();
        var namespaces = new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue?, Task<PtcJsonValue>>>>(StringComparer.Ordinal);

        foreach (var declaration in declarations)
        {
            var members = new Dictionary<string, Func<PtcJsonValue?, Task<PtcJsonValue>>>(StringComparer.Ordinal);
            foreach (var name in declaration.Names)
            {
                members[name] = args => InvokeAsync(declaration, name, args, port, pending, classes, counter);
            }

            namespaces[declaration.Global] = members;
        }

        return namespaces;
    }

    private static Task<PtcJsonValue> InvokeAsync(
        PtcNamespaceDeclaration declaration,
        string name,
        PtcJsonValue? args,
        IPtcProgramPort port,
        IDictionary<long, PtcPendingCall> pending,
        IReadOnlyDictionary<string, PtcBindingErrorDescriptor> classes,
        PtcCallIdCounter counter)
    {
        var descriptor = classes.TryGetValue(declaration.Global, out var found) ? found : null;
        if (args is null || !PtcProgramOutput.IsLosslessOutput(args))
        {
            return Task.FromException<PtcJsonValue>(
                Failure(descriptor, name, "binding arguments must be lossless JSON"));
        }

        var id = counter.Value;
        var completion = new TaskCompletionSource<PtcJsonValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = new PtcPendingCall(
            value => completion.TrySetResult(value),
            message => completion.TrySetException(Failure(descriptor, name, message)));
        try
        {
            port.PostMessage(Frame(
                ("type", new PtcJsonString("call")),
                ("id", new PtcJsonNumber(id)),
                ("global", new PtcJsonString(declaration.Global)),
                ("name", new PtcJsonString(name)),
                ("args", new PtcJsonArray(PtcJsonWireCodec.Encode(args).ToArray()))));
            counter.Value += 1;
        }
        catch (Exception error)
        {
            pending.Remove(id);
            completion.TrySetException(
                Failure(descriptor, name, $"binding call could not be sent: {error.Message}"));
        }

        return completion.Task;
    }

    private static Exception Failure(PtcBindingErrorDescriptor? descriptor, string memberName, string message) =>
        descriptor is null
            ? new InvalidOperationException(message)
            : new PtcBindingCallException(descriptor.Name, descriptor.MemberNameProperty, memberName, message);

    private static PtcJsonObject Frame(params (string Key, PtcJsonValue Value)[] entries)
    {
        var map = new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) map[key] = value;
        return new PtcJsonObject(map);
    }
}
