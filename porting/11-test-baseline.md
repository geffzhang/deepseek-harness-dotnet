# 测试基线（逐工程）

由 `for p in test/*/*.csproj; do dotnet test "$p" --no-build` 逐工程串行实测得到。
**口径**：只认每个工程自己的 `已通过!` / `失败!` 汇总行；合计 = 各工程 `通过` 相加。
**glob 必须用 `test/*/*.csproj`**（`*.Tests.csproj` 会漏 `Dsh.TestSupport.SessionSnapshot`，§85）。
**为什么逐工程记**：只看合计发现不了"某个工程少了若干条"（2026-10-25 在这上面绕过两轮）。
⚠️ **`Dsh.Llm.Tests` 会报残缺汇总**：§129 批量跑报 **77**、§130 报 **81**、§138 报 **83**，单独重跑都是 **96**。条数与下表不符就单独重跑该工程。§130 那次还把 `Dsh.Session.Tests` 卡到 15 分钟超时（同一个挂起家族，单独跑 264 ms 全绿）。§138 那次更直接：批量跑里这个工程跑了 **37 分钟**（单核 100%，`CPU 1738s / 墙钟 2200s`），掐掉进程后它才吐出一行「83 通过、197 ms」——**残缺汇总的"持续时间"也一起残缺**，看到 197 ms 就别信那个数。单独重跑 9 秒 96 通过。**这一条仍未查明根因**，只知道症状稳定在"批量跑"这一侧。
⚠️ **同一族还有 `Dsh.Session.Tests`**：§130 卡过一次，§140 又卡了一次（批量串行里 10 分钟没有汇总行，掐掉后单独跑 312 通过 / 255 ms），§145 报 **289 / 904 秒**（单独 312 / 11 秒）。两个工程都按"批量跑出怪数就单独重跑"处理，别在批量输出上找根因。**这个家族不出事的轮次也是随机的**：§145 那一轮 `Llm` 与 `Loader` 都正常给了全数，只有 `Session` 塌了；§146 反过来——`Session` 正常，`Loader` 报 71 / 904 秒。

