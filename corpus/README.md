# 差分语料

命名：`<case>.input.json` / `<case>.expected.json`。

- 输入约定：文件里的 `payload` 键会被序列化后送入被测程序 stdin；没有 `payload` 则整个文件原样送入
- `.expected.json` 只能由参照实现生成：`diff_corpus.py record`
- 每条语料的名字要说明它在守什么
- 参照实现升级时先重录、再逐条看差异决策，不要一把 `--update` 全过

## 纪律

1. **禁止手写 `.expected.json`。** 手写的那一刻它就不再是语料，而是一条断言——那就该写成测试。
2. **禁止对会话 JSONL 用 `--json-canonical`。** 该开关按 JSON 语义比较、忽略键顺序，而会话信封的**字段顺序本身是契约**（见 `S002` / `C013`）。用它会让真实缺陷静默通过。
3. 语料只覆盖**可观察输出**：返回值、事件序列、错误文案、序列化字节。
4. `.input.json` 里的 `note` 必须写清"这条语料在守什么"，否则半年后没人敢改。

## 语料清单（15 条：**11 条已录** / 4 条待录 / 1 条无法录制）

| 语料 | 守护的行为 | 录制来源 | 状态 |
|---|---|---|---|
| `llm-text-stream` | 纯文本流的 chunk 序列与最终消息 | 上游 `assembler.spec` + `stream-json.expected.jsonl` | 待录 |
| `llm-reasoning-stream` | reasoning 增量与 `reasoning_content` 提取位置 | `headless-profile/reasoning.stderr.expected.txt` | 待录 |
| `llm-tool-call-stream` | 工具调用参数边生成边解析 | `goal-tools/stream-json.expected.jsonl` | 待录 |
| `llm-truncated-tool-call` | 截断时半截 JSON **不得执行**，全部返回错误 | 需上游构造 | 待录 |
| `session-roundtrip` | 事件写入→读出，字节与语义双向一致 | `Dsh.Corpus roundtrip` | **已录**（§618） |
| `session-unknown-required-event` | 未知必需事件 → 拒绝解释整份日志 | `current-event-admission.spec.ts` | **已录**（§615） |
| `session-unknown-ignorable-event` | `ignorable` 事件 → 跳过但保留 | 同上 | **已录**（§615） |
| `session-tail-corruption` | 尾部半条记录 → 丢弃尾部并报告，不猜 | `Dsh.Corpus tail-corruption` | **已录**（§617） |
| `session-fork-resume` | 分叉点与恢复位置（边界切在**未闭合**回合里 ⇒ 必须补 `forked turn/end`） | `Dsh.Corpus fork` | **已录**（§619） |
| `config-dump-profile` | **完整 `--dump-config` 链路**（装载 → 收层 → 渲染）：`inject` 数组形态、`!!js` 引号、嵌套序列缩进、长值折行、`config`/`disabled` 键序、制表符转义 | 参照实现 `runDumpConfig`（空 bundles ＋ 用户层补丁，**不依赖 node_modules**） | **已录**（§635） |
| `config-dump-web` | `--dump-config` 完整插件树文本（行序、缩进、id 排序） | ⚠️ **上游无 `web` profile**（只有 `acp` 与 `headless`） | **无法录制**（不是待办：上游根本没有这个 profile） |
| `config-dump-insert-absolute` | insert 新增行，插件名用绝对 file URL；守「插入行来源是插入层」 | 参照实现 `renderConfigDump` | **已录**（§541，新增） |
| `config-patch-precedence` | 四层 patch 覆盖优先级 | 上游 `app-boot` 测试 | **已录**（§541） |
| `stdio-bom-leading` | 流首 UTF-8 BOM 剥离（`E001`） | `Dsh.Corpus leading-bom` | **已录**（§616） |
| `bom-split-across-chunks` | BOM 跨 chunk（首 chunk 仅 `0xEF`）（`E001`） | `Dsh.Corpus leading-bom` ＋ `chunk:1` | **已录**（§616） |

