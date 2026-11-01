namespace Dsh.Sandbox.Policy.Tests;

using Dsh.Session;

/// <summary>
/// <c>sandbox/mode</c> 那套小工具：模式词表、投影折叠、以及唯一的写路径。
/// 上游 <c>describe('the sandbox/mode session kit')</c>（3 个 <c>it</c>）。
/// </summary>
public sealed class SandboxModeKitTests
{
    [Fact]
    public void ListsEveryModeForAdvertisementAndValidation()
    {
        // 顺序也是契约：它同时被选项公告与运行期校验读（落盘拼法按这个顺序遍历）。
        Assert.Equal(
            [SandboxMode.ReadOnly, SandboxMode.WorkspaceWrite, SandboxMode.DangerFullAccess],
            SandboxModes.All);
    }

    [Fact]
    public async Task FoldsToTheLastSwitchOrNullWithoutOne()
    {
        var projections = Harness.Projections(await Harness.MountedAsync());
        var session = Harness.NewSession("sess-fold");

        Assert.True(projections.TryGetState(session, "sandboxMode", out var initial));
        Assert.Null(initial);

        SandboxPolicyService.SetSandboxMode(session, SandboxMode.WorkspaceWrite);
        SandboxPolicyService.SetSandboxMode(session, SandboxMode.ReadOnly);

        // 最后一次赢，而不是第一次。
        Assert.True(projections.TryGetState(session, "sandboxMode", out var folded));
        Assert.Equal("read-only", Assert.IsAssignableFrom<System.Text.Json.Nodes.JsonValue>(folded).GetValue<string>());
    }

    [Fact]
    public void AppendsExactlyOneEventPerSwitch()
    {
        var session = Harness.NewSession("sess-write");
        SandboxPolicyService.SetSandboxMode(session, SandboxMode.DangerFullAccess);

        var events = session.SnapshotEvents()
            .Where(sessionEvent => string.Equals(
                sessionEvent.Type,
                SessionEventTypes.SandboxMode,
                StringComparison.Ordinal))
            .ToArray();

        Assert.Single(events);

        var modeEvent = Assert.IsType<SandboxModeEvent>(events[0]);
        Assert.Equal(SandboxMode.DangerFullAccess, modeEvent.Mode);

        // `source?: 'delegation'` 只有"在"与"不在"两态；运行期切换就是"不在"。
        // 上游断言的是 `toEqual({ mode: 'danger-full-access' })`，即那个键**不出现**。
        Assert.False(modeEvent.IsDelegation);
    }
}