| 通过 | 跳过 | 工程 |
|---:|---:|---|
| 96 | 0 | `Dsh.Ai.ChatClient.Tests` |
| 221 | 0 | `Dsh.Ai.DeepSeek.Tests` |
| 54 | 0 | `Dsh.Ai.Retry.Tests` |
| 231 | 0 | `Dsh.Ai.Tests` |
| 32 | 2 | `Dsh.AtomicWrite.Tests`（§144：`packages/util/atomic-write` 的 `writeFileAtomic` ＋ `withFileLock`；上游 28 条 `it` / 36 次执行 → 8 ＋ 23 次，另补 5 条自有。跳过 2 条：符号链接创建权限、Windows 上真探针判不了「进程真退出」） |
| 92 | 1 | `Dsh.Boot.AppBoot.Tests`（§141：`app-boot` 的 profile 文件层；上游 `profile.spec.ts` 的 6 次执行 ＋ 18 条自有。§143：兼容性判定 35 条——`PluginCompatibilityTests` 27 ＋ `ProfileCompatibilityTests` 8。§145：豁免写侧 7 条——上游 4 条 `it` ＋ 3 条自有。§146：装载层 16 次执行——上游 `loadProfile` 12 ＋ `removeLinkProjections` 3，另拆一条；跳过 1 条是链接投影那半（用的是 `Directory.CreateSymbolicLink`，静默空转；§147 起同一工程的链接判据改走 junction，那条还没换）。§147：包表层 11 次执行——上游属 `profile.ts` 的 5 次对 4 次 ＋ `describe('loadProfile')` 的 `it.each` 搬「包表」那半 5 次 ＋ 2 条自有） |
| 26 | 0 | `Dsh.Boot.Cmdline.Tests`（§135：`packages/boot/cmdline` 三个自由函数的等价物 ＋ 两条接缝） |
| 444 | 0 | `Dsh.Cmdline.Tests`（442 条上游实跑语料，每条一行理论用例 ＋ 2 条跨语料用例） |
| 15 | 0 | `Dsh.Cli.Tests`（§137：`apps/cli` 的 `process-shutdown`；上游 9 条 `it` → 10 条 ＋ 5 条自有） |
| 95 | 0 | `Dsh.Config.Tests`（§138 `ConfigDump` 9 条；§139 `PatchDocument` 14 条；§140 `C179` 8 条；§141 `JsonConfig` 5 条；§143 `JsonConfig.Dump(null)` 1 条） |
| 54 | 0 | `Dsh.Cordis.Tests` |
| 51 | 0 | `Dsh.Cosmokit.Tests` |
| 25 | 1 | `Dsh.HomePaths.Tests`（§136：`packages/util/home-paths`；跳过 1 条是本机建不了符号链接，见下） |
| 96 | 0 | `Dsh.Llm.Tests`（批量跑曾报 77 / 81 / 83 / 93 / **76**，单独重跑都是 96） |
| 72 | 0 | `Dsh.Loader.Tests`（§144 那次批量跑报 **70** 并挂住 681 秒，单独重跑 72 / 9 秒） |
| 71 | 0 | `Dsh.Schema.Tests` |
| 22 | 0 | `Dsh.Scope.Tests` |
| 373 | 0 | `Dsh.Semver.Tests`（§142：SemVer 子集；期望值由真 `semver@7.8.5` 算出的对照表，脚本入库） |
| 54 | 0 | `Dsh.Session.Format.Catalog.Tests` |
| 69 | 0 | `Dsh.Session.Format.Tests` |
| 58 | 0 | `Dsh.Session.Format.V0ToV1.Tests` |
| 60 | 0 | `Dsh.Session.Format.V1ToV2.Tests` |
| 483 | 0 | `Dsh.Session.Format.V2ToV3.Tests` |
| 423 | 0 | `Dsh.Session.Format.V3ToV4.Tests` |
| 163 | 0 | `Dsh.Session.Json.Tests` |
| 374 | 0 | `Dsh.Session.Persistence.Jsonl.Tests` |
| 20 | 0 | `Dsh.Session.Persistence.Tests` |
| 312 | 0 | `Dsh.Session.Tests` |
| — | — | `Dsh.TestSupport.SessionFormatFixtures`（非测试工程，无汇总行） |
| — | — | `Dsh.TestSupport.LeaseHolder`（非测试工程：跨进程 e2e 的持锁夹具，§130） |
| 7 | 0 | `Dsh.TestSupport.SessionSnapshot` |
| 149 | 0 | `Dsh.TestSupport.Tests` |
| — | — | `Dsh.TestSupport`（非测试工程，无汇总行） |

**合计**：30 个测试工程，**4231 通过 / 4 跳过 / 0 失败**（总计 4235）。

记录时间：2026-10-26（第 25 次刷新）。相对第 24 次：**只动一个工程**——`Boot.AppBoot` 81→92（§147 的包表层：7 个方法 / 11 次执行）。**第 25 次是一次完整重跑**：30 个测试工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **4214**、`失败!` 行 0 条、`跳过` 合计 4；其中**两个工程报了残缺汇总**（同一家族，这一轮同时闹两个）：`Dsh.Llm.Tests` 报 **91 / 903 秒**、`Dsh.Session.Tests` 报 **289 / 904 秒**（自报持续时间分别 195 ms / 221 ms）。各自单独重跑 → `Llm` **96 / 11 秒**、`Session` **312 / 251 ms**。**4214 + 5 + 23 = 4242 通过**，加 4 条跳过 = **4,246 总计**。除这两个以外每个工程的条数都与第 24 次逐位一致。

