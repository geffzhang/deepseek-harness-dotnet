namespace Dsh.Sandbox;

using Dsh.Session;

/// <summary>
/// 沙箱策略解析面（L4 的窄接口）：给需要"这次调用按哪个模式跑"的消费方用。
/// </summary>
/// <remarks>
/// <para>
/// <b>它存在是为了让下层消费方不必认识 L5 的策略服务。</b> 上游 <c>fs-sandbox</c> 用
/// <c>static inject = ['sandboxPolicy']</c> 按**名字**注入，拿到的对象上只有
/// <c>defaultMode</c> 与 <c>resolve()</c> 两格；本仓的 <c>SandboxPolicyService</c> 在
/// <b>L5</b>（它引 <c>Dsh.SystemPrompt</c> 与 <c>Dsh.Session.Projection</c>），而
/// <c>Dsh.Tools</c> 与 <c>Dsh.Fs.Sandbox</c> 也在 L5——同层不许横向边（§195/§212）。
/// 把上游那两格提成 L4 的接口，实现仍留在 L5，消费方就只依赖下面这一层。
/// </para>
/// <para>
/// <b>刻意只有两格。</b> 上游的 <c>resolve(options?)</c> 还收会话与逐次覆盖；那两格需要
/// <c>SandboxPolicyRequest</c>（L5 自己知道的东西）。本接口取的是"不带参数的那次解析"——
/// 也就是<b>部署默认</b>，正是"逐次策略没给时该用什么"这一格。逐次覆盖由调用方自己构造
/// <see cref="SandboxExecutionPolicy"/> 传进来，不经过这里。
/// </para>
/// </remarks>
public interface ISandboxPolicyResolver
{
    /// <summary>部署默认模式（工具层读它来如实宣告升级字段）。</summary>
    SandboxMode DefaultMode { get; }

    /// <summary>按部署默认与会话覆盖解析出一次执行策略。</summary>
    /// <returns>这次调用的模式与工作区根。</returns>
    SandboxExecutionPolicy Resolve();
}
