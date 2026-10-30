namespace Dsh.SystemPrompt;

using System.Collections.Generic;

using Dsh.Ai;
using Dsh.Scope;

/// <summary>一个工具声明提供者（上游 <c>ToolProvider</c>）。</summary>
/// <param name="context">本次装配的调用方上下文。</param>
/// <returns>本次装配可见的声明，以及限制之前的名字全集。</returns>
public delegate ToolProviderResult ToolProvider(AssembleContext context);

/// <summary>一个提示词变量提供者（上游 <c>VariableProvider</c>）。</summary>
/// <param name="context">本次装配的调用方上下文。</param>
/// <returns>这一次的值；<see langword="null"/> 表示"注册过，但本次装配没有值"。</returns>
public delegate string? VariableProvider(AssembleContext context);

/// <summary>一个全局层或作用域层拥有的全部提示词注册（上游 <c>PromptLayer</c>）。</summary>
/// <remarks>
/// <para>
/// <b>五张表，两种容器，选错会静默。</b> 分区、上下文、变量按**名字**唯一（重名是配置事故，
/// 要抛）；抑制器与工具提供者是**匿名**的（同一个值注册两次仍然是两次注册，撤一次另一次还在）。
/// 把这五张表合并成"一张值表"听起来更简洁，代价是抑制器的"多次注册、各自释放"这条语义消失。
/// </para>
/// <para>
/// <b>重名诊断按"是不是全局层"分两种文案。</b> 全局层上撞名，绝大多数是"同一个插件被装了两遍"，
/// 所以那句话要指向正确的修法（走 agent 自己的 <c>ctx</c>）；作用域内撞名就只是撞名。
/// 两种文案都在上游逐字存在，测试也只断言前缀。
/// </para>
/// </remarks>
internal sealed class PromptLayer : IScopeLayer
{
    /// <summary>造一层，并把它自己的重名诊断绑到给定的作用域上。</summary>
    /// <param name="scope">这一层所属的作用域；<see langword="null"/> 表示全局层。</param>
    public PromptLayer(object? scope)
    {
        Sections = new NamedEntries<PromptSection>(name => Duplicate("prompt section", name, scope));
        Contexts = new NamedEntries<PromptContext>(name => Duplicate("prompt context", name, scope));
        Variables = new NamedEntries<VariableProvider>(name => Duplicate("prompt variable", name, scope));
    }

    /// <summary>按名字索引的分区表。</summary>
    public NamedEntries<PromptSection> Sections { get; }

    /// <summary>按名字索引的运行时上下文表。</summary>
    public NamedEntries<PromptContext> Contexts { get; }

    /// <summary>匿名抑制器：只要这一层里还有一个活的，可选运行时上下文就不进装配。</summary>
    public AnonymousEntries<bool> RuntimeContextSuppressors { get; } = new();

    /// <summary>匿名工具提供者。</summary>
    public AnonymousEntries<ToolProvider> ToolProviders { get; } = new();

    /// <summary>按名字索引的变量表。</summary>
    public NamedEntries<VariableProvider> Variables { get; }

    /// <inheritdoc />
    public bool IsEmpty() =>
        Sections.IsEmpty
        && Contexts.IsEmpty
        && RuntimeContextSuppressors.IsEmpty
        && ToolProviders.IsEmpty
        && Variables.IsEmpty;

    private static Exception Duplicate(string what, string name, object? scope) =>
        new InvalidOperationException(scope is null
            ? $"{what} \"{name}\" is already registered (for a per-agent override, register through that agent's `agent.ctx` instead)"
            : $"{what} \"{name}\" is already registered in this scope");
}
