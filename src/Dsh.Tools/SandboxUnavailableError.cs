namespace Dsh.Tools;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 沙箱接缝的词汇：fail-closed 错误的稳定身份（上游 <c>sandbox/src/index.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>「身份」是消费者真正 key 的东西。</b> 工具结果与上层消费者靠 <c>code</c> 区分
/// 「这台机器上装不出沙箱」与「命令自己失败了」——两者的处置完全不同：前者该换模式或装依赖，
/// 后者该看命令输出。
/// </para>
/// <para>
/// <b>为什么它必须 fail closed。</b> 请求了受限模式却装不出后端时，**静默地不加限制地跑**
/// 是最坏的处置：调用方以为命令被关起来了，实际上没有。所以这里的选择只有「拒绝执行」。
/// </para>
/// </remarks>
public static class SandboxVocabulary
{
    /// <summary>
    /// 请求了受限模式但本机没有可用后端时的错误码。
    /// </summary>
    /// <remarks>
    /// <b>它是契约而不是内部细节。</b> provider 会把 <c>code</c> 原样带进 <c>tool/result</c>，
    /// 所以消费者能区分「缺约束」与「命令失败」——改这个字符串会静默改变所有消费者的分派。
    /// </remarks>
    public const string Unavailable = "SANDBOX_UNAVAILABLE";
}

/// <summary>
/// provider 的 <c>confine</c> 装不出所请求模式时抛出的错误。
/// </summary>
/// <remarks>
/// <para>
/// <b>两个阶段共用这一个类型。</b> 包装期（prepare）发现没有可用后端就抛；
/// 执行期（runner 真的跑起来）才发现跑不了时抛**同一个**错误，只是带上 runner 自己的首行
/// stderr 作为细节——「晚发现的孪生体」不该有第二个类型，否则消费者要判两遍。
/// </para>
/// <para>
/// <b>消息里必须给出操作者的出口。</b> 只说「装不出沙箱」会把调用方堵死；这条消息点名了
/// 四个平台的补救路径，以及最后一个出口（把消费者切到 <c>danger-full-access</c>）。
/// </para>
/// </remarks>
public sealed class SandboxUnavailableError : HarnessError
{
    /// <summary>创建一条「沙箱不可用」错误。</summary>
    /// <param name="mode">被请求但装不出的受限模式。</param>
    /// <param name="detail">
    /// runner 自己的失败细节（执行期才发现时给）；<see langword="null"/> 表示包装期就失败了。
    /// </param>
    public SandboxUnavailableError(SandboxMode mode, string? detail = null)
        : base(Compose(mode, detail), SandboxVocabulary.Unavailable)
    {
    }

    /// <summary>错误的名字；本类固定为 <see cref="SandboxUnavailableError"/>。</summary>
    /// <remarks>
    /// <b>固定字符串而不是 <c>GetType().Name</c>。</b> 上游显式写 <c>this.name = 'SandboxUnavailableError'</c>；
    /// 判据直接钉这个值，所以它不能随派生类变。
    /// </remarks>
    public new string Name => "SandboxUnavailableError";

    private static string Compose(SandboxMode mode, string? detail)
    {
        var head = $"sandbox mode \"{SandboxModes.ToWire(mode)}\" is requested but no sandbox backend is usable "
            + "on this host; refusing to run the command unconfined. Install bubblewrap or run a "
            + "Landlock-enforcing kernel (Linux), ensure sandbox-exec is usable (macOS), or ensure the ACL "
            + "restricted-token runner can start (Windows) — otherwise switch the consumer to "
            + "danger-full-access.";

        // ⚠️ 细节段是**追加**的，且前面有一个空格：上游拼的是
        // `... danger-full-access.` + (detail ? ` Runner failure: ${detail}` : '')
        // ⇒ 没有细节时消息里**不能**出现 "Runner failure"（判据会钉这一条）。
        return detail is null ? head : head + " Runner failure: " + detail;
    }
}
