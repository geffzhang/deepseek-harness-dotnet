// 两个进程同时替换同一个 profile 的竞争进程（上游
// apps/cli/tests/fixtures/initialize-profile-from-default.ts 的等价物）。
//
// 用法：Dsh.TestSupport.ProfileInitRacer <home> <name> <source> <ready> <gate>
//
// 时序是契约：先把 ready 标记写下来（父进程据此知道"两个子进程都起来了"），
// 再等 gate 文件（父进程用它把两边同时放行）。没有这个闸门，两个子进程会是
// 先后执行，那条"并发"判据就退化成"跑两遍"。

using Dsh.Cli;

const int ReadyTimeoutSeconds = 30;
const int PollMilliseconds = 20;

if (args.Length != 5)
{
    Console.Error.WriteLine("usage: Dsh.TestSupport.ProfileInitRacer <home> <name> <source> <ready> <gate>");
    return 2;
}

var (home, name, source, ready, gate) = (args[0], args[1], args[2], args[3], args[4]);

File.WriteAllText(ready, string.Empty);

var deadline = DateTime.UtcNow.AddSeconds(ReadyTimeoutSeconds);
while (!File.Exists(gate))
{
    if (DateTime.UtcNow >= deadline)
    {
        Console.Error.WriteLine($"profile initialization fixture timed out waiting for {gate}");
        return 3;
    }

    Thread.Sleep(PollMilliseconds);
}

// 不捕获异常：失败的那一个进程要把产品的消息原样打到 stderr 上，
// 父进程正是靠这段文字分辨"它输给了并发"还是"它坏在别处"。
ProfileBoot.InitializeProfileFromDefault(name, source, home);
return 0;
