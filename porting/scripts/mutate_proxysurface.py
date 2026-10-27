"""§154/B4.20 的变异测试（`PolicyWebProxy.cs` ＋ `ChildEnvironment.cs`）。

沿用的硬要求（与 `mutate_httpproxy.py` 一致）：

  1. 先建 pristine 并**校验基线全绿**；
  2. 还原用整文件复制 ＋ `os.utime`（`copy2` 保留旧 mtime 会让 MSBuild 跳过编译）；
  3. 片段出现次数 ≠ 1 记 INVALID；
  4. `run_all()` 先 `rmtree` 再 `snapshot()`；
  5. 编译用 `--no-incremental`（§152 M7 的假绿）。

这一片有**两个**源文件，所以每条变异标明它改哪个。

各打一条通道：

  M1   `GetProxy` 直连时返回 destination（而不是 null）
  M2   `GetProxy` 不看判定，直接取策略里的代理（绕过列表与环回都失效）
  M3   `IsBypassed` 恒 false
  M4   `IsBypassed` 恒 true
  M5   `IsBypassed` 只看绕过列表（漏掉环回）
  M6   `Credentials` 默认给系统默认凭据（userinfo 的载体差被抹平）
  M8   `named` 恒 false（总是交给子进程解析结果）
  M9   `named` 恒 true（总是交给子进程用户的值）
  M10  `noProxy` 也按"用户命名过"算（绕过列表不再归一）
  M11  未命名的大小写写成空串（而不是 null ⇒ 删除）
  M12  不判 `Source == None`（直连策略也往子进程环境里写键）
  M13  `Resolved` 的 noProxy 取错格（拿 http 代理顶替绕过列表）
  M14  `ClearedProxyEnv` 只覆盖 6 个策略名（漏掉 ALL_PROXY）
  M15  `ClearedProxyEnv` 的值给空串（而不是 null）
  M16  多写一个 `NODE_USE_ENV_PROXY`（Node 专有标志位）

一条**跑绿、已删**：`M7 GetProxy 不拒空目标`（去掉 `ArgumentNullException.ThrowIfNull(destination)`）。
`ProxyResolver.ProxyForUrl` 自己第一句就是 `ThrowIfNull(url)`，所以外层删掉之后
`RejectsAMissingDestination` 照样过——**这道闸门被另一道兜底了**。行为不变 ⇒ 没有判据读得到
那一行，写了就是假绿。外层检查留着（公开方法显式拒绝 null 是意图），但不拿它当变异。
"""

import os
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Http.Proxy"
PROJECT = REPO / "test" / "Dsh.Http.Proxy.Tests" / "Dsh.Http.Proxy.Tests.csproj"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-proxysurface-pristine")
LOCK = PRISTINE.parent / "mut-proxysurface.lock"

WEBPROXY = "PolicyWebProxy.cs"
CHILD = "ChildEnvironment.cs"

