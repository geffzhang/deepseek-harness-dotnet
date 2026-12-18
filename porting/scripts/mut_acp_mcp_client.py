r"""§1082 定向变异：真 MCP 客户端（传输选项映射／环境脱敏叠放／公开名派生／重连策略／连接与工具发现）。

判据：Dsh.Acp.Tests 526 条中的 8 条 §1082 判据（其余 518 条既有判据不回归）：

  T_NAME   AcpMcpClientTests.PublicToolNameKeepsCleanNamesAndHashesNormalizedIdentities
  T_POLICY AcpMcpClientTests.ResolveReconnectPolicyAppliesDefaultsAndRejectsInvalidBounds
  T_ENV    AcpMcpClientTests.MergeChildEnvironmentScrubsParentThenAppliesExplicitEntries
  T_STDIO  AcpMcpClientTests.CreateStdioOptionsMapsConfigWithoutInheritingProcessEnvironment
  T_HTTP   AcpMcpClientTests.CreateHttpOptionsMapsEndpointHeadersAndStreamableMode
  T_SDK    AcpMcpClientTests.ConnectAsyncRunsRealSdkSessionAndListsDiscoveredTools
  T_NOCAP  AcpMcpClientTests.ListToolsReturnsEmptyWithoutCallingWhenServerHasNoToolsCapability
  T_REJECT AcpMcpClientTests.ConnectRejectsOversizedInstructionsAndMisconfiguredReconnectFirst

  M1082-A  PublicToolName 不看长度上限 → 超长干净名原样返回（可超 64 字符）。
  M1082-B  身份摘要分隔符由 NUL 换成冒号 → 哈希后缀变。
  M1082-C  截断前缀少减 1 → 派生名总长 65。
  M1082-D  规范化为恒等 → 含点/斜杠的原始名不被换下划线也不加摘要。
  M1082-E  重连默认 maxAttempts 由 10 改 9 → 默认策略错。
  M1082-F  initialDelayMs 不拒 0 → 0 被接受成策略。
  M1082-G  maxDelayMs 不拒 0 → 走成 initial > max 的话术，与专属界错误不同。
  M1082-H  不检查 initialDelayMs <= maxDelayMs → 倒置区间被接受。
  M1082-I  maxAttempts 只拒负数 → 0 被接受。
  M1082-J  显式 env 先合入再脱敏 → 显式凭据名也被抹掉。
  M1082-K  合入父环境时不脱敏（仅丢 null）→ 凭据形状与 DSH_* 泄漏。
  M1082-L  stdio 选项改回继承进程环境 → 未脱敏父环境被 SDK 再带一份。
  M1082-M  空 cwd 不映射 null → 显式空串工作目录。
  M1082-N  stdio 参数表被丢 → 子进程收不到 args。
  M1082-O  HTTP 模式回退 AutoDetect → 不再钉 Streamable HTTP。
  M1082-P  HTTP 请求头被丢 → 鉴权头不传。
  M1082-Q  指令不去尾部空白 → 归属文本尾随空格。
  M1082-R  指令前缀少一个换行 → 归属格式错。
  M1082-S  空指令也带前缀 → 无指令服务端给出非空归属文本。
  M1082-T  指令字节上限失效 → 超限指令不拒。
  M1082-U  指令超限失败时不释放客户端 → 传输泄漏（Disposed 不置位）。
  M1082-V  重连策略在造传输之后才解析 → 配置错却先调传输工厂。
  M1082-W  列工具不看服务端 tools 能力 → 对无能力服务端仍发 tools/list。
  M1082-X  工具公开名不做命名空间映射 → 返回原始名。
  M1082-Y  工具描述不映射 → 恒空串。
  M1082-Z  输出 schema 误拿输入 schema → 未声明输出也非 null。
  M1082-AA ToolCallTimeoutMs 默认由 60_000 改 60_001。
  M1082-AB MaxInstructionBytes 默认由 32_768 改 32_769。
  M1082-AC stdio 选项丢掉显式 env → TOKEN/CUSTOM 不进子进程环境。
  M1082-AD HTTP 端点映射到固定本机地址 → 配置 URL 不生效。

用法：python porting/scripts/mut_acp_mcp_client.py [M1082-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
CLIENT = REPO / "src/Dsh.Acp/AcpMcpClient.cs"
MCP = REPO / "src/Dsh.Acp/AcpMcp.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_NAME = "AcpMcpClientTests.PublicToolNameKeepsCleanNamesAndHashesNormalizedIdentities"
T_POLICY = "AcpMcpClientTests.ResolveReconnectPolicyAppliesDefaultsAndRejectsInvalidBounds"
T_ENV = "AcpMcpClientTests.MergeChildEnvironmentScrubsParentThenAppliesExplicitEntries"
T_STDIO = "AcpMcpClientTests.CreateStdioOptionsMapsConfigWithoutInheritingProcessEnvironment"
T_HTTP = "AcpMcpClientTests.CreateHttpOptionsMapsEndpointHeadersAndStreamableMode"
T_SDK = "AcpMcpClientTests.ConnectAsyncRunsRealSdkSessionAndListsDiscoveredTools"
T_NOCAP = "AcpMcpClientTests.ListToolsReturnsEmptyWithoutCallingWhenServerHasNoToolsCapability"
T_REJECT = "AcpMcpClientTests.ConnectRejectsOversizedInstructionsAndMisconfiguredReconnectFirst"

NAME_LENGTH_GUARD = """        if (string.Equals(normalized, joined, StringComparison.Ordinal)
            && normalized.Length <= MaxPublicNameLength)
        {"""
NAME_LENGTH_GUARD_OFF = """        if (string.Equals(normalized, joined, StringComparison.Ordinal))  // 变异 M1082-A
        {"""

NAME_IDENTITY = r'''        var digest = Encoding.UTF8.GetBytes($"{serverName}\0{rawName}");'''
NAME_IDENTITY_OFF = r'''        var digest = Encoding.UTF8.GetBytes($"{serverName}:{rawName}");  // 变异 M1082-B'''

NAME_PREFIX = "        var prefixLength = Math.Min(normalized.Length, MaxPublicNameLength - IdentityHashLength - 1);"
NAME_PREFIX_OFF = "        var prefixLength = Math.Min(normalized.Length, MaxPublicNameLength - IdentityHashLength);  // 变异 M1082-C"

NORMALIZE_CHAR = """            buffer[index] = character is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '_'
                or '-'
                ? character
                : '_';"""
NORMALIZE_CHAR_OFF = """            buffer[index] = character;  // 变异 M1082-D"""

POLICY_DEFAULTS = "    public static AcpMcpResolvedReconnectPolicy Defaults { get; } = new(true, 500, 30_000, 10);"
POLICY_DEFAULTS_OFF = "    public static AcpMcpResolvedReconnectPolicy Defaults { get; } = new(true, 500, 30_000, 9);  // 变异 M1082-E"

INITIAL_BOUND = """        if (initialDelayMs <= 0 || initialDelayMs > MaxTimerDelayMs)
        {
            throw new ArgumentException(
                $"{path}.initialDelayMs must be a positive finite number no greater than {MaxTimerDelayMs}");
        }"""
INITIAL_BOUND_OFF = """        if (initialDelayMs > MaxTimerDelayMs)  // 变异 M1082-F
        {
            throw new ArgumentException(
                $"{path}.initialDelayMs must be a positive finite number no greater than {MaxTimerDelayMs}");
        }"""

MAX_DELAY_BOUND = """        if (maxDelayMs <= 0 || maxDelayMs > MaxTimerDelayMs)
        {
            throw new ArgumentException(
                $"{path}.maxDelayMs must be a positive finite number no greater than {MaxTimerDelayMs}");
        }"""
MAX_DELAY_BOUND_OFF = """        if (maxDelayMs > MaxTimerDelayMs)  // 变异 M1082-G
        {
            throw new ArgumentException(
                $"{path}.maxDelayMs must be a positive finite number no greater than {MaxTimerDelayMs}");
        }"""

ORDERING = """        if (initialDelayMs > maxDelayMs)
        {
            throw new ArgumentException(
                $"{path}.initialDelayMs must be less than or equal to maxDelayMs");
        }"""
ORDERING_OFF = """        if (initialDelayMs > maxDelayMs && DateTime.UtcNow.Ticks < 0)  // 变异 M1082-H
        {
            throw new ArgumentException(
                $"{path}.initialDelayMs must be less than or equal to maxDelayMs");
        }"""

MAX_ATTEMPTS = "        if (maxAttempts < 1)"
MAX_ATTEMPTS_OFF = "        if (maxAttempts < 0)  // 变异 M1082-I"

MERGE_BODY = """        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in ScrubbedEnvironment.Scrub(parent))
        {
            merged[name] = value;
        }

        foreach (var (name, value) in extra)
        {
            merged[name] = value;
        }

        return merged;"""
MERGE_BODY_BEFORE_SCRUB = """        var combined = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (name, value) in parent)
        {
            combined[name] = value;
        }

        foreach (var (name, value) in extra)
        {
            combined[name] = value;
        }

        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in ScrubbedEnvironment.Scrub(combined))
        {
            merged[name] = value;
        }

        return merged;  // 变异 M1082-J"""
MERGE_BODY_NO_SCRUB = """        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in parent)
        {
            if (value is null)
            {
                continue;  // 变异 M1082-K
            }

            merged[name] = value;
        }

        foreach (var (name, value) in extra)
        {
            merged[name] = value;
        }

        return merged;"""

STDIO_INHERIT = "            InheritEnvironmentVariables = false,"
STDIO_INHERIT_OFF = "            InheritEnvironmentVariables = true,  // 变异 M1082-L"

STDIO_CWD = "            WorkingDirectory = config.Cwd.Length == 0 ? null : config.Cwd,"
STDIO_CWD_OFF = "            WorkingDirectory = config.Cwd,  // 变异 M1082-M"

STDIO_ARGS = "            Arguments = [.. config.Args],"
STDIO_ARGS_OFF = "            Arguments = [],  // 变异 M1082-N"

HTTP_MODE = "            TransportMode = HttpTransportMode.StreamableHttp,"
HTTP_MODE_OFF = "            TransportMode = HttpTransportMode.AutoDetect,  // 变异 M1082-O"

HTTP_ENDPOINT = "            Endpoint = endpoint,"
HTTP_ENDPOINT_OFF = '            Endpoint = new Uri("http://localhost/"),  // 变异 M1082-AD'

HTTP_HEADERS = "            AdditionalHeaders = headers,"
HTTP_HEADERS_OFF = "            AdditionalHeaders = new Dictionary<string, string>(),  // 变异 M1082-P"

INSTR_TRIM = "        var trimmed = (serverText ?? string.Empty).TrimEnd();"
INSTR_TRIM_OFF = "        var trimmed = serverText ?? string.Empty;  // 变异 M1082-Q"

INSTR_PREFIX = r'''            ? $"### MCP server: {serverName}\n\n{trimmed}"'''
INSTR_PREFIX_OFF = r'''            ? $"### MCP server: {serverName}\n{trimmed}"  // 变异 M1082-R'''

INSTR_EMPTY = """        var instructions = trimmed.Length > 0
            ? $"### MCP server: {serverName}\\n\\n{trimmed}"
            : string.Empty;
        if (Encoding.UTF8.GetByteCount(instructions) > maxInstructionBytes)"""
INSTR_EMPTY_OFF = """        var instructions = trimmed.Length > 0
            ? $"### MCP server: {serverName}\\n\\n{trimmed}"
            : $"### MCP server: {serverName}\\n\\n";  // 变异 M1082-S
        if (Encoding.UTF8.GetByteCount(instructions) > maxInstructionBytes)"""

INSTR_CAP = "        if (Encoding.UTF8.GetByteCount(instructions) > maxInstructionBytes)"
INSTR_CAP_OFF = "        if (Encoding.UTF8.GetByteCount(instructions) > maxInstructionBytes && DateTime.UtcNow.Ticks < 0)  // 变异 M1082-T"

CONNECT_TRY = """        try
        {
            var instructions = FormatInstructions(
                config.ServerName, client.ServerInstructions, config.MaxInstructionBytes);
            return new AcpMcpConnection(config, client, instructions);
        }
        catch (Exception)
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }"""
CONNECT_TRY_OFF = """        var instructions = FormatInstructions(
            config.ServerName, client.ServerInstructions, config.MaxInstructionBytes);  // 变异 M1082-U
        return new AcpMcpConnection(config, client, instructions);"""

CONNECT_POLICY_FIRST = """        _ = ResolveReconnectPolicy(config.Reconnect, $"mcp-client({config.ServerName}): reconnect");
        var transport = (transportFactory ?? CreateTransport)(config);"""
CONNECT_POLICY_FIRST_OFF = """        var transport = (transportFactory ?? CreateTransport)(config);
        _ = ResolveReconnectPolicy(config.Reconnect, $"mcp-client({config.ServerName}): reconnect");  // 变异 M1082-V"""

NO_TOOLS_GUARD = """        if (Client.ServerCapabilities?.Tools is null)
        {
            return [];
        }"""
NO_TOOLS_GUARD_OFF = """        if (Client.ServerCapabilities?.Tools is null && DateTime.UtcNow.Ticks < 0)  // 变异 M1082-W
        {
            return [];
        }"""

PUBLIC_NAME_MAP = "                AcpMcpClient.PublicToolName(_config.ServerName, protocol.Name),"
PUBLIC_NAME_MAP_OFF = "                protocol.Name,  // 变异 M1082-X"

DESCRIPTION_MAP = "                protocol.Description ?? string.Empty,"
DESCRIPTION_MAP_OFF = "                string.Empty,  // 变异 M1082-Y"

OUTPUT_SCHEMA_MAP = "                protocol.OutputSchema?.Clone()));"
OUTPUT_SCHEMA_MAP_OFF = "                protocol.InputSchema.Clone()));  // 变异 M1082-Z"

TIMEOUT_DEFAULT = "    public int ToolCallTimeoutMs { get; init; } = 60_000;"
TIMEOUT_DEFAULT_OFF = "    public int ToolCallTimeoutMs { get; init; } = 60_001;  // 变异 M1082-AA"

INSTR_BYTES_DEFAULT = "    public int MaxInstructionBytes { get; init; } = 32_768;"
INSTR_BYTES_DEFAULT_OFF = "    public int MaxInstructionBytes { get; init; } = 32_769;  // 变异 M1082-AB"

STDIO_ENV_LOOP = """        var environment = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (name, value) in BuildChildEnvironment(config.Env))
        {
            environment[name] = value;
        }"""
STDIO_ENV_LOOP_OFF = """        var environment = new Dictionary<string, string?>(StringComparer.Ordinal);
        _ = config.Env;  // 变异 M1082-AC"""

MUTATIONS = [
    ("M1082-A", CLIENT, NAME_LENGTH_GUARD, NAME_LENGTH_GUARD_OFF, {T_NAME}),
    ("M1082-B", CLIENT, NAME_IDENTITY, NAME_IDENTITY_OFF, {T_NAME}),
    ("M1082-C", CLIENT, NAME_PREFIX, NAME_PREFIX_OFF, {T_NAME}),
    ("M1082-D", CLIENT, NORMALIZE_CHAR, NORMALIZE_CHAR_OFF, {T_NAME}),
    ("M1082-E", CLIENT, POLICY_DEFAULTS, POLICY_DEFAULTS_OFF, {T_POLICY}),
    ("M1082-F", CLIENT, INITIAL_BOUND, INITIAL_BOUND_OFF, {T_POLICY}),
    ("M1082-G", CLIENT, MAX_DELAY_BOUND, MAX_DELAY_BOUND_OFF, {T_POLICY}),
    ("M1082-H", CLIENT, ORDERING, ORDERING_OFF, {T_POLICY}),
    ("M1082-I", CLIENT, MAX_ATTEMPTS, MAX_ATTEMPTS_OFF, {T_POLICY}),
    ("M1082-J", CLIENT, MERGE_BODY, MERGE_BODY_BEFORE_SCRUB, {T_ENV}),
    ("M1082-K", CLIENT, MERGE_BODY, MERGE_BODY_NO_SCRUB, {T_ENV}),
    ("M1082-L", CLIENT, STDIO_INHERIT, STDIO_INHERIT_OFF, {T_STDIO}),
    ("M1082-M", CLIENT, STDIO_CWD, STDIO_CWD_OFF, {T_STDIO}),
    ("M1082-N", CLIENT, STDIO_ARGS, STDIO_ARGS_OFF, {T_STDIO}),
    ("M1082-O", CLIENT, HTTP_MODE, HTTP_MODE_OFF, {T_HTTP}),
    ("M1082-P", CLIENT, HTTP_HEADERS, HTTP_HEADERS_OFF, {T_HTTP}),
    ("M1082-Q", CLIENT, INSTR_TRIM, INSTR_TRIM_OFF, {T_SDK}),
    ("M1082-R", CLIENT, INSTR_PREFIX, INSTR_PREFIX_OFF, {T_SDK}),
    ("M1082-S", CLIENT, INSTR_EMPTY, INSTR_EMPTY_OFF, {T_NOCAP}),
    ("M1082-T", CLIENT, INSTR_CAP, INSTR_CAP_OFF, {T_REJECT}),
    ("M1082-U", CLIENT, CONNECT_TRY, CONNECT_TRY_OFF, {T_REJECT}),
    ("M1082-V", CLIENT, CONNECT_POLICY_FIRST, CONNECT_POLICY_FIRST_OFF, {T_REJECT}),
    ("M1082-W", CLIENT, NO_TOOLS_GUARD, NO_TOOLS_GUARD_OFF, {T_NOCAP}),
    ("M1082-X", CLIENT, PUBLIC_NAME_MAP, PUBLIC_NAME_MAP_OFF, {T_SDK}),
    ("M1082-Y", CLIENT, DESCRIPTION_MAP, DESCRIPTION_MAP_OFF, {T_SDK}),
    ("M1082-Z", CLIENT, OUTPUT_SCHEMA_MAP, OUTPUT_SCHEMA_MAP_OFF, {T_SDK}),
    ("M1082-AA", MCP, TIMEOUT_DEFAULT, TIMEOUT_DEFAULT_OFF, {T_STDIO}),
    ("M1082-AB", MCP, INSTR_BYTES_DEFAULT, INSTR_BYTES_DEFAULT_OFF, {T_STDIO}),
    ("M1082-AC", CLIENT, STDIO_ENV_LOOP, STDIO_ENV_LOOP_OFF, {T_STDIO}),
    ("M1082-AD", CLIENT, HTTP_ENDPOINT, HTTP_ENDPOINT_OFF, {T_HTTP}),
]

FAIL_RE = re.compile(r"失败\s+Dsh\.Acp\.Tests\.([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)")


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:80]!r}")
    return text.replace(old, new, 1)


