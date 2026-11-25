# corpus 语料落地现状与结论（P0 剩余项）

> §541 起的工作记录。**§615 时效标注**：本文写于 §541，当时"13 条一条都没录成"。
> 现在 **6 条已录**（`config-dump-insert-absolute`、`config-patch-precedence`、
> `session-unknown-required-event`、`session-unknown-ignorable-event`、
> `session-tail-corruption`、`session-roundtrip`、`session-fork-resume`、
> `session-fork-closed-boundary`），**3 条待补**。
> 解锁的那一环是 **§615 新建的 `src/Dsh.Corpus` 可执行工程**——它补上了"被测方"这端，
> 而 §541 时全仓 60 个工程**都是库、没有 `Program.cs`**。
> 下面 §541 的取证过程**保留原文**，因为"为什么当时录不成"这件事仍然准确，
> 只是"能不能录"的结论已经变了。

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

## 四（§618 补正）：参照实现**已经可以跑**

§541 那条「上游装不上／没有构建产物 ⇒ 参照实现跑不起来」的记录，**在 §618 已被推翻**：

1. `node_modules` **早就装好了**（只缺构建产物）；
2. `npx tsx scripts/build.ts --scope artifacts` **成功**：`7 passed / 962.52s`，
   产出 `apps/cli/lib/bin.js`；
3. `node apps/cli/lib/bin.js --profile headless --dump-config` 跑出 **382 行**，
   **两次独立运行逐字节一致**。

**⇒ 此后「录不成语料」不再有「参照实现跑不起来」这个理由。**
每条没录的都必须给出更具体的原因（缺装配层／缺 replay provider／上游无此 profile）。

## 四、结论与建议（§541 原文，按 §337 保留）

## 五、§615 解锁了什么

**已解锁**（被测方已在 `src/Dsh.Corpus`）：

- `session-unknown-required-event` — 未知且未标 `ignorable` ⇒ 拒绝整份日志
- `session-unknown-ignorable-event` — 未知但标了 `ignorable` ⇒ 全部接受（与上一条成对）

**顺带修掉一个库缺陷**：`JsonSerializable.Copy` 只认 `IDictionary`，而 JSONL 读回的对象
是 `IReadOnlyDictionary` ⇒ 一份合法的 `unknown` 载荷被判成"不可序列化"。
**换句话说 `UnknownSessionEvent` 从日志读回来之后过不了 append 侧校验** —
这条如果不修，那两条语料根本录不出来（是它们把这个缺陷暴露出来的）。

**§616 又解锁两条**（`stdio-bom-leading`、`bom-split-across-chunks`），并发现 `E001`
在本仓**此前完全没有实现**（账本登记为 accepted、代码里搜不到）——
先实现 `Dsh.Infra/LeadingBomStripper.cs` 才录的语料。

**仍然录不成**（如实记录）：

| 语料 | 卡在哪 |
|---|---|
| ~~`session-tail-corruption`~~ | **§617 已录**（不需要 `SessionRepair`——真正需要的是 `JsonlLogScanner.Scan`，它早已实现） |
| `llm-text-stream` 等 4 条 | 需真跑 LLM（模型适配器 + 真实调用） |
| `session-roundtrip` / `session-fork-resume` | 同上，需完整会话生命周期 |
| `config-dump-web` | 逻辑有（`ConfigDump`），缺"读 profile 目录 → 合成 → 打印"的装配 |
| ~~`stdio-bom-leading` / `bom-split-across-chunks`~~ | **§616 已录**（并顺带实现了原本完全空缺的 `E001`） |

BOM 那两条最接近可做：入口在、`ConsoleEncoding` 已被 `Dsh.Corpus` 引用，
只差把"带 BOM 的字节流"喂进去。

**P0 的"corpus 落地"这一项，在当前状态下无法完成，且不是靠努力能解决的**：

- 参照实现端：依赖未装（正在装）+ 构建未做，能否跑通未验证。
- 被测方端：C# 缺少 `session_event` / `stream-json` 输出层与 profile 装配，**没有能被喂输入、比较输出的程序**。

**这恰好验证了 §539 盘点的判断**：纯逻辑小片的局限就在这里——它们在 `corpus/` 里一条都对应不上，因为语料要的是**端到端字节**。

### 解锁顺序（建议）

1. **先做 P1 `terminal` 真 pty**（3,236 行）。它会强制落地"进程 → 流 → 渲染"这条链，而这条链正是 `stdio-bom-*` 两条语料需要的被测方。
2. **再补 `stream-json` 输出层**（上游 `apps/cli` 的 headless profile）。这是 9 条 LLM/会话语料的共同前提。
3. **届时一次性 record 前 9 条**（golden 文件已确认存在：`goal-tools/stream-json.expected.jsonl` 等 5 份、`session.expected.jsonl` 等 6 份），再用 `diff_corpus.py verify` 对 C# 侧跑。
4. 后 4 条（截断、BOM×2、config-dump）需参照实现现录，依赖第 1 步的安装/构建完成。

**§615 时效标注（这段结论已被推翻，原文保留）**：

当时说"不要往 `corpus/` 里放任何没有被测方的 `.expected.json`"——**那条纪律本身是对的**，
但它的前提在 §615 变了：`src/Dsh.Corpus` 现在**就是**那两条语料被测方，
所以放进去的 `.expected.json` **有校验对象**，不是死数据。

