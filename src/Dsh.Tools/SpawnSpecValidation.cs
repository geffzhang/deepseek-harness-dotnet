namespace Dsh.Tools;

/// <summary>
/// spawn 之前对规格做的三道校验（上游 <c>subprocess-local/src/spawn.ts</c> 的
/// <c>validateSubprocessSpec</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么单独落这一片。</b> 上游这个函数是纯逻辑：三条规则、不碰真进程、不碰文件系统。
/// 判据里那些 <c>spec(...)</c> 夹具即使嵌在 <c>spawnSubprocess</c> 的 describe 下，
/// 调用的也只是 <c>validateSubprocessSpec</c> 本身——所以三条规则可逐条走、零平台依赖。
/// </para>
/// <para>
/// <b>顺序是契约。</b> graceMs → 已中止 → argv[0]：上游先拒一个非法宽限期，
/// 再拒一个已经中止的信号，最后才看程序名。三条同时非法时，报的是<strong>第一条</strong>。
/// </para>
/// </remarks>
public static class SpawnSpecValidation
{
    /// <summary>
    /// Node <c>setTimeout</c> 的钳制边界（上游 <c>MAX_TIMER_DELAY_MS</c>）：
    /// 超过它会被静默钳成 1ms，所以宽限期必须勒在这里。
    /// </summary>
    public const int MaxTimerDelayMs = 2_147_483_647;

    /// <summary>
    /// 校验一份 spawn 规格；任何一条不过都在<strong>启动进程之前</strong>抛。
    /// </summary>
    /// <param name="spec">待校验的规格（只需要本函数碰到的三个字段）。</param>
    /// <exception cref="SpawnSpecValidationException">三条规则之一不成立。</exception>
    public static void Validate(SpawnSpecToValidate spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        // ① 宽限期必须是正数、有限、且不超过 setTimeout 的钳制边界。
        //    C# 的 int 天然有限，但上游的 graceMs 是 JS number（可能 NaN/∞），
        //    所以用 double 承载，并显式排掉 NaN 与 ±∞。
        var grace = spec.GraceMs;
        if (!double.IsFinite(grace) || grace <= 0 || grace > MaxTimerDelayMs)
        {
            throw new SpawnSpecValidationException(
                $"subprocess graceMs must be a positive finite number no greater than {MaxTimerDelayMs}");
        }

        // ② 已经中止的信号 ⇒ 报一个稳定的错误，reason 只是消息里的文本。
        if (spec.Signal is { Aborted: true } signal)
        {
            var reason = "aborted";
            try
            {
                // 上游 `String(reason ?? 'aborted')`：null/undefined 用缺省；
                // 任意调用方对象都可能在 toString 时抛，那也不许逃出这个边界。
                if (signal.Reason is not null)
                {
                    reason = signal.Reason.ToString() ?? reason;
                }
            }
            catch (Exception)
            {
                // Arbitrary caller-owned reasons cannot escape the stable Error boundary.
            }

            throw new SpawnSpecValidationException($"aborted before spawn: {reason}");
        }

        // ③ 程序名必须非空（argv[0]）。
        var program = spec.Argv.Count == 0 ? null : spec.Argv[0];
        if (string.IsNullOrEmpty(program))
        {
            throw new SpawnSpecValidationException(
                "invalid argv: expected a non-empty program name at argv[0]");
        }
    }
}

/// <summary>一份待校验的 spawn 规格（上游 <c>SubprocessSpawnSpec</c> 里被校验的那三个字段）。</summary>
/// <param name="Argv">完整 argv（<c>argv[0]</c> 是程序名，绝不做 shell 解释）。</param>
/// <param name="GraceMs">终止宽限期（毫秒）。用 <see cref="double"/> 以承载上游的 NaN/∞ 情形。</param>
/// <param name="Signal">可选的取消信号；<see langword="null"/> 表示没给。</param>
public sealed record SpawnSpecToValidate(
    IReadOnlyList<string> Argv,
    double GraceMs,
    ISpawnAbortSignal? Signal = null);

/// <summary>取消信号里被校验碰到的那一面（上游 <c>AbortSignal</c> 的 <c>aborted</c>／<c>reason</c>）。</summary>
/// <remarks>
/// <b>这是上游字段的子集，不是为测试后开的缝。</b> <c>AbortSignal</c> 天生有
/// <c>aborted</c> 与 <c>reason</c> 两个属性；判据里那个 bare signal 对象
/// （上游 <c>abort edge cases</c> 那条）实现的也正是这两个。C# 用
/// <see cref="CancellationToken"/> 表达不了「reason 是任意对象且 Stringify 可能抛」，
/// 所以用这个最小接口，正好对齐上游的观察面。
/// </remarks>
public interface ISpawnAbortSignal
{
    /// <summary>是否已经中止（上游 <c>signal.aborted</c>）。</summary>
    bool Aborted { get; }

    /// <summary>中止理由（上游 <c>signal.reason</c>，可以是任意对象）。</summary>
    object? Reason { get; }
}

/// <summary>spawn 规格校验失败（上游那个稳定 <c>Error</c>）。</summary>
public sealed class SpawnSpecValidationException : Exception
{
    /// <summary>造一个校验失败。</summary>
    /// <param name="message">与上游逐字一致的消息。</param>
    public SpawnSpecValidationException(string message) : base(message)
    {
    }
}