> **§635 现状**：11 条已录。剩下 4 条 `llm-*` 卡在**宿主接线**（缺 stream-json 外层信封 ＋ 需真实 LLM 调用），
> `config-dump-web` **无法录制**（上游只有 `acp` 与 `headless`，没有 `web` profile）。
> **`config-dump-headless` 已由 `config-dump-profile` 替代** —— 后者用空 bundles 让语料自包含，
> 代价是不覆盖「bundle 包解析与 bundle 层 label（包名）」那一层；要录真 headless
> 得先决定「语料怎么携带 bundle 包」。详见 `porting/15-corpus-status.md` 的 §632–§635 段。
>
> BOM 两条是必录项：`difference-catalog` 里排名第 2 的高频事故，且 .NET `Decoder` 与 WHATWG `TextDecoder` 行为不同。

## 全量验收（§636：一次验完 11 条）

本仓语料分四类，**每类要不同的被测程序** ⇒ 用可重复的 `--programs` 前缀分派
（`diff_corpus.py` 的 `resolve_program`，最长前缀赢）：

```bash
EXE=./src/Dsh.Corpus/bin/Debug/net11.0/Dsh.Corpus.exe
python porting/scripts/diff_corpus.py verify --dir corpus \
  --programs "session-roundtrip=$EXE roundtrip" \
  --programs "session-tail-corruption=$EXE tail-corruption" \
  --programs "session-fork=$EXE fork" \
  --programs "session-unknown=$EXE session-event" \
  --programs "stdio-bom-leading=$EXE leading-bom" \
  --programs "bom-split-across-chunks=$EXE leading-bom" \
  --programs "config-dump-profile=python porting/scripts/verify_config_dump_chain.py"
```

⚠️ **§644 修正：config 系三条的 verify 此前是空转的。**
`record_config_dump*.py` 驱动的是**上游参照实现**——verify 的 RHS 指回期望的生成方
就是「上游对上游」，恒真。真正的跨实现比对一直在测试工程里
（`RunDumpConfigCorpusTests` 每次跑批）。现在 `config-dump-profile` 的 RHS 换成
`verify_config_dump_chain.py`（造布局 → 调 `Dsh.Corpus run-dump-config` → 归一化），
**verify 里第一次发生本仓 vs 参照实现的逐字节比对**。
另外两条（`insert-absolute`／`patch-precedence`）走 `renderConfigDump` 纯函数，
本仓侧尚无对应入口（`Dsh.Corpus` 没有 render 模式），它们的 RHS 仍指上游脚本＝空转，
如实记进 `C231` 之外的新账（见 §644）；修法是给 `Dsh.Corpus` 增一个渲染模式。

**实测：通过 11 / 失败 0 / 缺期望 0。**

⚠️ **在补 `--programs` 之前，这两条 config 语料从来没有通过过 `verify`**：
`record_config_dump.py` 读的是 `sys.argv[1]` 而不是 stdin，一次 `verify` 里必然 `IndexError`。
它们的正确性只被 `Dsh.Config.Tests/ConfigDumpCorpusTests.cs` 覆盖（那条路是测试自己重建输入，
不经过 `diff_corpus.py`）——**两套校验各走各的**，所以这个缺陷一直没露出来。

## 谁是被测方（§615）

会话事件类的语料由 **`src/Dsh.Corpus`** 执行（本仓第一个可执行工程）：

```bash
python porting/scripts/diff_corpus.py record --dir corpus \
  --program "./src/Dsh.Corpus/bin/Debug/net11.0/Dsh.Corpus.exe session-event"
```

它只做胶水：`SessionEventReader.Decode`（JSONL → 强类型事件）＋
`StorageContract.ValidateStoredEvents`（整份日志判定）。**任何业务规则都不该出现在那里**。

⚠️ 它的输出就是 `.expected.json` 的逐字节内容，所以**那份报告格式是契约**：
改成会要重录全部会话事件语料。

⚠️ `config-dump-*` 两条**不是**它跑的（那是 `record_config_dump.py`）。
`verify` 目前对整个目录用同一个 `--program`，所以按语料分派被测方这件事**还没做**——
现在跑全目录 verify 时 `config-dump-*` 会红，那是**预期内的**，不是缺陷。