记录时间：2026-10-26（第 24 次刷新）。相对第 23 次：**只动一个工程**——`Dsh.Boot.AppBoot.Tests` 66→**82**（81 通过 / 1 跳过，§146 的 profile 装载层 16 次执行），其余 29 个工程条数与第 23 次**逐位一致**。完整重跑：33 个 `test/*/*.csproj` 减去 3 个非测试工程＝30 个，全部 `--no-build` 逐工程串行跑过。
**「批量跑残缺汇总」这次换了个人**：`Dsh.Loader.Tests` 报 **71 / 904 秒**（自报「持续时间 160 ms」），单独重跑 **72 / 11 秒**；而第 23 次闹过的 `Dsh.Session.Tests` 这次给了全数 **312 / 11 秒**。脚本自己的 `通过合计` 是 **4230**，加上那一个工程差的 1 条才是 4231。三个成员（`Llm` / `Session` / `Loader`）到现在为止**没有一轮是三个一起闹**，也没有一轮能预测谁闹 —— 闸门只能是逐工程比条数。

记录时间：2026-10-26（第 23 次刷新）。相对第 22 次：**只动一个工程**——`Dsh.Boot.AppBoot.Tests` 59→**66**（§145 的 `setProfileVersionExemption` 写侧 7 条），其余 29 个工程条数与第 22 次**逐位一致**。完整重跑：33 个 `test/*/*.csproj` 减去 3 个非测试工程＝30 个，全部 `--no-build` 逐工程串行跑过。
**「批量跑残缺汇总」这次只来了一位，而且换了一个**：`Dsh.Session.Tests` 批量跑给 **289**（**904 秒**，自报「持续时间 239 ms」），单独重跑 **312 / 11 秒**；而第 22 次闹过的 `Dsh.Llm.Tests`（96 / 11 秒）与 `Dsh.Loader.Tests`（72 / 11 秒）这次都正常给了全数。**所以"上一轮没出事"不能当下一轮的通行证**——闸门仍只能是逐工程比条数：脚本自己的 `通过合计` 打出来是 **4193**，比基线少 **23**，差额全部来自那一个工程。

记录时间：2026-10-26（第 22 次刷新）。相对第 21 次：**新增一个测试工程** `Dsh.AtomicWrite.Tests`（**32 通过 / 2 跳过 / 34 总计**，§144 的 `@deepseek-ai/dsh-atomic-write`），其余 29 个工程条数与第 21 次**逐位一致**。完整重跑：`test/*/*.csproj` 共 33 个，减去 3 个非测试工程＝30 个，全部 `--no-build` 逐工程串行跑过。
**这一轮「批量跑残缺汇总」家族多了一个成员，而且症状扩展了**：`Dsh.Llm.Tests` 批量跑给 **76**（905 秒），`Dsh.Loader.Tests` 批量跑给 **70**（681 秒——而且要等我手动 `taskkill` 掉那个 `Dsh.Loader.Tests.exe` 之后它才吐汇总行），两个单独重跑都是 96 / 72、**各 9 秒**。到目前为止这个家族的成员是 `Llm` / `Session` / `Loader`，共同症状是「无失败 ＋ 条数偏少 ＋ 耗时几百秒 ＋ 自报持续时间十几毫秒」，**只看 `失败: 0` 一定会放过去**。所以闸门只有一个：**每个工程的条数与上一张表逐位比，不等就单独重跑那一个**。
⚠️ `Dsh.Loader.Tests` 那次顺手验证了第 21 次记的那条：`timeout 900` 到点只杀 `dotnet`，`.Tests.exe` 孙进程仍握着 `out=$(...)` 的管道。手动 `taskkill /F /PID <那个 .Tests.exe>` 之后汇总行立刻出现——所以 681 秒是「我掐掉它的时刻」，不是它自己算出来的。

