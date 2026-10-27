"""§154 的变异测试（`src/Dsh.Http.Proxy/ProxyResolver.cs`）。

单一工程、单一源文件，所以脚本比前几片简单：只跑 `Dsh.Http.Proxy.Tests`。
沿用的硬要求不变：

  1. 先建 pristine 并**校验基线全绿**；
  2. 还原用整文件复制 ＋ `os.utime`（`copy2` 保留旧 mtime 会让 MSBuild 跳过编译）；
  3. 片段出现次数 ≠ 1 记 INVALID；
  4. `run_all()` 先 `rmtree` 再 `snapshot()`；
  5. 编译用 `--no-incremental`（§152 M7 的假绿）。

各打一条通道：

  M1      ReadEnv 只读小写（没有大写兜底）
  M2      ReadEnv 把"空白"当成"给了"
  M3      不拒 SOCKS
  M4      支持集判反（http/https 反而被拒）
  M5      被拒的格子也走兜底
  M6      HTTPS 不退回 HTTP 代理
  M7      ALL_PROXY 不接受
  M8      绕过列表里的 `*` 不被原样保留
  M9      环回条目不去重
  M10     绕过条目上的端口不判
  M11     不剥前导 `.`
  M12     不认子域
  M13     绕过列表里的 `*` 条目不被认
  M15     `127.` 前缀也算环回（漏掉八位组范围）
  M16     `0.0.0.0` 不算本机
  M17     IPv4 映射的十六进制写法不算本机
  M18     `.localhost` 后缀不算本机
  M19     `ProxyForUrl` 不看环回
  M20     scheme 取错字段（https 拿 httpProxy）

一条**不可观测、没写**的：把 `PortOf` 里的 `|| url.Port < 0` 删掉。`IsDefaultPort`
已经把 http/https 的默认端口盖住了，而"`Port` 为负"只发生在 `ws:` 这类不认识的 scheme 上——
那种 URL 在 `ProxyForUrl` 里根本走不到 `BypassesProxy`（没有代理可给）。改它跑不出红，
真风险仍在，但**没有判据读得到那一行**，写了也是假绿。
"""

import os
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Http.Proxy"
PROJECT = REPO / "test" / "Dsh.Http.Proxy.Tests" / "Dsh.Http.Proxy.Tests.csproj"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-httpproxy-pristine")
LOCK = PRISTINE.parent / "mut-httpproxy.lock"

FILE = "ProxyResolver.cs"

MUTATIONS = [
    (
        "M1 ReadEnv 只读小写",
        "foreach (var name in (string[])[lower, lower.ToUpperInvariant()])",
        "foreach (var name in (string[])[lower])",
        ["TreatsABlankLowercaseValueAsUnset"],
    ),
    (
        "M2 ReadEnv 把空白当成给了",
        "if (!string.IsNullOrEmpty(value))",
        "if (value is not null)",
        ["TreatsABlankLowercaseValueAsUnset"],
    ),
    (
        "M3 不拒 SOCKS",
        "if (SocksSchemes.Contains(parsed.Scheme))",
        "if (SocksSchemes.Contains(parsed.Scheme) && parsed.Scheme.Length < 0)",
        ["ReportsASocksProxyInsteadOfSilentlyIgnoringIt"],
    ),
    (
        "M4 支持集判反",
        "if (!SupportedSchemes.Contains(parsed.Scheme))",
        "if (SupportedSchemes.Contains(parsed.Scheme))",
        ["ReportsAProxyUrlWhoseSchemeIsNeitherHttpNorSocks"],
    ),
    (
        "M5 被拒的格子也走兜底",
        "        if (own.Kind == CandidateKind.Rejected)\n"
        "        {\n"
        "            return null;\n"
        "        }",
        "        if (own.Kind == CandidateKind.Rejected && own.Value is not null)\n"
        "        {\n"
        "            return null;\n"
        "        }",
        ["KeepsASchemeDirectWhenItsOwnValueWasRefused"],
    ),
    (
        "M6 HTTPS 不退回 HTTP 代理",
        "var httpsProxy = ResolveScheme(envHttps, allValue, httpProxy);",
        "var httpsProxy = ResolveScheme(envHttps, allValue);",
        ["FallsHttpsBackToTheHttpProxyLast"],
    ),
    (
        "M7 ALL_PROXY 不接受",
        "var allValue = all.Kind == CandidateKind.Accepted ? all.Value : null;",
        "var allValue = all.Kind == CandidateKind.Accepted && all.Value is null ? all.Value : null;",
        ["BacksBothSchemesWithAllProxy"],
    ),
    (
        "M8 绕过列表里的 * 不被原样保留",
        '        if (entries.Contains("*", StringComparer.Ordinal))\n'
        "        {\n"
        '            return "*";\n'
        "        }",
        '        if (entries.Contains("*", StringComparer.Ordinal) && entries.Count < 0)\n'
        "        {\n"
        '            return "*";\n'
        "        }",
        ["KeepsABypassListOfEveryHostUnchanged"],
    ),
    (
        "M9 环回条目不去重",
        "entries.Concat(LoopbackNoProxy.Where(entry => !present.Contains(entry)))",
        "entries.Concat(LoopbackNoProxy)",
        ["DoesNotRepeatALoopbackEntryTheUserAlreadyListed"],
    ),
    (
        "M10 绕过条目上的端口不判",
        "if (entryPort is not null && entryPort != port)",
        "if (entryPort is not null && entryPort != port && entryPort.Length < 0)",
        ["DecidesWhetherABypassListExemptsAUrl"],
    ),
    (
        "M11 不剥前导点",
        "ProxyPatterns.LeadingDot().Replace(entryHost, string.Empty)",
        "entryHost",
        ["DecidesWhetherABypassListExemptsAUrl"],
    ),
    (
        "M12 不认子域",
        'if (host == candidate || host.EndsWith("." + candidate, StringComparison.Ordinal))',
        'if (host == candidate || (host.EndsWith("." + candidate, StringComparison.Ordinal) && candidate.Length < 0))',
        ["DecidesWhetherABypassListExemptsAUrl"],
    ),
    (
        "M13 绕过列表里的 * 条目不被认",
        'if (entry == "*")',
        'if (entry == "*" && entry.Length < 0)',
        ["DecidesWhetherABypassListExemptsAUrl"],
    ),
    (
        "M15 127 前缀也算环回",
        'return ProxyPatterns.LoopbackIpv4().IsMatch(host.StartsWith("::ffff:", StringComparison.Ordinal) ? host[7..] : host);',
        'return host.StartsWith("127.", StringComparison.Ordinal)'
        ' || ProxyPatterns.LoopbackIpv4().IsMatch(host.StartsWith("::ffff:", StringComparison.Ordinal) ? host[7..] : host);',
        ["RejectsAnOutOfRangeOctetInsteadOfReadingItAsLoopback"],
    ),
    (
        "M16 0.0.0.0 不算本机",
        'if (host is "::1" or "::" or "0.0.0.0")',
        'if (host is "::1" or "::")',
        ["NeverRoutesALoopbackHostThroughAProxy"],
    ),
    (
        "M17 IPv4 映射的十六进制写法不算本机",
        "        var mapped = ProxyPatterns.MappedIpv6().Match(host);\n        if (mapped.Success)",
        "        var mapped = ProxyPatterns.MappedIpv6().Match(host);\n        if (mapped.Success && host.Length < 0)",
        ["ReadsAnIpv4MappedAddressInEitherSpelling"],
    ),
    (
        "M18 .localhost 后缀不算本机",
        'if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal))',
        'if (host == "localhost" || (host.EndsWith(".localhost", StringComparison.Ordinal) && host.Length < 0))',
        ["NeverRoutesALoopbackHostThroughAProxy"],
    ),
    (
        "M19 ProxyForUrl 不看环回",
        "        if (IsLoopbackHost(url.Host))\n"
        "        {\n"
        "            return null;\n"
        "        }\n",
        "",
        ["NeverRoutesALoopbackHostThroughAProxy"],
    ),
    (
        "M20 scheme 取错字段",
        '        var proxy = url.Scheme == "https" ? policy.HttpsProxy\n'
        '            : url.Scheme == "http" ? policy.HttpProxy\n'
        "            : null;",
        '        var proxy = url.Scheme == "https" ? policy.HttpProxy\n'
        '            : url.Scheme == "http" ? policy.HttpsProxy\n'
        "            : null;",
        ["RoutesEachSchemeThroughItsOwnProxy"],
    ),
]


