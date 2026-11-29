#!/usr/bin/env bash
# §713：把真机 GUI 走查纳入日常验收。
# 起 AppHost（仿真服务 + 桌面窗口），等窗口可被 UIA 看见，再跑 agent-desktop 走查脚本。
# 与 aspire_check.sh 互补：那一条验"编排下的真 HTTP + SSE"，这一条验"人能看见的四个动作"。
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
# 每次一目录，不用递归删除：既避开安全删除护栏，也保留本次验收的日志。
WORK="${TMPDIR:-/tmp}/dsh-gui-check-$$"
LOG="$WORK/apphost.log"
WALK="$WORK/walkthrough.log"

mkdir -p "$WORK/appdata"
echo "gui-check: $WORK"

# 每个验收跑一份**全新**的私有数据根：不继承上次走查留下的项目名与墓碑计数。
export APPDATA="$(cygpath -w "$WORK/appdata")"

npx --yes agent-desktop status > "$WORK/status.json" 2>/dev/null
grep -q '"ok":true' "$WORK/status.json" || {
  echo "agent-desktop 不可用或权限未授予"
  cat "$WORK/status.json"
  exit 1
}

# 本脚本假定这台机器上没有其他 dsh desktop 实例；清理函数只收这一族进程。
cleanup() {
  # AppHost 的实际子进程名可能是 "DSH Desktop.exe"（带空格），两个名字都收。
  taskkill //IM "DSH Desktop.exe" //F >/dev/null 2>&1 || true
  taskkill //IM Dsh.Desktop.exe //F >/dev/null 2>&1 || true
  taskkill //IM aspire.exe //F >/dev/null 2>&1 || true
  taskkill //IM Aspire.Dashboard.exe //F >/dev/null 2>&1 || true
}
trap cleanup EXIT

dotnet run --project "$ROOT/tools/Dsh.AppHost" --no-build --no-launch-profile > "$LOG" 2>&1 &
APPHOST_PID=$!

# 进程起来不等于窗口可被 UIA 看见；后者才是走查脚本的前提。
timeout 180 bash -c 'until tasklist 2>/dev/null | grep -q "Dsh.Desktop.exe"; do sleep 2; done' || {
  echo "桌面进程没有起来"
  tail -30 "$LOG"
  exit 1
}

ready=0
for _ in $(seq 1 60); do
  if npx --yes agent-desktop snapshot --app "Dsh.Desktop.exe" -i --compact > "$WORK/snapshot.json" 2>/dev/null \
    && grep -q '"ok":true' "$WORK/snapshot.json"; then
    ready=1
    break
  fi
  sleep 2
done
if [ "$ready" -ne 1 ]; then
  echo "桌面窗口没有进入 UIA 可见状态"
  tail -30 "$LOG"
  exit 1
fi

python "$ROOT/porting/scripts/gui_uia_walkthrough.py" "Dsh.Desktop.exe" | tee "$WALK"
grep -q "真机 agent-desktop 走查全通" "$WALK" || { echo "真机走查判据没有全通"; exit 1; }
echo "ok: 真机 GUI 走查（发送 / 新项目 / 改名 / 删除）全通"
