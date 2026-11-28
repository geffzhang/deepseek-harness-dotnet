#!/usr/bin/env bash
# §697：用 E:\GitHub\LlmTestServer 仿真模型服务验桌面这条真 HTTP 链。
#
# 前提：镜像 ghcr.io/managedcode/llm-test-server:1.0.6 已在本地（离线可跑）。
# 脚本自己启停容器、配置脚本化回复、跑桌面的 --llm-check，并核对仿真服务记下的请求证据。
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
URL="${LLM_SIM_URL:-http://localhost:8080}"
KEY="${LLM_SIM_KEY:-test-key}"
MODEL="${LLM_SIM_MODEL:-dsh-sim}"
CONTAINER="${LLM_SIM_CONTAINER:-dsh-llm-sim}"
WORK="$(mktemp -d)"
OUT="$WORK/llm-check.txt"

cleanup() {
  docker rm -f "$CONTAINER" >/dev/null 2>&1 || true
  # 不用 rm -rf：临时路径在 Windows 上会触发工具的安全删除拦截。
  rm -f "$OUT" "$WORK/ws/config.json" 2>/dev/null || true
  rmdir "$WORK/ws" "$WORK" 2>/dev/null || true
}
trap cleanup EXIT

# 只接管自己启的容器；若外面已经有服务在 8080，就不动它。
if curl -sf -o /dev/null "$URL/"; then
  : # 用外部服务
else
  docker run -d --name "$CONTAINER" -p 8080:8080 \
    -e LlmTestServer__RequiredBearerToken="$KEY" \
    ghcr.io/managedcode/llm-test-server:1.0.6 >/dev/null
  for _ in $(seq 1 60); do
    curl -sf -o /dev/null "$URL/" && break
    sleep 1
  done
fi

# 配置一次确定性的回复；configure 会清掉此前的请求证据。
curl -sf --fail-with-body "$URL/admin-api/configure" \
  -H "Authorization: Bearer $KEY" \
  -H 'Content-Type: application/json' \
  --data-binary "{
    \"requiredBearerToken\": \"$KEY\",
    \"models\": [{ \"id\": \"$MODEL\", \"kind\": \"chat\" }],
    \"chatScenarios\": [{
      \"id\": \"hello\",
      \"modelId\": \"$MODEL\",
      \"responses\": [{
        \"content\": \"hello from the simulator\",
        \"streamChunks\": [\"hel\", \"lo from the \", \"simulator\"]
      }]
    }]
  }" >/dev/null

mkdir -p "$WORK/ws"
dotnet run --project "$ROOT/src/Dsh.Desktop" --no-build -- \
  --llm-check "$(cygpath -w "$OUT")" \
  --llm-url "$URL/openai/v1" \
  --llm-key "$KEY" \
  --llm-model "$MODEL" \
  --workspace "$(cygpath -w "$WORK/ws")" \
  --config "$(cygpath -w "$WORK/ws/config.json")"

head -1 "$OUT" | grep -qx ok || { echo "--llm-check 失败"; cat "$OUT"; exit 1; }
grep -qx 'reply hello from the simulator' "$OUT" || { echo "回显不对"; cat "$OUT"; exit 1; }
# ⚠️ 仿真服务按三段发；应用侧必须真的收到三帧（攒整条再切一帧会让这里是 1）。
grep -qx 'frames 3' "$OUT" || { echo "没有收到三段流式帧"; cat "$OUT"; exit 1; }

# ⚠️ 判据不只看"应用说自己成功了"：仿真服务必须真的收到带系统提示词与工具声明的请求。
curl -sf "$URL/admin-api/requests?provider=openai&order=asc" \
  -H "Authorization: Bearer $KEY" |
python -c '
import json, sys
requests = json.load(sys.stdin)
assert requests, "仿真服务没有收到任何请求"
trace = requests[0]
preview = trace.get("requestPreview", "")
assert trace.get("statusCode") == 200, trace.get("statusCode")
assert "system" in preview, "请求里没有系统提示词"
assert chr(34) + "tools" + chr(34) in preview, "请求里没有工具声明"
assert "file_path" in preview, "请求里没有文件工具的参数"
print("ok: openai request", trace["requestByteCount"], "B, tools + system prompt on the wire")
'