记录时间：2026-10-26（第 21 次刷新）。相对第 20 次：**没有新增工程**，`Dsh.Boot.AppBoot.Tests` 24→**59**（§143 兼容性判定 35 条），`Dsh.Config.Tests` 94→**95**（`JsonConfig.Dump(null)`，`C184`），其余 27 个工程条数与第 20 次**逐位一致**。**这一轮把那个「残缺汇总」家族的两条通道都撞上了，两条都必须单独重跑才对得上**：`Dsh.Llm.Tests` 批量跑给 **93**（基线与单独重跑都是 **96**，耗时 **907 秒**）；`Dsh.Session.Tests` 批量跑给 **289**（基线与单独重跑都是 **312**，耗时 **932 秒**，自报「持续时间 234 ms」——残缺汇总连持续时间一起残缺）。两次都是「无失败、条数偏少」，只看 `失败: 0` 会直接放过去。**下一次别再用「总数对不对」当唯一闸门**：`Dsh.Llm.Tests` 与 `Dsh.Session.Tests` 的条数要和上表**逐位**比，不等就单独重跑。

⚠️ 顺带记一条真踩到的坑：`timeout 900 dotnet test ...` **杀不掉挂住的测试进程**。xunit v3 的测试工程本身就是可执行文件（`Dsh.Session.Tests.exe`），`dotnet` 被 SIGTERM 之后孙进程仍然握着 stdout 管道，于是 `out=$(...)` 的命令替换**永远等不完**——外面看到的是「脚本卡死」，里面早就没有 `dotnet` 了。这次 `Dsh.Session.Tests` 自己撑到 932 秒才吐汇总，正好躲过；下次要么用 `--logger trx` 落盘异步收结果，要么在 `timeout` 之外**显式 `taskkill` 那个 `.Tests.exe`**。

记录时间：2026-10-26（第 20 次刷新）。相对第 19 次：**新增一个测试工程** `Dsh.Semver.Tests`（**373** 条，§142 的 B4.7 SemVer 子集），其余 28 个工程条数与第 19 次**逐位一致**。**第 20 次是完整重跑**：`test/*/*.csproj` 共 30 个，减去 3 个非测试工程（`Dsh.TestSupport` / `.SessionFormatFixtures` / `.LeaseHolder`）＝ 29 个，全部 `--no-build` 逐工程串行跑过；`已通过!` 行逐行相加 **4141**、`^失败!` 行 **0** 条、`已跳过:` 相加 **1**、`总计:` 相加 **4142**。这次 `Dsh.Llm.Tests` 与 `Dsh.Session.Tests` 都正常（96 / 312），没有复现前面几次的挂死。`dotnet build Dsh.slnx` 0 警告 0 错误。

记录时间：2026-10-26（第 19 次刷新）。相对第 18 次：**新增一个测试工程** `Dsh.Boot.AppBoot.Tests`（24 条，§141 的 B4.6 profile 文件层），`Dsh.Config.Tests` 89→**94**（`JsonConfig` 5 条，§141 的 `C180`），其余 26 个工程条数与第 18 次**逐位一致**。**第 19 次是一次完整重跑**：28 个测试工程（`test/*/*.csproj` 共 30 个，减去 3 个非测试工程）全部 `--no-build` 逐工程串行跑过，`已通过!` 行逐行相加 **3768**、`^失败!` 行 **0** 条、`已跳过:` 相加 **1**、`总计:` 相加 **3769**。这次给每个工程加了 **150 秒 `timeout`**，`Dsh.Session.Tests` 表现正常（312 通过 / 237 ms，没有出现 §140 那次的挂死）。`dotnet build Dsh.slnx` 0 警告 0 错误。

记录时间：2026-10-26（第 18 次刷新）。相对第 17 次：**只动一个工程**——`Dsh.Config.Tests` 81→**89**（§140 的 `B4.5a`：`C179` 收口，7 条 `EntryPatcher` ＋ 1 条 `PatchDocument` 端到端），其余 26 个工程条数与第 17 次**逐位一致**。**第 18 次是"批量 + 单独重跑"两段拼出来的**（与第 7/8 次同口径）：`Dsh.Session.Tests` 在批量串行里**又挂住**——前 24 个工程跑完后，它卡了 **10 分钟**没有汇总行，掐掉后单独跑 **312 通过 / 255 ms**（§130 同族；这次连 `Dsh.Llm.Tests` 都正常报了 96，所以挂的是这一个）。前 24 个工程 `已通过!` 逐行相加 **3271**（96 221 54 231 26 15 444 89 54 51 25 96 72 71 22 54 69 58 60 483 423 163 374 20），加单独重跑的 `Session` 312 ＋ `SessionSnapshot` 7 ＋ `TestSupport.Tests` 149 = **3739**；`^失败!` 行 **0** 条、`已跳过:` 相加 **1**、`总计:` 相加 **3740**。`dotnet build Dsh.slnx` 0 警告 0 错误。

