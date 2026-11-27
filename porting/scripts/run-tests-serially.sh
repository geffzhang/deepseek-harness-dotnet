#!/usr/bin/env bash
# 逐工程串行跑测试，只收集各工程自己的汇总行。用法：bash porting/scripts/run-tests-serially.sh [日志路径]
set -u
cd "$(dirname "$0")/../.." || exit 1
LOG="${1:-/tmp/dsh-tests.log}"
: > "$LOG"

dotnet build-server shutdown >/dev/null 2>&1

# **UI 侧判据不进核心读数**（`C396` 规则② / `C398`）。
# 这些工程引着 Avalonia，而 `Dsh.slnx` 里没有它们（核心构建必须零 UI 依赖）⇒
# 本脚本的 `--no-build` 在这里必然找不到二进制，读出来会是一条假的 NO-SUMMARY。
# 它们跑在 `.github/workflows/desktop.yml` 的车道里，账本按**独立读数**记（与 P1 的 AOT 验收同一种处理）。
UI_SIDE_TESTS=" Dsh.Desktop.Tests "

for project in test/*/*.csproj; do
  name=$(basename "$(dirname "$project")")
  case "$UI_SIDE_TESTS" in
    *" $name "*) continue ;;
  esac
  start=$(date +%s)
  # ⚠️ 输出落到**文件**，不要用 `out=$(...)` 那种命令替换（那是管道）。
  # 实测（§170）：同一个测试二进制，stdout/stderr 接管道时 30 次里有 2 次整个进程不退出
  # （无汇总行、无输出、耗时几百秒），改成文件重定向之后连跑 60 次一次也没有。
  # 这里以前报过两次"901 秒残缺汇总"，与这个症状同形。
  raw="$(dirname "$LOG")/dsh-tests-$name.txt"
  # 每工程上限。默认 900（历史口径）；想快速过一轮可以 `TEST_TIMEOUT=150 bash …`，
  # 代价是"慢但没挂"的工程会被误判成 TIMEOUT —— 那时按纪律单独重跑、并对基线。
  timeout "${TEST_TIMEOUT:-900}" dotnet test "$project" --no-build --nologo > "$raw" 2>&1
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
  printf '%s\t%s\t%s\n' "$name" "$elapsed" "$line" | tee -a "$LOG"
done

echo "---- 汇总 ----" | tee -a "$LOG"
awk -F'\t' '{print $3}' "$LOG" | grep -oE '通过: *[0-9]+' | grep -oE '[0-9]+' | awk '{s+=$1} END {print "通过合计: " s}'
awk -F'\t' '{print $3}' "$LOG" | grep -oE '跳过: *[0-9]+' | grep -oE '[0-9]+' | awk '{s+=$1} END {print "跳过合计: " s}'
awk -F'\t' '{print $3}' "$LOG" | grep -oE '失败: *[0-9]+' | grep -oE '[0-9]+' | awk '{s+=$1} END {print "失败合计: " s}'
echo "工程数: $(grep -c $'\t' "$LOG")"
