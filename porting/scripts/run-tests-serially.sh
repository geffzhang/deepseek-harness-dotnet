#!/usr/bin/env bash
# 逐工程串行跑测试，只收集各工程自己的汇总行。用法：bash porting/scripts/run-tests-serially.sh [日志路径]
set -u
cd "$(dirname "$0")/../.." || exit 1
LOG="${1:-/tmp/dsh-tests.log}"
: > "$LOG"

dotnet build-server shutdown >/dev/null 2>&1

for project in test/*/*.csproj; do
  name=$(basename "$(dirname "$project")")
  start=$(date +%s)
  out=$(timeout 900 dotnet test "$project" --no-build --nologo 2>&1)
  status=$?
  elapsed=$(( $(date +%s) - start ))
  line=$(printf '%s\n' "$out" | grep -E '^(已通过!|失败!)' | tail -1)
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