def build() -> tuple[int, str]:
    result = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "-m:1",
         "-nodeReuse:false", "-v", "quiet"],
        cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace",
        timeout=600, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
    )
    return result.returncode, result.stdout + result.stderr


def run() -> tuple[int, str]:
    try:
        result = subprocess.run(
            ["dotnet", "test", str(PROJECT), "--no-build", "--nologo",
             "-m:1", "-nodeReuse:false", "-v", "minimal"],
            cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace",
            timeout=180, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return result.returncode, result.stdout + result.stderr


def red_cases(output: str) -> set[str]:
    found: set[str] = set()
    for line in output.splitlines():
        if "失败 " not in line and "[FAIL]" not in line:
            continue
        match = FAIL_RE.search(line)
        if match:
            cls, method = match.groups()
            found.add(f"{cls}.{method}")
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


def main() -> int:
    originals = {path: read(path) for path in {m[1] for m in MUTATIONS}}
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1082")}
    rows = []
    try:
        for label, path, old, new, expected in MUTATIONS:
            if only and label not in only:
                continue
            base, newline = originals[path]
            write(path, replace_once(base, old, new), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, "INVALID_BUILD", set(), expected, set()))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                actual = red_cases(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                missed = expected - actual
                rows.append((label, verdict, actual, expected, missed))
                print(f"{label} {verdict} actual={sorted(actual)} missed={sorted(missed)}")
            finally:
                write(path, base, newline)
    finally:
        for path, (base, newline) in originals.items():
            write(path, base, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output
        and "失败:     0" in output
        and re.search(r"总计:\s*526", output) is not None
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for label, verdict, actual, expected, missed in rows:
        good = verdict == "RED" and not missed
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
