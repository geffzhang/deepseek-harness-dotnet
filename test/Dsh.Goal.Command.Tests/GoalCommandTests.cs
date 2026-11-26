namespace Dsh.Goal.Command.Tests;

using Dsh.Commands;
using Dsh.Goal.Domain;
using Dsh.Goal.Service;

/// <summary>
/// <c>/goal</c> 人类命令的判据（上游 <c>packages/goal/command-goal</c> 的 9 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>全部走命令注册表边界执行。</b> 上游 <c>run()</c> 是 <c>ctx.commands.execute(...)</c>，
/// 直接调 <see cref="GoalCommandExecutor"/> 会绕过"命令名能不能解析到处理器"这一环——
/// 而那正是本片新接的那根线（<c>/compact</c> 也曾因为没有这一环而写好却没人调）。
/// </para>
/// <para>
/// <b>上游 4 条附件判据没有移植。</b> 本仓 <see cref="CommandDefinition.AcceptsAttachments"/>
/// 恒为 <see langword="false"/> 且没有附件存储，声明 <c>true</c> 会在注册期被直接拒
/// （见 <see cref="CommandRegistry"/> 的校验）。所以"附件随目标提交""子命令拒收附件"
/// 这些行为在本仓**不存在**，记进差异账而不是写一条永远走不到的分支。
/// </para>
/// </remarks>
public sealed class GoalCommandTests
{
    /// <summary>当前目标的精确 compare-and-set ref。</summary>
    private static GoalRef Ref(GoalView goal) => new(goal.Id, goal.Revision);

    // ── 注册 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task T2242RegistersOneCommandWithItsDeclaredMetadataAndDisposesIt()
    {
        // 上游：`registers one global command with Loader-safe exports and disposes it`。
        // 模块头部的 name/inject 与 `unwrapExports` 是装载器事实，本仓没有对应物（差异账 C384）；
        // 这里钉的是**注册出来那一格的内容**与**句柄真的能撤销**。
        var harness = await GoalCommandHarness.StartAsync();

        var defined = harness.Registry.Find(harness.Agent, GoalCommandRegistration.Name);

        Assert.NotNull(defined);
        Assert.Equal("goal", defined.Name);
        Assert.Equal("Set or view the goal for a long-running task", defined.Description);

        // ⚠️ 诚实的缩小：上游 `attachments: true`，本仓恒 false（差异账 C384）。
        //    这一格是"哪天有人把它改成 true"的第一道红灯——注册会先抛。
        Assert.False(defined.AcceptsAttachments);

        // ⚠️ `recordInput` 是默认值 true（上游没写）。有值就能在 command/run 里读回原文——
        //    `/goal edit <objective>` 的目标文案只活在这里与会话日志里。
        Assert.True(defined.RecordInput);

        Assert.NotNull(harness.Registry.Find(harness.Agent, "goal"));

        harness.Registration.Dispose();

        Assert.Null(harness.Registry.Find(harness.Agent, "goal"));
    }

    // ── 展示与创建 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task T2243ShowsAnEmptyStatusWithoutTouchingTheSession()
    {
        var harness = await GoalCommandHarness.StartAsync();

        var result = await harness.RunAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(
            "No goal is currently set.\n"
            + "Usage: /goal [<objective>|clear|edit <objective>|pause|resume]",
            result.Text);

        // ⚠️ "不改日志"要按**领域事件**看：注册表自己会写 command/run ＋ command/done，
        //    连它们一起数，"show 不动状态"这条判据会被自己的记账顶掉。
        Assert.Empty(harness.DomainEvents());
    }

    [Fact]
    public async Task T2244CreatesATrimmedObjectiveAndRefusesSilentReplacement()
    {
        var harness = await GoalCommandHarness.StartAsync();

        var created = await harness.RunAsync("\n  finish the release  ");

        Assert.True(created.IsSuccess);
        Assert.Contains("Goal created\nStatus: active", created.Text);
        Assert.Contains("Objective: finish the release", created.Text);
        Assert.Contains("Rounds: 0/256", created.Text);
        Assert.Contains("Activation: armed", created.Text);

        Assert.Equal("finish the release", harness.Goals.Get(harness.Agent)?.Objective);

        // ⚠️ 领域事件只有一条，且它就是那条 goal/change——两条断言合起来才排除
        //    "日志里多了一条别的东西"（只数 change 的话，多余事件看不见）。
        _ = Assert.Single(harness.DomainEvents());
        Assert.Equal(1, harness.GoalChangeCount());

        // ⚠️ 拒绝是**在调领域之前**判定的，所以日志一条都不该多。
        var count = harness.DomainEvents().Count;
        var refused = await harness.RunAsync(" replacement");

        Assert.False(refused.IsSuccess);
        Assert.Equal(
            "A goal is already active. Use /goal edit <objective> to change it "
            + "or /goal clear before replacing it.",
            refused.Text);
        Assert.Equal(count, harness.DomainEvents().Count);
    }

