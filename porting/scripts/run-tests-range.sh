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
# 用法：bash porting/scripts/run-tests-range.sh LOG FROM TO
set -u
cd "$(dirname "$0")/../.." || exit 1
LOG="$1"
FROM="$2"
TO="$3"

index=0
for project in test/*/*.csproj; do
  index=$(( index + 1 ))
  if [ "$index" -lt "$FROM" ] || [ "$index" -gt "$TO" ]; then
    continue
  fi

  name=$(basename "$(dirname "$project")")
  start=$(date +%s)
  raw="$(dirname "$LOG")/dsh-tests-$name.txt"
  timeout 900 dotnet test "$project" --no-build --nologo > "$raw" 2>&1
  status=$?
  elapsed=$(( $(date +%s) - start ))
  line=$(grep -E '^(已通过!|失败!)' "$raw" | tail -1)
  if [ -z "$line" ]; then
    if [ "$status" -eq 124 ]; then
      line="TIMEOUT"
    else
      line="NO-SUMMARY(exit=$status)"
    fi
  fi
  printf '%s\t%s\t%s\n' "$name" "$elapsed" "$line" >> "$LOG"
  echo "$name $elapsed $line"
done
