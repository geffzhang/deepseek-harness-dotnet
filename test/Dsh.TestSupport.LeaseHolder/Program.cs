using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Persistence;
using Dsh.Session.Persistence.Jsonl;

// 跨进程 e2e 的持锁进程。用法：LeaseHolder <root> <sessionId>
//
// 做四件事，顺序就是契约：
//   ① 用**产品自己的服务**在 <root> 上创建一个会话；
//   ② 写下两条事件（seq 0 / 1），让父进程的读侧有确切的内容可断言；
//   ③ FlushAsync —— 唯一承诺"物化、别的进程能看见"的操作；
//   ④ 打印 holding 并**永远不关闭句柄**，直到父进程把它杀掉。
//
// ④ 是整条用例的骨架：写锁只能由"进程还活着且句柄还开着"维持，
// 于是"父进程拿不到"与"杀掉之后立刻拿到"两件事才都归因到同一把锁。

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: LeaseHolder <root> <sessionId>");
    return 2;
}

var header = new SessionHeader
{
    Id = new SessionId(args[1]),
    CreatedAt = 1_000,
    Cwd = "/work",
    IsSeeded = false,
};

var service = new JsonlSessionService(
    JsonlPhysicalFileSystem.Instance,
    args[0],
    JsonlCompression.None,
    new HolderFormatAdapter());

var handle = await service.CreateAsync(header);
await handle.AppendAsync(
[
    new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 1 },
    new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
]);
// 耐久/物化屏障。**实测它在这条用例里目前不承重**：把它去掉，父进程照样读到 [0, 1]
// ——这个后端的 append 落定就会物化。仍然留着有明确理由：
// `ISessionHandle.AppendAsync` 的契约允许"后端在 Append 背后缓冲或攒批物理写"，
// 那时跨进程可见性只能由 flush 承诺，而"靠 append 顺带物化"是一个可以合法改变的实现细节。
await handle.FlushAsync();

// 父进程等的是**这一行**，不是一段时间：靠 Sleep 猜时间会变成一个偶发用例。
Console.Out.WriteLine("holding");
Console.Out.Flush();

await Task.Delay(Timeout.Infinite);
return 0;

/// <summary>把后端自己的 JSONL 框架接到格式目录上——与生产调用方将来要做的是同一件事。</summary>
/// <remarks>
/// <b>这不是"第三份实现"，是同一个接缝的第三个调用方。</b>
/// <see cref="IJsonlGenerationFormatAdapter"/> 由**创建后端的人**提供（`Dsh.Session.Persistence.Jsonl`
/// 自己不选格式），生产接线（B4 的装载器）尚未移植，所以这里照测试侧那份写一遍。
/// 两份都在同一次会话格式变更里改；它只有四个转发方法，没有可腐化的判断逻辑。
/// 子会话目录用空的显式声明——holder 建的会话没有子会话，而"空数组"就是那句话。
/// </remarks>
internal sealed class HolderFormatAdapter : IJsonlGenerationFormatAdapter
{
    public int CurrentVersion { get; } = (int)SessionFormatCatalogAssembly.Catalog.CurrentVersion;

    public ISessionFormatRestore CreateRestore(SessionJsonValue header) =>
        ChildrenCatalog.Create([]).CreateRestore(
            header,
            new SessionFormatRestoreOptions(
                SessionFormatRecovery.Recoverable,
                SessionFormatValidation.Transformed));

    public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
        SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(header, inheritedEventCount);

    public SessionJsonValue EncodeEvent(SessionFormatEvent @event) =>
        SessionFormatCatalogAssembly.Catalog.EncodeCurrentEvent(@event);
}