### BOM 类的两条（§616）

它们由同一个 `--program` 跑，但期望输出不同（一条跨块、一条不跨）。
`--program` 是整目录共用的，所以**块大小写在 payload 里**：

```json
{ "payload": { "chunk": 1, "text": "\ufeff{...}" } }
```

`payload` 可以三种形态，程序都接受：裸字节流 / JSON 字符串 / JSON 对象（带 `chunk`）。
**三种都要先解包再看 BOM** —— `json.dumps` 会给字符串加一对引号，那对引号把 BOM 隔到第二位。

## 为什么 B3.5（MAF 外壳）不新增语料

语料的存在前提是"有一个参照实现能录出 `.expected.json`"。MAF 外壳**没有参照实现**——`dsh` 里根本不存在"AgentRuntime 底座"这个概念，所以录不出东西来。

B3.5 改用**穿透对照**，这是语料的一个变体，但两者都是我们自己产出的，所以不能进 `corpus/`：

```
同一个 golden 场景
    ├── 路径 A：直接调 IAgentTurnRunner（裸路径，等价性由 corpus/ 的 13 条语料保证）
    └── 路径 B：经 DshAgent.RunStreamingAsync（MAF 外壳）
        ↓
    断言 A 与 B 的 session 日志 + stdout 逐字节一致
```

**判据的巧妙之处**：A 与 B 谁对不重要，重要的是**它们必须一样**。这样即使 B3.5 在 B4 之前完成，也不会把"外壳引入的行为差异"混进"与上游的行为差异"里——两类问题各自可归因。

## 为什么也不借 SharpClawCode 的场景语料

`SharpClawCode/tests/agent-scenarios/` 下有 4 个场景（`basic-tool-call` / `approval-required` / `unsafe-tool-blocked` / `timeout-retry-placeholder`），形状与我们的需求很像。**但它们不能进 `corpus/`**，原因是语料的唯一合法来源是**参照实现**（本项目的参照实现是 dsh）：

- 这 4 个场景录的是 SharpClaw 自己的运行时行为，不是 dsh 的；
- 拿它当语料，等于把 SharpClaw 的期望行为当成 dsh 的期望行为——这正是 `C028`–`C032`、`N008`、`T005` 七条差异要防的事。

可以借的是它的**场景文件结构**（`JsonScenarioLoader` + `ScenarioOracleFactory` + `ScenarioGateEvaluator` 的拆分方式），借来之后装我们自己的期望值。**形状可以借，期望不能借。**

## 用法

```bash
# 录制（只能对参照实现执行，或对已通过等价验收的 C# 实现执行）
python <skill>/scripts/diff_corpus.py record --cmd "<运行命令>" --corpus corpus/

# 逐条比对（自动归一化行尾/BOM/尾随空白；失败即列出差异）
python <skill>/scripts/diff_corpus.py verify --cmd "<运行命令>" --corpus corpus/
```

## 录制工具（§541 落地）

`porting/scripts/diff_corpus.py` 现已可用：

```
python porting/scripts/diff_corpus.py list   --dir corpus
python porting/scripts/diff_corpus.py record --dir corpus --program "<参照实现命令>"
python porting/scripts/diff_corpus.py verify --dir corpus --program "<被测程序命令>"
```

- 遵守本 README 的 stdin 约定（有 `payload` 键送该值，否则整份文件）。
- **拒绝无 `note` 的语料**（第 4 条）。
- 按字节比较并定位第一处不同；**没有 `--json-canonical`**（第 2 条，也不打算加）。

config-dump 类语料的录制另需 `porting/scripts/record_config_dump.py`（调上游 `renderConfigDump`，
并把临时目录路径占位成 `{{corpus-dir}}` 以保证可复现）。

**已录两条**（`config-patch-precedence`、`config-dump-insert-absolute`），C# 侧在
`test/Dsh.Config.Tests/ConfigDumpCorpusTests.cs` 逐字节校验通过。
两条都**刻意避开 `loadOverlayPatches` 的相对插件名转换**（本仓未移植那一段）。
