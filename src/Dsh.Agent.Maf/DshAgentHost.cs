namespace Dsh.Agent.Maf;

using Dsh.Ai;
using Microsoft.Extensions.AI;

/// <summary>
/// §354 —— B4 收尾的**宿主委托入口**：把宿主的 <c>ToolRuntime.Schemas(scope)</c>
/// 与 §350 的声明装配、§353 的缓存／回合汇合构造串成一个能直接跑的 <c>DshAgent</c>。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **为什么不直接接 `ToolRuntime` 实例**：探针实测 `ToolRuntime` 是 cordis 插件
/// （`ToolRuntime.Plugin` 经 `Context` 加载），`Schemas(scope)` 的 <c>scope</c>
/// 来自 `ScopeLayers&lt;ToolLayer&gt;` 的作用域键；而全仓没有任何 <c>src</c> 工程
/// 引用 `Dsh.Agent.Maf`（外壳是孤岛），把 cordis `Context` 拖进 MAF 外壳既越层
/// 又会破坏「MAF 只被 `Dsh.Agent.Maf` 引用」的单点纪律。
/// 于是这里只接收一个委托：宿主自己决定从哪个 <c>Context</c>／<c>scope</c> 取声明。
/// </para>
/// <para>
/// ⚠️ `schemas` 只被**恰好调用一次**、且原样收到 <paramref name="scope"/>；
/// 返回的声明先经 <see cref="DshToolDeclarations.FromSchemas"/>（无反射
/// <c>JsonConfig.Dump</c>、`DeferLoading` 不进模型输入），再交给四参汇合构造。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：这是「宿主入口的形状」，不是「本仓已自动装配好
/// `ToolRuntime`」—— `Context`、插件装载、`scope` 的生命周期仍由外部宿主负责。
/// </para>
/// </remarks>
public static class DshAgentHost
{
    /// <summary>按宿主给定的作用域取一次工具声明，产出带缓存与真回合的 <c>DshAgent</c>。</summary>
    /// <param name="chatClient">流式／非流共用出口。</param>
    /// <param name="sessionCacheKey">当前日志前缀对应的缓存 key。</param>
    /// <param name="sessionCache">旁挂缓存；日志仍是唯一权威。</param>
    /// <param name="schemas">宿主的声明来源，通常是 <c>toolRuntime.Schemas</c>。</param>
    /// <param name="scope">观察作用域；原样传给 <paramref name="schemas"/>。</param>
    public static DshAgent Create(
        IChatClient chatClient,
        SessionCacheKey sessionCacheKey,
        IAgentSessionCache sessionCache,
        Func<object?, IReadOnlyList<ToolSchema>> schemas,
        object? scope = null)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentNullException.ThrowIfNull(sessionCacheKey);
        ArgumentNullException.ThrowIfNull(sessionCache);
        ArgumentNullException.ThrowIfNull(schemas);

        var declarations = DshToolDeclarations.FromSchemas(schemas(scope));
        return new DshAgent(chatClient, sessionCacheKey, sessionCache, declarations);
    }
}