    [Fact]
    public async Task T2245TreatsOnlyExactControlWordsAsControls()
    {
        // 把"以 pause 开头"当暂停，用户就写不了以这些词开头的目标。
        var harness = await GoalCommandHarness.StartAsync();

        _ = await harness.RunAsync(" pause everything only after verification");

        var goal = harness.Goals.Get(harness.Agent);
        Assert.NotNull(goal);
        Assert.Equal("pause everything only after verification", goal.Objective);
        Assert.Equal(GoalPhase.Active, goal.Phase);
    }

    // ── 编辑 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task T2246EditsInlineRequiresAnObjectiveAndReplacesACompletedGoal()
    {
        var empty = await GoalCommandHarness.StartAsync();

        var invalidEdit = await empty.RunAsync(" edit");
        Assert.False(invalidEdit.IsSuccess);
        Assert.Contains("requires a replacement objective", invalidEdit.Text);

        var missingEdit = await empty.RunAsync(" edit replacement");
        Assert.False(missingEdit.IsSuccess);
        Assert.Contains("/goal edit requires one", missingEdit.Text);

        var harness = await GoalCommandHarness.StartAsync();
        _ = await harness.RunAsync(" first");
        var first = harness.Goals.Get(harness.Agent);
        Assert.NotNull(first);

        // 大小写无关 ＋ 夹在中间的换行都要吃下来：`EDIT\n  second  ` ⇒ 文案 "second"。
        var updated = await harness.RunAsync(" EDIT\n  second  ");

        Assert.True(updated.IsSuccess);
        Assert.Contains("Goal updated", updated.Text);

        var edited = harness.Goals.Get(harness.Agent);
        Assert.NotNull(edited);
        Assert.Equal(first.Id, edited.Id);
        Assert.Equal("second", edited.Objective);
        Assert.Equal(2, edited.Revision);

        // 已完成的目标不能"编辑"，只能换一个新的（上游同一分支）。
        _ = harness.Goals.Complete(harness.Agent, Ref(edited));
        var replacement = await harness.RunAsync(" edit third");

        Assert.True(replacement.IsSuccess);
        Assert.Contains("Goal created", replacement.Text);

        var third = harness.Goals.Get(harness.Agent);
        Assert.NotNull(third);
        Assert.Equal("third", third.Objective);
        Assert.Equal(1, third.Revision);
        Assert.NotEqual(first.Id, third.Id);
    }

    // ── 缺状态的直答 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task T2247ReturnsDirectMissingStateResultsForPauseResumeAndClear()
    {
        var harness = await GoalCommandHarness.StartAsync();

        var missingPause = await harness.RunAsync(" pause");
        Assert.False(missingPause.IsSuccess);
        Assert.Contains("/goal pause requires one", missingPause.Text);

        var missingResume = await harness.RunAsync(" resume");
        Assert.False(missingResume.IsSuccess);
        Assert.Contains("/goal resume requires one", missingResume.Text);

        // ⚠️ clear 是**成功**：没有目标可清不是错误，是一条事实。
        var cleared = await harness.RunAsync(" clear");
        Assert.True(cleared.IsSuccess);
        Assert.Equal("No goal to clear.", cleared.Text);
    }

    // ── 阶段变更与领域拒绝的翻译 ─────────────────────────────────────────────