⚠️ 中途一次**自己造的假数字**（留作标本）：批量跑的输出是分两次读回来的，第二次的工具返回值里写着 `chars=0-3004`——这是**输出的字符数**，我把它当成了"前 24 个工程的合计"，于是算出 3004+312+7+149=3472，与 3739 差 267，白查了一轮。合计只能从 `已通过!` 行逐行相加得来：不能靠眼睛估（同族：§134 的"条数 26 vs 32"），尤其不能把**工具输出的字符数**当成和。

记录时间：2026-10-26（第 17 次刷新）。相对第 16 次：**只动一个工程**——`Dsh.Config.Tests` 67→**81**（§139 的 B4.5 `app-boot` 补丁文件层：`PatchDocument` 上游 8 次执行 ＋ 6 条自有），其余 26 个工程条数与第 16 次**逐位一致**。**第 17 次是一次完整重跑**：27 个工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **3731**、`^失败!` 行 **0** 条、`已跳过:` 相加 **1**、`总计:` 相加 **3732**（`Dsh.Llm.Tests` 本次批量跑报 **96**，没有出现残缺汇总——第 16 次那次挂 37 分钟是偶发，见头注）。`dotnet build Dsh.slnx` 0 警告 0 错误。

⚠️ 同时**更正第 14 次的一句口径**：`05-roadmap.md` §136 结尾写成"26 个测试工程 / 3,694 通过 / 1 跳过"，多算了一条——3,694 是**总计**，通过是 **3,693**。本文件第 14 次的合计行是对的（"3693 通过 / 1 跳过（总计 3694）"），错的是那处转述。

记录时间：2026-10-26（第 14 次刷新）。相对第 13 次：**新增一个测试工程** `Dsh.HomePaths.Tests`（26 条，§136 的 B4.2 `packages/util/home-paths`），其余 25 个工程条数与第 13 次**逐位一致**。**第 14 次是一次完整重跑**：26 个工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **3693**、`^失败!` 行 **0** 条、`已跳过:` 相加 **1**、`总计:` 相加 **3694**（`Dsh.Llm.Tests` 本次批量跑就报 **96**，没有出现残缺汇总）。`dotnet build Dsh.slnx` 0 警告 0 错误。

⚠️ 唯一的 1 条跳过：`ResolvesAnAliasedAncestorToItsTarget`（`WatchPathTests`）。本机没有 `SeCreateSymbolicLinkPrivilege`，`Directory.CreateSymbolicLink` **不抛异常但什么也没创建**，用例先 `Directory.Exists` 确认链接真的存在，不成立就 `Assert.Skip` 并附原因。这不是"没写判据"，是**这条判据在本机无法成立**；有链接权限的机器上它会真跑。相应地 §136 的变异 M9（把 `ResolveLinkTarget` 换成"不解析"）在本机**故意报绿**——脚本里写明理由，不当成"变异没引起红灯"。

记录时间：2026-10-26（第 13 次刷新）。相对第 12 次：**新增一个测试工程** `Dsh.Boot.Cmdline.Tests`（26 条，§135 的 B4.1b `packages/boot/cmdline`），其余 24 个工程条数与第 12 次**逐位一致**。**第 13 次是一次完整重跑**：25 个工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **3668**、`^失败!` 行 **0** 条、`已跳过:` 相加 **0**（`Dsh.Llm.Tests` 本次批量跑就报 **96**，没有出现残缺汇总）。`dotnet build Dsh.slnx` 0 警告 0 错误。