于是本片的实际做法是：**先建被测方、再录语料**，顺序没有反。
`verify` 对本片两条是 OK 的，这才是"有校验对象"的证据。
## §627 解锁了什么（2026-11-24）

**`config-dump-*` 的装配层缺口收掉了一半。**

| 语料 | 状态 |
|---|---|
| `config-dump-insert-absolute` | 已录（§541） |
| `config-patch-precedence` | 已录（§541） |
| `config-dump-headless`（**新**） | **待录** —— §627 把「profile 目录 → 层」这层做掉了，剩下的只是「把层喂给 `ConfigDump.Render` 并打印」的 CLI 入口 |
| `config-dump-web` | **待定** —— ⚠️ **上游没有 `web` profile**（只有 `acp` 与 `headless`），不是"本仓没做" |

**§627 为什么不直接录 `config-dump-headless`**：上游参照实现**已经能跑**
（`node apps/cli/lib/bin.js --profile headless --dump-config` 稳定 382 行），
而层收集也已就位——但**上游那个 382 行是整个 profile 的真实产物**，
它依赖上游 `prepareProfile` 造出的真实 profile 目录与真实 bundle 补丁文件。
本仓的 `ProfileLoader` 要在**本仓**的目录布局下造出等价的一棵树（bundle 解析、
包表、锚点），那属于 `Dsh.Cli` 的 `ProfileBoot` 领域，**不是本片的一层**。

⇒ **如实记录**：§627 收掉的是「层收集」这个纯函数缺口，
「CLI 入口 + 真实 profile 目录」那一层还没做，**语料因此仍未录**。
**语料纪律第 1 条禁止手写 `.expected.json`**，所以宁可不录，也不造一条假的。

**⚠️ §627 顺带加了一个 `Dsh.Corpus` 模式，但它不是语料**：
`Dsh.Corpus config-dump-layers` 输出的是**结构化的层列表**（每层一个 `label` ＋ `ids`），
用途是**对拍**（上游 `collectConfigDumpLayers` 是导出的 ⇒ 直接对拍，8/8）。
它**不产出 `.expected.json`**、也不参与 `diff_corpus.py` 的语料流程——
因为语料要的是"逐字节的输出"，而这里要守的是"层的顺序、label 的形状、
『缺席』与『空』的区别"，这三样**结构化之后才看得见**。
⇒ **输入的形状是脚本约定，不是语料约定**。

## §628 之后：`config-dump-headless` 为什么**仍然**不能录（2026-11-25）

§627 记的是「层收集缺装配层」，§628 把**执行入口**也接上了。但语料**还是录不了**，
而且现在能说清**卡在哪**了——`C377` 的第 ① 条：

**上游 `dsh-headless` 的 bundle 补丁里有 `inject: [headlessStartup]`（数组）。**
本仓 `EntryOptions.Inject` 是 `IReadOnlyDictionary<string, object?>`（**只认 mapping**）
⇒ 报 `config entry key 'inject' must be a mapping` 并**跳过整个 bundle**。
实测：上游 `--dump-config` 383 行 / 本仓 309 行，差的正是那 74 行。

上游 `Inject.resolve`（`vendor/cordis/src/registry.ts:65`）明确两种都收：
```ts
if (Array.isArray(inject)) { for (const name of inject) result[name] = null }
```

⇒ **这不是"接线没做"，是"表示层装不下上游的合法写法"。**
录语料的前提是两边能在**同一份输入**上产出**同一份输出**，而本仓现在连装载
那个 bundle 都做不到。**语料纪律第 1 条禁止手写 `.expected.json`**，
所以仍然宁可不录。

**下一刀的落点因此变了**：不再是「CLI 入口」（§628 已做），
而是 **`EntryOptions.Inject` 的双形态**（`C377` ①）。
那块一动就是 `EntryDocument`／`PatchDocument`／`Loader.MergeInject` 三处，
是另一个量级的片——但它也是 `config-dump-headless` 唯一的拦路石。

## §629 之后：`config-dump-headless` 的拦路石没了，但**还差一层**

`C377` ①（`inject` 数组形态）已收：本仓现在能装载上游 `dsh-headless` 的 bundle，
`--dump-config` 从 309 行涨到 **329 行、98 对条目与上游全等**（§628 时少 74 行）。

**但语料仍然录不了**，卡点变成了 `C378`：

条目集合与每条的内容都对齐了，剩下的差异是 **YAML 排版**——
同一份数据上游写成多行展开、本仓写得更紧凑（`config` 缩进块上游 120 行 / 本仓 77 行）。
语料要的是**逐字节**的 `.expected.json`，而排版差意味着字节不同。

⇒ **这不是"接线没做"，是"序列化风格不同"。** 录语料的前提是两边产出**同一份字节**，
所以下一个拦路石是 **`YamlConfig.Dump` 的样式选择**（`C378`），
而不是 `--dump-config` 这条链路本身——那条链路 §628 已验通（B 档两例逐字节一致）。

**⚠️ 但这一条要谨慎**：`YamlConfig.Dump` 是**所有** YAML 输出的公共层
（配置文件写回、语料、dump 三处共用），改错会让全部写回变样。
动手前要先确认上游 js-yaml 的展开阈值规则，并准备好"改完之后全部既有写回判据仍绿"的验证。

`config-dump-web` 仍「待定」（上游**没有** `web` profile）。
`llm-*` 4 条仍卡在宿主接线。
