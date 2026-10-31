#!/usr/bin/env bash
# 逐工程串行跑测试的**分批**版本：只跑 `test/*/*.csproj` 排序后的第 FROM..TO 个（1 起、含端点）。
#
# 为什么要有它：一次跑完 40 个工程会超过工具的前台超时，而那条命令链被 SIGTERM 打断时
# `run-tests-serially.sh` 的循环会一起死掉（实测：日志 0 行、只有第一个工程的半截输出）。
# 这个版本**追加**到日志（不 truncate），于是可以先跑 1..10、再 11..20……
#
# ⚠️ 与 `run-tests-serially.sh` 一样：输出落**文件**，不要用命令替换（那是管道）；
# 只认各工程自己的 `已通过!`/`失败!` 汇总行。
#
# ⚠️ **单工程上限不能设成 900。** 900 秒比工具调用的前台超时还长 ⇒ 一个真挂住的工程会把
# **整个 tool call 一起拖过上限、连带掐掉 shell**（实测：日志 0 行，连已经跑完的工程都没记下）。
# 默认 90 秒：比本仓最慢的合法工程（`Dsh.Cordis.Tests` 约 77–78 秒）宽一点，又短到能被工具调用兜住。
# 可用 `TIMEOUT_PER_PROJECT=…` 覆盖。
#
# ⚠️ **撞上限 ≠ 没结果。** 撞上限的工程**常常照样吐出汇总行**，而那一行是残缺的（第 66、67 两次
# 各有两行是这种情况：`Boot.Host` 75 秒报 13、`Llm` 76 秒报 84、`Cli` 75 秒报 16、`Loader` 76 秒报 64）。
# 所以判据是**耗时该小于上限**，不是"有没有汇总行" ⇒ 到了上限就在行尾打 `⚠️AT-CAP`，
# 报告人必须拿 `⚠️AT-CAP` 与 `TIMEOUT` 两类行去重跑（多半直接跑 exe 就拿回真值）。
#
# 用法：bash porting/scripts/run-tests-range.sh LOG FROM TO
set -u
cd "$(dirname "$0")/../.." || exit 1
LOG="$1"
FROM="$2"
TO="$3"
CAP="${TIMEOUT_PER_PROJECT:-90}"

index=0
for project in test/*/*.csproj; do
  index=$(( index + 1 ))
  if [ "$index" -lt "$FROM" ] || [ "$index" -gt "$TO" ]; then
    continue
  fi

  name=$(basename "$(dirname "$project")")
  start=$(date +%s)
  raw="$(dirname "$LOG")/dsh-tests-$name.txt"
  timeout "$CAP" dotnet test "$project" --no-build --nologo > "$raw" 2>&1
  status=$?
  elapsed=$(( $(date +%s) - start ))
  line=$(grep -E '^(已通过!|失败!)' "$raw" | tail -1)
  if [ -z "$line" ]; then
    if [ "$status" -eq 124 ]; then
      line="TIMEOUT"
    else
      line="NO-SUMMARY(exit=$status)"
    fi
  elif [ "$elapsed" -ge "$CAP" ]; then
    line="$line  ⚠️AT-CAP"
  fi
  printf '%s\t%s\t%s\n' "$name" "$elapsed" "$line" >> "$LOG"
  echo "$name $elapsed $line"
done
