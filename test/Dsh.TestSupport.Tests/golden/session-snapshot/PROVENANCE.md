# 上游 golden 样本

这 17 个 `.jsonl` 是 **dsh 自己产出的归一化结果**，原样复制，一个字节都没改。

- 来源仓：`E:\GitHub\deepseek-harness`（行为源），锁定提交 `687f282e`
- 原始位置：`apps/cli/tests/profiles/<profile>/tests/expected/<case>/<file>`
- 仓内位置：`golden/session-snapshot/<profile>/<case>/<file>`

## 为什么可以收进来

`corpus/README.md` 的纪律是"`.expected.json` 只能由参照实现生成"。这批文件满足这一条：
它们是参照实现（dsh）在真实运行中产出的期望输出，不是任何人手写的断言。

它们**不是** `diff_corpus.py` 意义上的语料：那套语料要求 `.input.json` + `.expected.json` 成对，
并且要靠"运行一个命令"来验证。这里没有输入侧——上游仓里就不存原始 stdout / 原始会话日志，
只存归一化之后的期望结果。因此它们放在测试项目里，由进程内测试消费。

## 它们能守住什么，守不住什么

**能守住（这些是硬断言，不是"看起来像"）：**

1. **JSON 往返的字节等价**。每一行解析后再序列化，必须与源行逐字节相同。
  这条一条顶十条：属性顺序、数字源拼写、转义规则（含 `\/`、代理对、`< 0x20`）
   任何一处走样，几十个真实载荷里必有一处露出来。
2. **归一化幂等**。对已归一化的产物再归一化一次，必须原样返回。
   上游在文档里明确声明提示与 schema 脱敏"是幂等的"，其余步骤同理；不幂等就说明某条规则
   在记号上又匹配了一次——那正是最容易写错的地方（例如把 `{{cwd}}` 当成真 cwd 再切一遍）。
3. **区间编码的解码是恒等**。golden 里的 `sourceEventSeqs` 已是展开态，再解码必须不变。

**守不住：**

- **"从原始输入到期望输出"这一步**。没有原始输入就没有这条断言。这一条要等上游把
  采集侧（真跑 dsh 并保留原始字节）也做成可复现的步骤之后才可能补上，或者由我们在
  上游实现上现录。**在这条补上之前，"归一化正确"的证据是"与 golden 逐字节一致 + 幂等"，
  不是"与上游函数逐分支对齐"。** 后者只能靠代码对照，不能靠测试。

## 指纹（sha256 前 16 位）

用来判断"上游是否已经改过这些 golden"。变了就说明行为源的期望输出变了，
必须先看差异再决定跟不跟。

| 文件 | sha256[:16] |
|---|---|
| `acp/goal-round-driver/session.expected.jsonl` | `2bb36b9808b8c5dd` |
| `acp/goal-round-driver/stdout.expected.jsonl` | `23c7789b65449818` |
| `acp/goal-wrapup/session.expected.jsonl` | `c0ccf5c1a14350df` |
| `acp/goal-wrapup/stdout.expected.jsonl` | `60cde5d51c0cad71` |
| `headless/goal-tools/stream-json.expected.jsonl` | `982fa8444fc1a0fa` |
| `headless/headless-profile/session.expected.jsonl` | `3c0fca9d644a3c97` |
| `headless/invalid-credential/stream-json.expected.jsonl` | `accf132526cc2f5c` |
| `headless/missing-credential/stream-json.expected.jsonl` | `a7e8f22ab27f385c` |
| `headless/provider-retry/stream-json.expected.jsonl` | `4cc8554be34d21d7` |
| `headless/semantic-checkpoint/session.expected.jsonl` | `264640935df23ece` |
| `headless/subagent-diagnostic/parent.expected.jsonl` | `fb74f69ab328976d` |
| `headless/subagent-inheritance/child.expected.jsonl` | `103cf26392c3c1ed` |
| `headless/subagent-inheritance/parent.expected.jsonl` | `be420a5964259965` |
| `headless/subagent-settlement/child.expected.jsonl` | `271e79cc599b83f5` |
| `headless/subagent-settlement/stream-json.expected.jsonl` | `2738844ec586bda9` |
| `headless/workspace-context-resume/offline-edit/session.expected.jsonl` | `aa5a1b1bf141599e` |
| `headless/workspace-context-resume/precedence-change/session.expected.jsonl` | `a20bcefb0807f929` |

## 更新纪律

1. 上游变了 → 先 `sha256sum` 比对，确认哪些文件真的变了；
2. 只重新复制变了的文件，**不要整目录覆盖**（未变的文件被覆盖会掩盖"这次到底改了什么"）；
3. 更新上表指纹；
4. 如果测试因此转红，先判断是"上游期望变了我该跟"还是"我们的实现错了"——
   这两种情况在 diff 上的表现一模一样，唯一区分办法是回去读上游对应提交的说明。
