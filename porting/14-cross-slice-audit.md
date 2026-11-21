# 跨片一致性复盘（P0）· 2026-11-21

> 本文件是 §539 第三轮盘点 P0 的产物：① 「零引用」类判重断言的时效性复核；② 上游「同一逻辑多处实现」的对照表，防止 C# 侧落第二份时静默分岔。

## 一、「零引用」断言复核（28 条）

审计脚本：`porting/scripts/audit_zero_ref.py`（只读，可重跑）。

**结论：6 条断言的时点已过时**——它们写的是"落片那一刻零引用"，但后来的片**合法复用**了这些符号。注释读起来像永久约束，实际只是快照；不修会让后来的人误以为"不许别处用"，从而写出第二份实现。

| 文件 | 断言符号 | 落片时 | 后来复用方 | 处置 |
|---|---|---|---|---|
| `Dsh.Tools/FsVocabulary.cs` | `FsTargetKey`/`FsVersion`/`FsError` | §466 | §469 `FileSystem.cs`、§472+ `LocalFs*` | 已注明"后续已被同族正常复用" |
| `Dsh.Tools/LiteralEdit.cs` | `RestoreLineEndings` | §470 | §474 `LocalFsListTests` | 已注明 |
| `Dsh.Tools/LocalFsio.cs` | `LocalTarget` | §472 | §474 `LocalFsList`/`LocalFsRead` | 已注明 |
| `Dsh.Ai/RequestImageProjection.cs` | `LongEdgeDimensions`/`ProjectedDimensions` | §446 | §535 `DeepSeekImageTokens` | 已注明 |
| `Dsh.Acp/AcpModelControl.cs` | `AcpModelControl` | §437 | §438 `AcpModelSetTests`/`AcpTurnOverrideTests` | 已注明 |
| `Dsh.Session/SessionPrefixHash.cs` | `prefixHash` | — | 上游仓无此名；本仓 `Dsh.Agent.Maf` 里是 JSON 字段名字符串 | 已加澄清 |

**规则落定**：判重注释一律写成「⚠️ 判重（§N 落片时）：… 零引用」，并在被复用时补一段「后续：…已被 §M XXX 复用」。**「零引用」是落片那一刻的快照，不是禁止复用的约束。**

## 二、同语义多处实现对照表

### 已知高风险项：`[stderr]` 段渲染 —— 上游 6 处，C# 侧 1 处

上游把「stdout 按序拼 + 所有 stderr 收进末尾一个 `[stderr]` 段」这段逻辑**独立写了六遍**：

| # | 上游位置 | 形态 |
|---|---|---|
| 1 | `jobs/tool-jobs/src/render.ts` `renderModelDelta` | `JobChunk[]` → 过滤 `log` 通道后拼；**额外**处理 `lossy`/`gapBefore` 的 spill 通知 |
| 2 | `shell/tool-bash/src/background.ts` `ringDelta` | `JobChunk[]` → 纯拼接（**本仓 §539 已落**） |
| 3 | `shell/tool-pwsh/src/background.ts` `ringDelta` | 与 #2 逐字相同 |
| 4 | `shell/bash-local/src/index.ts`（show 路径内联） | `out.text`/`err.text` → 拼接；**额外**附加 `providerFailure` |
| 5 | `shell/pwsh-local/src/index.ts`（show 路径内联） | 与 #4 逐字相同（连注释都一样） |
| 6 | `shell/tool-bash/src/render.ts` + `shell/tool-pwsh/src/render.ts`（`format` 内联） | `streamText` 两路 → 拼接；**额外** `(no output)` 兜底与 exit/sandbox 标记 |

**六处的分隔规则完全一致**（已逐字比对）：
```
separator = out.length > 0 && !out.endsWith('\n') ? '\n' : ''
body      = out + (err.length > 0 ? separator + '[stderr]\n' + err : '')
```

**C# 侧现状**：只有 `src/Dsh.Tools/RingDelta.cs` 一份（§539），对应上游 #2。

**⚠️ 将来落 #1/#4/#5/#6 时的硬约束**：
- #2/#3 的纯拼接 **必须** 复用 `RingDelta.Render`，不得复制。
- #1/#4/#5/#6 各自有额外包装（spill 通知 / providerFailure / exit 标记），**只允许在外层做包装，核心拼接仍调用 `RingDelta.Render`**——否则「分隔换行只在 stdout 不以换行结尾时补」这条会在某一份里被写成恒补或恒不补。
- 每落一处新包装，都要补一条判据钉住"核心拼接与 `RingDelta.Render` 逐字一致"。

### 其他已排查、确认无重复的项

- `internal? / Math.round vs JsRound`：`RequestImageProjection.JsRound`（§446）是唯一实现，§535 复用，未重写。
- 字节计量：`JsonByteMeter`（§527）被 §532 `OutputLedger` 复用，未重写。
- `ParsedInstallSpec`：§534 曾落最小投影，§538 落完整版后**已删除最小投影**（跨片重构）。
- `WorkspacePath.IsAbsoluteWorkspacePath`：§537/§538 共用，未重写。

## 三、复盘结论

1. **判重断言的时效性是这个仓最容易悄悄失效的东西**。建议：每次落新片若复用了旧片的导出，顺手在旧片补一句「后续：…已被 §M 复用」。
2. **上游自己就有多处同语义实现**（`[stderr]` 六处是典型）。C# 侧必须**收敛成一份核心 + 薄包装**，而不是照着上游的文件结构各写一份。
3. 本次修正 6 处注释、建立 1 份高风险对照表；**未改动任何实现逻辑**（只改注释），全仓判据数与结果不变。
