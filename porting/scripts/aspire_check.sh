#!/usr/bin/env bash
# §699：验 Aspire AppHost 真能编排仿真服务与桌面。
# AppHost 是常驻编排器，所以给一个有界超时；超时退出码 124 是预期，不是失败。
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
RESULT_ROOT="$(cygpath -u "$LOCALAPPDATA")/Temp/dsh-aspire"
RESULT="$RESULT_ROOT/llm-check.txt"
LOG="${TMPDIR:-/tmp}/dsh-aspire-selfcheck.log"

rm -f "$RESULT"
code=0
timeout 240 dotnet run --project "$ROOT/tools/Dsh.AppHost" --no-build -- --self-check > "$LOG" 2>&1 || code=$?
if [ "$code" -ne 124 ]; then
  echo "AppHost 没有保持运行（exit=$code）"
  tail -30 "$LOG"
  exit 1
fi

if [ ! -f "$RESULT" ]; then
  echo "桌面没有产出 llm-check 结果"
  tail -30 "$LOG"
  exit 1
fi

cat "$RESULT"
head -1 "$RESULT" | grep -qx ok || { echo "自检失败"; exit 1; }
grep -qx 'model dsh-sim' "$RESULT" || { echo "模型不对"; exit 1; }
grep -qx 'reply hello from Aspire' "$RESULT" || { echo "回显不对"; exit 1; }
# 两段 streamChunks ⇒ 应用侧必须真收到两帧（§698 的 SSE 判据）。
grep -qx 'frames 2' "$RESULT" || { echo "没有收到两段流式帧"; exit 1; }
echo "ok: Aspire 编排下桌面走真 HTTP + 真 SSE"