def run(cmd, timeout=None):
    try:
        done = subprocess.run(
            cmd,
            cwd=str(REPO),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
        )
    except subprocess.TimeoutExpired:
        for image in ("Dsh.Http.Proxy.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        return 124, f"<timeout after {timeout}s>"
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    for path in SRC.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        target = SRC / path.name
        if target.exists():
            shutil.copyfile(path, target)
            os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and ".Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summaries(output):
    return [
        line.strip()
        for line in output.splitlines()
        if line.startswith("已通过!") or line.startswith("失败!")
    ]


def probe():
    code, out = run(["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        return code, out
    return run(["dotnet", "test", str(PROJECT), "--no-build", "--nologo"], timeout=300)


def main():
    try:
        handle = os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
    except FileExistsError:
        print(f"ANOTHER RUN IN PROGRESS (lock: {LOCK}) -- 删掉锁文件再跑", flush=True)
        return 5

    os.write(handle, str(os.getpid()).encode("ascii"))
    os.close(handle)
    try:
        return run_all()
    finally:
        LOCK.unlink(missing_ok=True)


def run_all():
    for image in ("Dsh.Http.Proxy.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = run(["dotnet", "build", str(PROJECT), "--nologo"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    _, out = run(["dotnet", "test", str(PROJECT), "--no-build", "--nologo"], timeout=300)
    base = summaries(out)
    print("BASELINE TEST:", base, flush=True)
    if not base or any("失败:     0" not in line for line in base if line.startswith("失败!")):
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4
    if not any(line.startswith("已通过!") for line in base):
        print("BASELINE MISSING A SUMMARY -- aborting", flush=True)
        print(base, flush=True)
        return 4

    verdicts = []
    for label, old, new, expected in MUTATIONS:
        restore()
        target = SRC / FILE
        text = target.read_text(encoding="utf-8")

        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = probe()
        if " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        names = failed_tests(out)
        if names:
            hit = [name for name in expected if any(name in failed for failed in names)]
            mark = "RED" if hit else "RED-ELSEWHERE"
            print(f"{label}: {mark} -- {names[:4]}", flush=True)
            verdicts.append((label, mark, names))
        else:
            print(f"{label}: GREEN -- {summaries(out)}", flush=True)
            verdicts.append((label, "GREEN", []))

    restore()
    run(["dotnet", "build", str(PROJECT), "--nologo"])

    print("\n==== 汇总 ====", flush=True)
    red = sum(1 for _, verdict, _ in verdicts if verdict.startswith("RED"))
    for label, verdict, names in verdicts:
        print(f"  {verdict:<13} {label}", flush=True)
    print(f"\n红 {red} / 总 {len(verdicts)}", flush=True)
    return 0 if red == len(verdicts) else 1


if __name__ == "__main__":
    sys.exit(main())
