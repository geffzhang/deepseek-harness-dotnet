# 语料录制工具（`args-oracle.jsonl` 的唯一来源）

`../args-oracle.jsonl` 里 442 条期望值**全部由上游真跑生成**，不是手写。这个目录放的是生成它们的脚本，
这样"可重录"才是可核对的，而不是一句承诺。

## 前置

- Node 22（本仓实测 `22.22.2`，需要 `--experimental-strip-types`）
- `commander@15.0.0`（上游 `apps/cli/package.json` 锁的版本；**换了版本必须重录整份语料**）
- 上游工作副本：`E:/GitHub/deepseek-harness`（本仓的语料来自 `687f282e`）

## 重录（三条命令）

```bash
mkdir /tmp/dsh-oracle && cd /tmp/dsh-oracle
npm install commander@15.0.0
cp <upstream>/apps/cli/src/args.ts .
cp <repo>/test/Dsh.Cmdline.Tests/fixtures/oracle/*.mjs .
node --experimental-strip-types run.mjs      # 主网格，写 oracle.json
node --experimental-strip-types probes.mjs   # 追加探针，原地更新 oracle.json
python <repo>/test/Dsh.Cmdline.Tests/fixtures/oracle/to-jsonl.py oracle.json \
       <repo>/test/Dsh.Cmdline.Tests/fixtures/args-oracle.jsonl
```

## 为什么是两段（`run.mjs` + `probes.mjs`）

`run.mjs` 生成按主题分节的**主网格**（385 条）；`probes.mjs` 读回 `oracle.json`，
把**探针追加在末尾**（去重键 `[argv, manage]`，现在 57 条）。

分开的目的是让每次扩语料都能做一条硬检查：**既有行逐字节相同、位置不动**。
`to-jsonl.py` 会打印这条检查的结果，也会在既有行发生变化时以非零码退出——
否则"补语料"很容易退化成"悄悄改期望值"。

## 纪律

- **不要手改 `args-oracle.jsonl`**。要改行为，改脚本、重录、看 diff。
- 探针一律追加在末尾（两段脚本都按这个约定写），不要在 `run.mjs` 中间插入——那会让所有后续行错位。
- `manage` 是上游 `parseDshArgs` 的**第三个实参**，不是本仓发明的字段。同一 argv 会有两条期望值不同的
  语料（`plugin --profile desktop add x` 在两种取值下分别是"调用"与"退 1"），那是行为不是矛盾。
- `to-jsonl.py` 保留目标文件的首行（`_note` 元数据），不要在两处各写一份说明。
