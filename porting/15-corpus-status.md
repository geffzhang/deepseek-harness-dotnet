# corpus 语料落地现状与结论（P0 剩余项）

> §541 起的工作记录。**结论先行：13 条语料目前一条都还没录成，原因不是懒，而是"被测方"与"参照实现"两端都缺。** 本文如实记录取证过程与后续解锁条件。

## 一、纪律回顾（不可绕过）

`corpus/README.md` 定了三条硬约束：

1. **禁止手写 `.expected.json`**——手写即降级为断言，那就该写成测试。
2. **禁止对会话 JSONL 用 `--json-canonical`**——会话信封的字段顺序本身是契约（`S002`/`C013`）。
3. `.input.json` 的 `note` 必须写清守护什么。

⇒ 语料的唯一合法来源是**参照实现实跑**。

## 二、两端取证

### 参考实现端（上游 dsh）

- Node `v22.22.2` 与 pnpm `11.28.5` **都在**。
- 但 `E:\GitHub\deepseek-harness` 与 `apps/cli` 下 **`node_modules` 都不存在** ⇒ 直接跑不起来。
- 已发起 `pnpm install --prefer-offline --ignore-scripts`：网络可达（npm registry 有响应，但单包请求 10–44 秒，明显慢）。这是当前唯一在推进的路径。
- 即便装完，`dsh --dump-config` 还需要 TS 构建产物（`apps/cli/dist`），链条未验证。

### 被测方端（C# 仓）

逐条核对 13 条语料需要的 C# 能力：

| 语料 | 需要的 C# 能力 | 现状 |
|---|---|---|
| `llm-text-stream` 等 4 条 LLM 流 | `session_event` / `stream-json` 输出层 | **不存在**。`grep "session_event"` 在 `src/` 零命中（只有 `ConsoleEncoding.cs` 的注释提到这个词） |
| `session-roundtrip` 等 5 条会话 | 会话读写 + JSONL 序列化 | 有 `Dsh.Session`、`Dsh.Session.Format.*`、`Dsh.Session.Persistence.Jsonl`，但**没有把整份会话写成 stream-json 的输出入口** |
| `config-dump-web` | `dsh --dump-config` 端到端 | `Dsh.Config/ConfigDump.cs` **已落**（§ 更早），但缺"读 profile 目录 → 合成 → 打印"的 CLI 装配 |
| `config-patch-precedence` | 四层 patch 覆盖 | `Dsh.Config/EntryPatcher.cs` **已落**，同上缺 CLI 装配 |
| `stdio-bom-leading` / `bom-split-across-chunks` | BOM 剥离的流处理 | 有 `ConsoleEncoding.cs` 的说明，但**没有可跑的被测程序** |

**关键结论**：C# 侧有几块的**核心逻辑已落**（`ConfigDump`、`EntryPatcher`、`CurrentSessionValidation`），但**缺把它们串起来的可执行入口**——而这正是 `session_event` 输出层 + profile 装配，属于尚未移植的部分。

## 三、本轮实际交付

1. **`porting/scripts/diff_corpus.py`**——README 描述了但从未落地的工具，现已实现并自测通过：
   - `list` / `record` / `verify` 三个子命令。
   - 遵守 README 的 stdin 约定（有 `payload` 键则序列化该值，否则整份文件）。
   - **拒绝无 `note` 的语料**（README 第 4 条）。
   - `verify` 按**字节**比较并定位第一处不同（不提供 `--json-canonical`，且注释说明为何不提供）。
   - 自测：用 `cat` 当被测程序，`record` 得 `{"a": 1}`、`verify` OK、无 note 被 REFUSE、已录不覆盖。
2. **本文档**——记录为什么现在录不成，以及解锁条件。

## 四、结论与建议

**P0 的"corpus 落地"这一项，在当前状态下无法完成，且不是靠努力能解决的**：

- 参照实现端：依赖未装（正在装）+ 构建未做，能否跑通未验证。
- 被测方端：C# 缺少 `session_event` / `stream-json` 输出层与 profile 装配，**没有能被喂输入、比较输出的程序**。

**这恰好验证了 §539 盘点的判断**：纯逻辑小片的局限就在这里——它们在 `corpus/` 里一条都对应不上，因为语料要的是**端到端字节**。

### 解锁顺序（建议）

1. **先做 P1 `terminal` 真 pty**（3,236 行）。它会强制落地"进程 → 流 → 渲染"这条链，而这条链正是 `stdio-bom-*` 两条语料需要的被测方。
2. **再补 `stream-json` 输出层**（上游 `apps/cli` 的 headless profile）。这是 9 条 LLM/会话语料的共同前提。
3. **届时一次性 record 前 9 条**（golden 文件已确认存在：`goal-tools/stream-json.expected.jsonl` 等 5 份、`session.expected.jsonl` 等 6 份），再用 `diff_corpus.py verify` 对 C# 侧跑。
4. 后 4 条（截断、BOM×2、config-dump）需参照实现现录，依赖第 1 步的安装/构建完成。

**在此之前，不要往 `corpus/` 里放任何 `.expected.json`**——没有被测方的期望值只是死数据，而且会违反"唯一来源是参照实现"的纪律（尽管来源合法，但没有校验对象，等于自欺）。