⚠️ 本次重跑前踩到一个会伪造结论的坑：变异脚本用 `shutil.copy2` 还原源码会**保留旧 mtime**，`.cs` 比 `bin/` 产物还旧 → MSBuild 跳过编译 → "还原后仍红"。凡是用脚本改源码的地方，还原后必须 `os.utime` 或 `touch`。

记录时间：2026-10-26（第 12 次刷新）。相对第 11 次：**新增一个测试工程** `Dsh.Cmdline.Tests`（444 条，§134 的 B4.1a 启动器参数解析），其余 23 个工程条数与第 11 次逐位一致（`Session` 312 / `Ai` 231 / `Json` 163 / `Catalog` 54 / `Jsonl` 374 / `Llm` 96 …）。**第 12 次是一次完整重跑**：24 个工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **3642**、`失败!` 行 **0** 条、`已跳过:` 相加 **0**（`Dsh.Llm.Tests` 本次单独跑报 **96**，没有出现残缺汇总）。`dotnet build Dsh.slnx` 0 警告 0 错误。

记录时间：2026-10-26（第 11 次刷新）。相对第 10 次：**只动一个工程**——`Session` 308→312（§133 的 `C115` 三处深拷贝：replay envelope / tool schema / stream records / `ContentBlock` 守清单）。**第 11 次也是一次完整重跑**：23 个工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **3198**、`失败!` 行 0 条；除 `Session` 外每个工程的条数都与本文件第 10 次记录逐位一致（`Ai` 231 / `Json` 163 / `Catalog` 54 / `Jsonl` 374 / `Llm` 96 等），所以不需要单独重跑任何工程。

记录时间：2026-10-26（第 10 次刷新）。相对第 9 次：`Ai` 227→231（`ContextSummaryTests` 4 条）、
`Session` 307→308（`sections` 脱钩 1 条）、`Json` 149→163（`form` 面 14 条）、`Catalog` 53→54。
**第 10 次是一次完整重跑**：23 个工程全部 `--no-build` 串行跑过（合计 **3189**）；随后 `Dsh.Ai` 又加了
`ContextSummaries.Bound` 与 `DetachSource` 的 sections 脱钩（+4 与 +1），重建后单独复跑
`Ai` 231 / `Session` 308 / `Json` 163 / `Catalog` 54 / `Jsonl` 374 五项全绿，**3189 + 5 = 3194**。

记录时间：2026-10-26（第 9 次刷新）。相对第 8 次：**只动一个工程**——`Catalog` 49→53
（§131 两条差集用例 + 两条 tripwire），其余 22 个工程未重跑（本次改动只有
`SessionFormatCatalogAssembly` 的两个位置实参变命名实参并交换，消费者只有
`Catalog.Tests` 与 `Persistence.Jsonl.Tests`，两者都实测过：**53 / 374 全绿**，
`SessionSnapshot` 7 条也实测全绿）。**合计是"第 8 次实测总数 + 本次实测增量"**，
不是又一次全仓重跑——口径与第 7/8 次一致（那两次也是"批量 + 单独重跑"拼接）。

记录时间：2026-10-26（第 8 次刷新）。相对第 7 次：`Jsonl` 373→374（§130 跨进程 e2e），
并新增非测试工程 `Dsh.TestSupport.LeaseHolder`（不进条数）。第 7 次（2026-10-25）相对第 6 次：
`Dsh.Session` 302→307（§129）、`Cordis` 52→54（§123/§128）、`Catalog` 45→49（§117–§120）、
`Jsonl` 372→373（§122）、`SessionSnapshot` 6→7（§128）。

**第 8 次的实测过程**（留证，因为合计是"批量 + 单独重跑"两段拼出来的）：
批量串行跑完 20 个工程合计 **2692**（其中 `Llm` 报 81）；`Dsh.Session.Tests` 挂到超时被掐；
单独重跑这三个 → `Session` 307 + `SessionSnapshot` 7 + `TestSupport.Tests` 149 = **463**，
`Llm` 单独跑 **96**（+15）。**2692 + 15 + 463 = 3170**。
