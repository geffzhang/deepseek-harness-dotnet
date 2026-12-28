namespace Dsh.Tools;

using Dsh.Ptc.Runtime;
using Dsh.Sandbox;

/// <summary>上层宿主装配的静态输入（上游 <c>Context</c> 服务与 <c>Config</c> 的解析结果）。</summary>
/// <param name="Launch">启动载体与 bootstrap 路径。</param>
/// <param name="IsPackaged">当前载体是否为打包可执行。</param>
/// <param name="HostExecutable">载体可执行路径（上游 <c>process.execPath</c>）。</param>
/// <param name="Fs">宿主 bootstrap 资产到子进程执行世界的映射面。</param>
/// <param name="ResolveExecutable">在执行世界解析可执行名的接缝。</param>
/// <param name="Confine">受限模式所需的沙箱 wrap 接缝。</param>
/// <param name="AmbientEnvironment">宿主环境；缺省为空表。</param>
/// <param name="Delay">wall timer 计时接缝。</param>
/// <param name="AfterExitFrames">进程退出通知与控制帧续体之间的让路接缝。</param>
public sealed record PtcHostRuntimeOptions(
    PtcLaunchConfig Launch,
    bool IsPackaged,
    string HostExecutable,
    IProcessPathMapper Fs,
    Func<string, CancellationToken, Task<string>> ResolveExecutable,
    Func<IReadOnlyList<string>, SandboxExecutionPolicy, CancellationToken, Task<PtcConfinedArgv>>? Confine = null,
    IReadOnlyDictionary<string, string?>? AmbientEnvironment = null,
    Func<TimeSpan, Task>? Delay = null,
    Func<Task>? AfterExitFrames = null,
    Action<string>? Warn = null,
    bool UseNamedPipeControl = false);

/// <summary>
/// 上层宿主装配：把 <see cref="PtcHostLaunch"/> 的启动解析、§1138 的
/// <see cref="PtcOsProcess"/> 真进程与 §1129 的 <see cref="PtcHostExecution"/>
/// 编排接成 <see cref="IPtcProgramExecutor"/>（上游 <c>NodePtcRuntime.execute</c> 的完整前门）。
/// </summary>
/// <remarks>
/// <para>
/// <b>先解析启动规格，再把沙箱证据并入执行输入。</b> <see cref="PtcHostLaunch.ResolveAsync"/>
/// 给出的 <see cref="SandboxEnforcement"/>、拒绝签名、runner 失败规则与 confinement runner
/// 经 <c>with</c> 注入 <see cref="PtcHostExecutionOptions"/>，使单次运行在退出/拒绝归因上
/// 与上游 <c>confined</c> 逐格同形；启动失败由 <see cref="PtcHostExecution"/> 统一归因。
/// </para>
/// <para>
/// <b>真进程由宿主注入，运行结束统一释放。</b> <see cref="PtcOsProcess.Start"/> 在 spawn
/// 接缝里执行，使取消令牌与启动异常都进入执行编排；<c>finally</c> 释放进程与管道句柄，
/// 多次运行不共享进程状态。
/// </para>
/// </remarks>
public sealed class PtcHostProcessLauncher(PtcHostRuntimeOptions host) : IPtcProgramExecutor
{
    public async Task<PtcRunResult> ExecuteAsync(PtcHostExecutionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var token = options.Signal?.Token ?? CancellationToken.None;
        // 上游 index.ts:195 的 abort 前门：已中止的运行不得开始可执行解析或沙箱 wrap。
        if (token.IsCancellationRequested)
        {
            return new PtcRunResult([], Error: new PtcRunFailure(
                PtcFailureKind.Abort, PtcHostExecution.MessageOf(options.Signal?.Reason)));
        }

        PtcOsProcess? launched = null;
        try
        {
            var spec = await PtcHostLaunch.ResolveAsync(
                new PtcHostLaunchOptions(
                    host.Launch,
                    host.IsPackaged,
                    host.HostExecutable,
                    host.Fs,
                    options.Config,
                    options.Cwd,
                    host.ResolveExecutable,
                    host.Confine,
                    host.AmbientEnvironment),
                options.Policy,
                token).ConfigureAwait(false);

            var enriched = options with
            {
                DenialSignatures = spec.DenialSignatures,
                RunnerFailureRules = spec.RunnerFailureRules,
                ConfinementRunner = spec.ConfinementRunner,
                Enforcement = spec.Enforcement,
            };

            return await PtcHostExecution.RunAsync(enriched, (_, cancellation) =>
            {
                cancellation.ThrowIfCancellationRequested();
                launched = PtcOsProcess.Start(new PtcOsProcessOptions(
                    spec.Argv, spec.Cwd, spec.Environment, UseNamedPipeControl: host.UseNamedPipeControl));
                return Task.FromResult<IPtcHostProcess>(launched);
            }, host.Delay, host.AfterExitFrames).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 上游在 spawn 前 abort 时同样结算为 abort，而不是把取消异常抛给调用方。
            return new PtcRunResult([], Error: new PtcRunFailure(
                PtcFailureKind.Abort, PtcHostExecution.MessageOf(options.Signal?.Reason)));
        }
        finally
        {
            launched?.Dispose();
        }
    }
}