    [Fact]
    public async Task T2248PausesResumesClearsAndConvertsExpectedRejections()
    {
        var harness = await GoalCommandHarness.StartAsync();
        _ = await harness.RunAsync(" work");

        // ⚠️ 已武装的 active 目标再 resume ⇒ 领域抛 GoalError ⇒ 翻成一句可预期的话。
        //    这里钉的是**翻译本身**：措辞里既没有目标 id 也没有 "already armed"。
        var redundantResume = await harness.RunAsync(" RESUME");

        Assert.False(redundantResume.IsSuccess);
        Assert.Equal(
            "The goal command is not valid for the current state. "
            + "Run /goal to view available commands.",
            redundantResume.Text);

        var paused = await harness.RunAsync(" PAUSE");
        Assert.True(paused.IsSuccess);
        Assert.Contains("Goal paused", paused.Text);

        var afterPause = harness.Goals.Get(harness.Agent);
        Assert.NotNull(afterPause);
        Assert.Equal(GoalPhase.Paused, afterPause.Phase);
        Assert.Equal(GoalActivation.Disarmed, afterPause.Activation);

        var resumed = await harness.RunAsync(" resume");
        Assert.True(resumed.IsSuccess);
        Assert.Contains("Goal resumed", resumed.Text);

        var afterResume = harness.Goals.Get(harness.Agent);
        Assert.NotNull(afterResume);
        Assert.Equal(GoalPhase.Active, afterResume.Phase);
        Assert.Equal(GoalActivation.Armed, afterResume.Activation);

        var cleared = await harness.RunAsync(" clear");
        Assert.True(cleared.IsSuccess);
        Assert.Equal("Goal cleared.", cleared.Text);
        Assert.Null(harness.Goals.Get(harness.Agent));
    }

    [Fact]
    public async Task T2249ShowsEveryDurablePhaseAndDistinguishesDisarmedActive()
    {
        var harness = await GoalCommandHarness.StartAsync();
        _ = harness.Goals.Create(harness.Agent, new CreateGoalRequest("state matrix", MaxGoalRounds: 1));
        _ = harness.Goals.Disarm(harness.Agent);

        var disarmed = (await harness.RunAsync()).Text;
        Assert.Contains(
            "Status: active\nObjective: state matrix\nRounds: 0/1\nActivation: disarmed",
            disarmed);

        // ⚠️ 这一格是"同一阶段两种资格"的唯一可见差别。不给这句提示，
        //    用户会去按 pause，然后看着一个已经在跑的 active 目标被暂停。
        Assert.Contains("/goal resume", disarmed);
        Assert.DoesNotContain("/goal pause", disarmed);

        var goal = harness.Goals.Get(harness.Agent);
        Assert.NotNull(goal);
        goal = harness.Goals.Resume(harness.Agent, Ref(goal));
        goal = harness.Goals.Pause(harness.Agent, Ref(goal));
        Assert.Contains("Status: paused", (await harness.RunAsync()).Text);

        goal = harness.Goals.Resume(harness.Agent, Ref(goal));
        goal = harness.Goals.Block(
            harness.Agent,
            Ref(goal),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = "upstream-unavailable",
                ["message"] = "Provider unavailable",
            });

        var blocked = await harness.RunAsync();
        Assert.Contains("Status: blocked", blocked.Text);
        Assert.Contains("Blocker: upstream-unavailable: Provider unavailable", blocked.Text);

        goal = harness.Goals.Resume(harness.Agent, Ref(goal));
        _ = harness.Goals.Complete(harness.Agent, Ref(goal));

        var complete = await harness.RunAsync();
        Assert.Contains("Status: complete", complete.Text);
        Assert.Contains("Commands: /goal <objective>, /goal clear", complete.Text);
    }

    // ── 不把实现故障伪装成可预期的结果 ───────────────────────────────────────

    [Fact]
    public async Task T2250DoesNotTurnUnexpectedImplementationFailuresIntoCommandResults()
    {
        var harness = await GoalCommandHarness.StartAsync();

        // 造一次"读目标时抛非 GoalError"：坏 goal 变更被投影记成 failure（§655），
        // `Get` 随即抛 InvalidOperationException。它不是领域拒绝，必须冒出去。
        harness.AppendMalformedGoalChange();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.RunAsync());

        // ⚠️ 连"为什么抛"一起钉：翻成命令结果的话，这里会是成功返回的 CommandResult，
        //    而 `ThrowsAsync` 已经先红了；这句让"抛的是那一次回放失败"也说得清。
        Assert.Contains("goal replay failed", failure.Message, StringComparison.Ordinal);
    }
}
