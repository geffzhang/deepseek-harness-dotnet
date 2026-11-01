namespace Dsh.Sandbox.Policy;

using System.Text.Json.Nodes;

using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// <c>sandboxMode</c> 投影单元：把会话日志里最后一条 <c>sandbox/mode</c> 折成"当前覆盖值"
/// （上游 <c>ctx.sessionProjections.register({ key: 'sandboxMode', … })</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>状态就是那三个拼法之一，或 <see langword="null"/>。</b> 上游的
/// <c>sandboxModeStateSchema</c> 是 <c>zod.union([literal, literal, literal]).nullable()</c>，
/// 落成 <c>Union(Const×3, Const(null))</c>。**用三个字面量而不是一个字符串**：状态会被
/// 持久化缓存读回来（<c>(sessionId, key, ver, seq, val)</c>），一份写着第四种拼法的行
/// 必须在喂进折叠之前就被拒，而不是被当成"只读"。
/// </para>
/// <para>
/// <b>"有效模式 = 覆盖值 ?? 部署默认值"里的 <c>??</c> 不在这个单元里。</b> 单元只回答
/// "这个会话被显式切换过没有"，缺省值由服务在解析时叠上去——两者分开才能表达
/// "覆盖值就在这儿、但它是 read-only"和"根本没有覆盖值"这两件事（前者在 HMR 卸载后
/// 仍然存在，后者不存在）。判据 <c>FoldsToTheLastSwitchOrNullWithoutOne</c> 钉住这一格。
/// </para>
/// <para>
/// <b>不关心的事件必须返回同一个引用。</b> 这是 <see cref="ProjectionUnit"/> 的契约
/// （上游："an unchanged reference produces zero downstream work"）：视图计算、变更通知、
/// 甚至 checkpoint 的脏标记都挂在 <c>ReferenceEquals</c> 上。
/// </para>
/// </remarks>
internal sealed class SandboxModeProjection : ProjectionUnit
{
    /// <summary>这个单元占用的键（上游 <c>key: 'sandboxMode'</c>）。</summary>
    public const string UnitKey = "sandboxMode";

    /// <summary>单元是无状态的纯折叠，所以只需要一份。</summary>
    public static readonly SandboxModeProjection Instance = new();

    private static readonly SchemaNode StateSchemaNode = SchemaNode.Union(
        SchemaNode.Const(SandboxModes.ToWire(SandboxMode.ReadOnly)),
        SchemaNode.Const(SandboxModes.ToWire(SandboxMode.WorkspaceWrite)),
        SchemaNode.Const(SandboxModes.ToWire(SandboxMode.DangerFullAccess)),
        SchemaNode.Const(null));

    private SandboxModeProjection()
    {
    }

    /// <inheritdoc />
    public override string Key => UnitKey;

    /// <summary>持久化状态的失效版本（上游 <c>stateVersion: 1</c>）。</summary>
    public override int StateVersion => 1;

    /// <summary>持久化状态在喂进折叠之前要过的校验。</summary>
    public override IConfigSchema StateSchema => StateSchemaNode;

    /// <summary>空日志：没有覆盖值。</summary>
    /// <param name="header">被投影会话的不可变元数据（本单元不看它）。</param>
    /// <param name="inheritedEventCount">fork 继承前缀的长度（本单元不看它）。</param>
    /// <returns>恒为 <see langword="null"/>。</returns>
    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => null;

    /// <summary>折叠一条事件：只有 <c>sandbox/mode</c> 改变状态，且**最后一条**赢。</summary>
    /// <param name="state">此前所有事件的折叠结果。</param>
    /// <param name="sessionEvent">下一条已提交事件。</param>
    /// <returns>新状态；不关心这条事件时返回 <paramref name="state"/> 本身。</returns>
    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent) =>
        sessionEvent is SandboxModeEvent modeEvent
            ? JsonValue.Create(SandboxModes.ToWire(modeEvent.Mode))
            : state;
}
