namespace Dsh.Tools;

using Dsh.Infra;

/// <summary>
/// 工作目录服务的接缝：只开 <c>run_code</c> 真正用到的那一格（上游
/// <c>workingDirectory</c> 服务的 <c>ensure(agent, signal)</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么只开一格，而不是把上游那三格照抄。</b> 上游那个服务是
/// <c>{ defaultDirectory, get(session), ensure(agent, signal) }</c>，但 <c>core/tools</c>
/// 全文只读 <c>ensure</c> 一次（`index.ts` 第 949–956 行）。另两格属于那个服务自己的包：
/// 在这里照抄，等于把"默认目录怎么算"和"会话 header 的 cwd 怎么取"两件事的**第二个答案**
/// 写进工具层，而这两件事在本仓已经有归属（<c>PtcRunRequest.Cwd</c>、会话 header）。
/// </para>
/// <para>
/// <b>声明在这一层，因为消费方是这一层。</b> 依赖方向必须是"服务 → 工具"，所以接口住在
/// <c>Dsh.Tools</c>，将来的工作目录包实现它（同 <see cref="IToolApprovalSeam"/> 的处置，
/// `C309`）。服务名是 <see cref="ToolRuntime.WorkingDirectoryServiceName"/>——**沿用上游那个
/// 字面量**，于是外面按名字注册的东西在这里天然接得上。
/// </para>
/// <para>
/// <b>它现在没有生产消费者，这是故意的。</b> 唯一那个消费者是 `run_code` 桥（B3.9h）。
/// 桥的入参必须先存在，否则桥写出来的时候会顺手发明一个 cwd 来源——那正是 §208
/// 要求"在 B3.9f 定下来"的那一格。
/// </para>
/// </remarks>
public interface IWorkingDirectorySeam
{
    /// <summary>取出这个主体的工作目录，**并确保它存在**。</summary>
    /// <param name="agent">发起这次程序运行的代理（作用域键，也就是目录状态的归属者）。</param>
    /// <param name="signal">这次程序运行的信号；取消时应当尽快返回。</param>
    /// <returns>一个已存在的绝对目录。</returns>
    /// <remarks>
    /// <b>"确保"是这一格名字的全部内容。</b> 上游服务在返回前会把目录建出来（磁盘上的
    /// 默认值、或会话 header 记着的那个），所以调用方拿到它之后可以直接在里面跑程序，
    /// 不需要再判一次存在性。实现若返回一个不存在的路径，`run_code` 会在启动子进程那一刻
    /// 以一条与目录无关的错误失败——所以本仓的判据钉的是"问到了同一个对象、同一个信号"，
    /// 而不是替实现去保证目录真的存在。
    /// </remarks>
    Task<string> EnsureAsync(object agent, AbortSignal signal);
}

/// <summary>
/// 把工作目录变更通知投回代理的接缝（上游 <c>commit</c> 里的 <c>agent.inject</c>）。
/// </summary>
/// <remarks>
/// <b>和 <see cref="IWorkingDirectorySeam"/> 同一个服务名、另一个窄接口。</b> 工具层只认识
/// <c>object</c> 作用域键，不能引用代理类型；投法由宿主侧的适配层决定。缺席时不强求——
/// 没有接缝的部署仍能读写目录，只是模型收不到那句通知。
/// </remarks>
public interface IWorkingDirectoryNoticeSeam
{
    /// <summary>把一句目录变更通知投给这个代理。</summary>
    void Notify(object agent, string text);
}