MUTATIONS = [
    (
        "M1 GetProxy 直连时返回 destination",
        WEBPROXY,
        "            ? new Uri(proxy, UriKind.Absolute)\n            : null;",
        "            ? new Uri(proxy, UriKind.Absolute)\n            : destination;",
        ["IsDirectForABypassedUrl"],
    ),
    (
        "M2 GetProxy 不看判定",
        WEBPROXY,
        "        return ProxyResolver.ProxyForUrl(Policy, destination) is { } proxy\n"
        "            ? new Uri(proxy, UriKind.Absolute)\n"
        "            : null;",
        "        var proxy = Policy.HttpsProxy ?? Policy.HttpProxy;\n"
        "        return proxy is null ? null : new Uri(proxy, UriKind.Absolute);",
        ["NeverBorrowsTheOtherSchemesProxy"],
    ),
    (
        "M3 IsBypassed 恒 false",
        WEBPROXY,
        "        return ProxyResolver.ProxyForUrl(Policy, host) is null;",
        "        return ProxyResolver.ProxyForUrl(Policy, host) is null && host.Scheme.Length < 0;",
        ["IsDirectForABypassedUrl"],
    ),
    (
        "M4 IsBypassed 恒 true",
        WEBPROXY,
        "        return ProxyResolver.ProxyForUrl(Policy, host) is null;",
        "        return ProxyResolver.ProxyForUrl(Policy, host) is not null || Policy.NoProxy.Length >= 0;",
        ["AgreesWithItselfOnWhetherAUrlIsProxied"],
    ),
    (
        "M5 IsBypassed 只看绕过列表",
        WEBPROXY,
        "        return ProxyResolver.ProxyForUrl(Policy, host) is null;",
        "        return ProxyResolver.BypassesProxy(Policy.NoProxy, host);",
        ["IsDirectForALoopbackUrlUnderAPolicyThatProxiesEverything"],
    ),
    (
        "M6 Credentials 默认给系统凭据",
        WEBPROXY,
        "    public ICredentials? Credentials { get; set; }",
        "    public ICredentials? Credentials { get; set; } = CredentialCache.DefaultCredentials;",
        ["LeavesCredentialsUnsetWhileKeepingTheUserInfoOnTheUri"],
    ),
    (
        "M8 named 恒 false",
        CHILD,
        "            var named = field != \"noProxy\"\n"
        "                && names.Any(name => inherited.TryGetValue(name, out var value) && value is not null);",
        "            var named = field != \"noProxy\" && names.Count < 0;",
        ["HandsTheChildTheUsersOwnValueRatherThanThisProcessNormalization"],
    ),
    (
        "M9 named 恒 true",
        CHILD,
        "            var named = field != \"noProxy\"\n"
        "                && names.Any(name => inherited.TryGetValue(name, out var value) && value is not null);",
        "            var named = field != \"noProxy\" && names.Count >= 0;",
        ["FillsASchemeTheUserNamedInNeitherCasing"],
    ),
    (
        "M10 noProxy 也按用户命名过算",
        CHILD,
        "            var named = field != \"noProxy\"\n"
        "                && names.Any(name => inherited.TryGetValue(name, out var value) && value is not null);",
        "            var named = names.Any(name => inherited.TryGetValue(name, out var value) && value is not null);",
        ["HandsTheChildTheUsersOwnValueRatherThanThisProcessNormalization"],
    ),
    (
        "M11 未命名的大小写写成空串",
        CHILD,
        "                overlay[name] = named ? inherited.GetValueOrDefault(name) : resolved;",
        "                overlay[name] = (named ? inherited.GetValueOrDefault(name) : resolved) ?? string.Empty;",
        ["RemovesTheCasingTheUserDidNotNameRatherThanEmptyingIt"],
    ),
    (
        "M12 不判 Source == None",
        CHILD,
        "if (policy is null || policy.Source == ProxyPolicySource.None || inherited is null)",
        "if (policy is null || inherited is null)",
        ["AddsNothingWhenThePolicyProxiesNothing"],
    ),
    (
        "M13 Resolved 的 noProxy 取错格",
        CHILD,
        '        "noProxy" => policy.NoProxy,',
        '        "noProxy" => policy.HttpProxy,',
        ["HandsTheChildTheUsersOwnValueRatherThanThisProcessNormalization"],
    ),
    (
        "M14 ClearedProxyEnv 只覆盖 6 个策略名",
        CHILD,
        "        foreach (var name in ProxyResolver.ProxyEnvNames)\n        {\n            overlay[name] = null;\n        }",
        "        foreach (var names in ProxyResolver.PolicyEnvNames.Values)\n"
        "        {\n"
        "            foreach (var name in names) overlay[name] = null;\n"
        "        }",
        ["ClearedProxyEnvNamesEveryProxyVariableForRemoval"],
    ),
    (
        "M15 ClearedProxyEnv 的值给空串",
        CHILD,
        "        foreach (var name in ProxyResolver.ProxyEnvNames)\n        {\n            overlay[name] = null;\n        }",
        "        foreach (var name in ProxyResolver.ProxyEnvNames)\n        {\n            overlay[name] = string.Empty;\n        }",
        ["ClearedProxyEnvNamesEveryProxyVariableForRemoval"],
    ),
    (
        "M16 多写一个 NODE_USE_ENV_PROXY",
        CHILD,
        "        return overlay;\n    }\n\n    /// <summary>某一格在策略里的值。</summary>",
        "        overlay[\"NODE_USE_ENV_PROXY\"] = \"1\";\n"
        "        return overlay;\n    }\n\n    /// <summary>某一格在策略里的值。</summary>",
        ["WritesNoNodeOnlyFlag"],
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
    for label, file, old, new, expected in MUTATIONS:
        restore()
        target = SRC / file
        text = target.read_text(encoding="utf-8")

        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = probe()
        if code != 0 and " error " in out:
            print(f"{label}: BUILD-FAILED", flush=True)
            for line in out.splitlines():
                if " error " in line:
                    print("    " + line.strip(), flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        hits = failed_tests(out)
        red = bool(hits) or any(line.startswith("失败!") for line in summaries(out))
        missing = [name for name in expected if not any(name in hit for hit in hits)]
        verdicts.append((label, "RED" if red and not missing else "GREEN", hits))
        state = "RED" if red and not missing else "GREEN"
        print(f"{label}: {state} -- {hits}", flush=True)

    restore()
    print("\n==== 汇总 ====", flush=True)
    for label, state, hits in verdicts:
        print(f"  {state:<13} {label}", flush=True)
    reds = sum(1 for _, state, _ in verdicts if state == "RED")
    print(f"\n红 {reds} / 总 {len(verdicts)}", flush=True)
    return 0 if reds == len(verdicts) else 1


if __name__ == "__main__":
    sys.exit(main())
