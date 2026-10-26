"""§143 / §145 的变异测试：`plugin-compatibility` / `profile-compatibility`。

模板照 §135–§142 那几份，四条硬要求原样保留：pristine 且**校验基线全绿**、还原用整文件复制
＋ `utime`、片段次数≠1 记 `INVALID`、`timeout` ＋ 单实例锁。

这一批动两个工程（`src/Dsh.Boot.AppBoot` 与 `src/Dsh.Config`），每条指定跑哪个测试工程。
除 M19 外全跑 `Dsh.Boot.AppBoot.Tests`（它编译时会连带编译 `Dsh.Config`）。

M1–M19 是 §143 的读/判定面；M20–M29 是 §145 的写侧（`setProfileVersionExemption`）。
每条打一条通道（括号里是应当变红的那条用例）：

  M1  空范围闸门失效（`''` / `' '` 被 semver 当成 `*`）        FailsClosedForAnIncompatibleOrMalformedRange
  M2  预发布不参与范围匹配                                    IncludesPrereleasesInSupportedSemverRanges
  M3  `engines.dsh` 满足时仍然继续看 peers                     EnginesDecidesAloneWhenSatisfied…
  M4  `engines.dsh` 判完不短路（继续往 peers 走）              EnginesDecidesAloneWhenSatisfied…
  M5  名字过滤只剩精确包名（不再认 `dsh-*`）                   ReturnsOnlyTheMismatches…
  M6  把**满足**的 peer 也记成未满足                            ReturnsOnlyTheMismatches…
  M7  `engines.dsh` 为 null 时放行（不报那条错）                 RejectsANonStringEnginesDsh
  M8  运行时版本校验被跳过（版本非法也能走完）                  RejectsAnInvalidExplicitRuntime…
  M9  身份字段只判"空串"、不判"全空白"                          RequiresIdentityOnAMismatch
  M10 豁免表命中就放行、不看版本是否相等                        ExemptsOnlyTheExactPluginAndRuntimeVersions
  M11 告警里豁免状态的两种措辞互换                              WarningRetainsMismatchDetailsAndRisk
  M12 `workspace:` 三个协议值不再等于"当前运行时"               UsesTheSourceRuntimeForWorkspaceProtocols
  M13 `IsExactVersion` 拿 `Raw` 比（`v1.2.3` 变规范）           RejectsNoncanonicalIdentities
  M14 包名锚点 `\\A`/`\\z` 换成 `^`/`$`（尾部换行能混进来）      RejectsNoncanonicalIdentities
  M15 读不了的兼容性文件被当成"没有这一层"                      ReportsAnUnreadablePermissionFile…
  M16 `rewritable` 恒为 true                                    KeepsTheAcceptedRecordsAndReportsOnlyTheRejectedOne
  M17 文件级形状错误静默返回空（不报那条告警）                  AuthorizesNothingForMalformedPermissions…
  M18 版本列表只要求是字符串、不要求是精确版本                  AuthorizesNothingForMalformedPermissions…
  M19 `JsonConfig.Dump(null)` 退回归零（顶层 null 又变 NRE）    WritesTopLevelNullAsTheJsonNullLiteral（跑 Config.Tests）

§145 写侧（十条）：

  M20 风险确认闸门反了                                        RequiresExplicitRiskAcknowledgement…
  M21 运行时新鲜度闸门去掉                                    RequiresExplicitRiskAcknowledgement…
  M22 撤销也要求点名当前运行时                                PersistsGrantsOwnerOnly…
  M23 `rewritable` 闸门去掉（改写读者拒收过的文件）             CreatesTheProfileDirectoryForAFirstGrant…
  M24 重复授权不去重                                          PersistsGrantsOwnerOnly…
  M25 撤光仍留空记录                                          PersistsGrantsOwnerOnly…
  M26 写回不加末尾换行                                        PersistsGrantsOwnerOnly…
  M27 值没走 `object` 树（列表被 ToString）                     PersistsGrantsOwnerOnly…
  M28 建目录不走接缝（顺序判据就看不见 mkdir）                  WritesThroughTheLockAndARandomSuffixSibling
  M29 写侧不校验身份（上游那 12 条一条都判不到）                RejectsANoncanonicalIdentityBeforeAnythingIsWritten

两条刻意的取舍：

  - **不给"豁免键用 `Satisfies` 比"单独写一条**：M10 已经把"命中即放行"这条通道打断了，
    再写一条同族的只会重复证明同一个位置。
  - **不给 `Describe` 的尾巴（`undefined` / `null`）写变异**：上游用例也只断言前缀，
    尾巴对不上不会变红——写一条不会红的变异等于自欺。
  - **不给 `0600` 权限位写变异**（§145）：那条断言上游与本题都写成「非 Windows 才判」，
    开发机是 Windows，改权限位在那台机器上**一条都不会红**。它不是「不重要」，是「这里量不到」。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
APPBOOT = REPO / "src" / "Dsh.Boot.AppBoot"
CONFIG = REPO / "src" / "Dsh.Config"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-compat-pristine")
LOCK = PRISTINE.parent / "mut-compat.lock"

PLUGIN = (APPBOOT, "PluginCompatibility.cs")
PROFILE = (APPBOOT, "ProfileCompatibility.cs")
JSONCONFIG = (CONFIG, "JsonConfig.cs")

APPBOOT_TESTS = "test/Dsh.Boot.AppBoot.Tests/Dsh.Boot.AppBoot.Tests.csproj"
CONFIG_TESTS = "test/Dsh.Config.Tests/Dsh.Config.Tests.csproj"

MUTATIONS = [
    (
        "M1 空范围闸门失效",
        PLUGIN,
        "        range.Trim().Length != 0 && SemVer.Satisfies(runtimeVersion, range, includePrereleases: true);\n",
        "        range.Length >= 0 && SemVer.Satisfies(runtimeVersion, range, includePrereleases: true);\n",
        ["FailsClosedForAnIncompatibleOrMalformedRange"],
        APPBOOT_TESTS,
    ),
    (
        "M2 预发布不参与范围匹配",
        PLUGIN,
        "SemVer.Satisfies(runtimeVersion, range, includePrereleases: true);\n",
        "SemVer.Satisfies(runtimeVersion, range, includePrereleases: false);\n",
        ["IncludesPrereleasesInSupportedSemverRanges"],
        APPBOOT_TESTS,
    ),
    (
        "M3 engines 满足时仍继续看 peers",
        PLUGIN,
        '        if (engines.TryGetValue("dsh", out var declaredRange))\n',
        '        if (engines.TryGetValue("dsh", out var declaredRange) && declaredRange is null)\n',
        ["EnginesDecidesAloneWhenSatisfiedIgnoringFailingPeers"],
        APPBOOT_TESTS,
    ),
    (
        "M4 engines 判完不短路",
        PLUGIN,
        '            if (!Satisfies(runtimeVersion, text)) requirements["engines.dsh"] = text;\n'
        "            return requirements;\n",
        '            if (!Satisfies(runtimeVersion, text)) requirements["engines.dsh"] = text;\n',
        ["EnginesDecidesAloneWhenSatisfiedIgnoringFailingPeers"],
        APPBOOT_TESTS,
    ),
    (
        "M5 名字过滤只剩精确包名",
        PLUGIN,
        "            if (name != RuntimePackage && !name.StartsWith(RuntimePackagePrefix, StringComparison.Ordinal))\n",
        "            if (name != RuntimePackage)\n",
        # 期望落点实测是这条：`IgnoresUnrelatedNames…` 里那几个名字（`@deepseek-ai/dshx`、`dsh`）
        # 无论带不带前缀都过不了过滤，所以它**不**会红——当初把期望写成它只是顺手的误判。
        ["ReturnsOnlyTheMismatchesInDeclarationOrder"],
        APPBOOT_TESTS,
    ),
    (
        "M6 满足的 peer 也算未满足",
        PLUGIN,
        "            if (!Satisfies(runtimeVersion, requirement)) requirements[name] = range;\n",
        "            if (Satisfies(runtimeVersion, requirement)) requirements[name] = range;\n",
        ["ReturnsOnlyTheMismatchesInDeclarationOrder"],
        APPBOOT_TESTS,
    ),
    (
        "M7 engines.dsh 为 null 时不再报错",
        PLUGIN,
        "            if (declaredRange is not string text)\n"
        "            {\n"
        '                throw new InvalidOperationException("Plugin manifest engines.dsh must be a string");\n'
        "            }\n",
        # 第一版写成 `&& declaredRange is not null`，编不过（`text` 可能未赋值 ⇒ CS0165）。
        # 换成"在块里放行 null"：`text` 仍然在唯一继续往下走的分支上被赋值。
        "            if (declaredRange is not string text)\n"
        "            {\n"
        "                if (declaredRange is null) return requirements;\n"
        '                throw new InvalidOperationException("Plugin manifest engines.dsh must be a string");\n'
        "            }\n",
        ["RejectsANonStringEnginesDsh"],
        APPBOOT_TESTS,
    ),
    (
        "M8 运行时版本校验被跳过",
        PLUGIN,
        "        RuntimeVersionOf(runtimeVersion);\n",
        # 恒假但**不是编译期常量**的比较：既不触发 CS0162，又保住 `RuntimeVersionOf` 不变成
        # "从未使用"（那会让 `IDE0051` 以错误的形式出现，得到 BUILD-FAILED 而不是红灯）。
        "        if (runtimeVersion.Length < 0) RuntimeVersionOf(runtimeVersion);\n",
        ["RejectsAnInvalidExplicitRuntimeEvenWithoutPeers"],
        APPBOOT_TESTS,
    ),
    (
        "M9 身份字段不判全空白",
        PLUGIN,
        "        if (value is not string text || text.Trim().Length == 0)\n",
        "        if (value is not string text || text.Length == 0)\n",
        ["RequiresIdentityOnAMismatch"],
        APPBOOT_TESTS,
    ),
    (
        "M10 豁免命中即放行",
        PLUGIN,
        "            && Contains(allowed, runtimeVersion);\n",
        "            && (allowed.Count >= 0 || Contains(allowed, runtimeVersion));\n",
        ["ExemptsOnlyTheExactPluginAndRuntimeVersions"],
        APPBOOT_TESTS,
    ),
    (
        "M11 豁免状态措辞互换",
        PLUGIN,
        '{(issue.Exempted ? "active" : "not active")}',
        '{(issue.Exempted ? "not active" : "active")}',
        ["WarningRetainsMismatchDetailsAndRisk"],
        APPBOOT_TESTS,
    ),
    (
        "M12 workspace 协议不再等于当前运行时",
        PLUGIN,
        "            var requirement = Contains(WorkspaceProtocols, range) ? runtimeVersion : range;\n",
        "            var requirement = Contains(WorkspaceProtocols, range) && range.Length < 0 ? runtimeVersion : range;\n",
        ["UsesTheSourceRuntimeForWorkspaceProtocols"],
        APPBOOT_TESTS,
    ),
    (
        "M13 IsExactVersion 拿 Raw 比",
        PROFILE,
        "        return string.Equals(value, parsed.Build.Count == 0\n"
        "            ? parsed.Version\n"
        "            : $\"{parsed.Version}+{string.Join('.', parsed.Build)}\", StringComparison.Ordinal);\n",
        "        return string.Equals(value, parsed.Raw, StringComparison.Ordinal);\n",
        ["RejectsNoncanonicalIdentities"],
        APPBOOT_TESTS,
    ),
    (
        "M14 包名锚点换成 ^ $",
        PROFILE,
        r'@"\A(?:@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*\z"',
        r'@"^(?:@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*$"',
        ["RejectsNoncanonicalIdentities"],
        APPBOOT_TESTS,
    ),
    (
        "M15 读不了的文件当成没有这一层",
        PROFILE,
        "        catch (Exception error) when (error is IOException or UnauthorizedAccessException)\n"
        "        {\n"
        '            return Unreadable(filename, $"cannot be read ({error.Message})");\n'
        "        }\n",
        "        catch (Exception error) when (error is IOException or UnauthorizedAccessException)\n"
        "        {\n"
        "            return new Snapshot(EmptyExemptions(), [], rewritable: true);\n"
        "        }\n",
        ["ReportsAnUnreadablePermissionFileInsteadOfFailingTheProfile"],
        APPBOOT_TESTS,
    ),
    (
        "M16 rewritable 恒为 true",
        PROFILE,
        "        return new Snapshot(exemptions, warnings, warnings.Count == 0);\n",
        "        return new Snapshot(exemptions, warnings, warnings.Count >= 0);\n",
        ["KeepsTheAcceptedRecordsAndReportsOnlyTheRejectedOne"],
        APPBOOT_TESTS,
    ),
    (
        "M17 文件级形状错误静默返回",
        PROFILE,
        '            return Unreadable(filename, "must map exact package@version keys to DSH version lists");\n',
        "            return new Snapshot(EmptyExemptions(), [], rewritable: true);\n",
        ["AuthorizesNothingForMalformedPermissionsAndReportsThem"],
        APPBOOT_TESTS,
    ),
    (
        "M18 版本列表不判精确",
        PROFILE,
        "            if (row is not string version || !IsExactVersion(version)) return false;\n",
        "            if (row is not string version) return false;\n",
        ["AuthorizesNothingForMalformedPermissionsAndReportsThem"],
        APPBOOT_TESTS,
    ),
    (
        "M19 顶层 null 退回归零",
        JSONCONFIG,
        '    public static string Dump(object? value) => value is null ? "null" : Format(value).ToJsonString(Indented);\n',
        "    public static string Dump(object? value) => Format(value).ToJsonString(Indented);\n",
        ["WritesTopLevelNullAsTheJsonNullLiteral"],
        CONFIG_TESTS,
    ),
    # ---- §145：写侧（`setProfileVersionExemption`）----
    (
        "M20 风险确认闸门反了",
        PROFILE,
        "        if (enabled && !acceptRisk)\n",
        "        if (enabled && acceptRisk)\n",
        ["RequiresExplicitRiskAcknowledgementAndTheRunningRuntimeForAGrant"],
        APPBOOT_TESTS,
    ),
    (
        "M21 运行时新鲜度闸门去掉",
        PROFILE,
        "        if (enabled && !string.Equals(runtimeVersion, currentRuntimeVersion, StringComparison.Ordinal))\n",
        # 恒假但**不是编译期常量**，而且两个参数都还被用到（只留一个 `Length < 0` 会让另一个
        # 变成"未使用参数"，风格分析可能直接判 BUILD-FAILED 而不是红灯）。
        "        if (enabled && runtimeVersion.Length < 0 && currentRuntimeVersion.Length < 0)\n",
        ["RequiresExplicitRiskAcknowledgementAndTheRunningRuntimeForAGrant"],
        APPBOOT_TESTS,
    ),
    (
        "M22 撤销也要求点名当前运行时",
        PROFILE,
        "        if (enabled && !string.Equals(runtimeVersion, currentRuntimeVersion, StringComparison.Ordinal))\n",
        "        if (!string.Equals(runtimeVersion, currentRuntimeVersion, StringComparison.Ordinal))\n",
        ["PersistsGrantsOwnerOnlyAndRevokesOneRuntimeWithoutLosingTheOthers"],
        APPBOOT_TESTS,
    ),
    (
        "M23 rewritable 闸门去掉",
        PROFILE,
        "                if (!current.Rewritable)\n",
        "                if (current.Warnings.Count < 0)\n",
        ["CreatesTheProfileDirectoryForAFirstGrantAndRefusesToWidenMalformedPermissions"],
        APPBOOT_TESTS,
    ),
    (
        "M24 重复授权不去重",
        PROFILE,
        "                    if (!next.Contains(runtimeVersion, StringComparer.Ordinal)) next.Add(runtimeVersion);\n",
        "                    next.Add(runtimeVersion);\n",
        ["PersistsGrantsOwnerOnlyAndRevokesOneRuntimeWithoutLosingTheOthers"],
        APPBOOT_TESTS,
    ),
    (
        "M25 撤光仍留空记录",
        PROFILE,
        "                    if (retained.Count == 0) exemptions.Remove(packageVersion);\n"
        "                    else exemptions[packageVersion] = retained;\n",
        "                    exemptions[packageVersion] = retained;\n",
        ["PersistsGrantsOwnerOnlyAndRevokesOneRuntimeWithoutLosingTheOthers"],
        APPBOOT_TESTS,
    ),
    (
        "M26 写回不加末尾换行",
        PROFILE,
        '        return JsonConfig.Dump(tree) + "\\n";\n',
        "        return JsonConfig.Dump(tree);\n",
        ["PersistsGrantsOwnerOnlyAndRevokesOneRuntimeWithoutLosingTheOthers"],
        APPBOOT_TESTS,
    ),
    (
        "M27 值没走 object 树",
        PROFILE,
        "            tree[key] = new List<string>(versions);\n",
        # 把列表本身 `ToString()` 进去：`key` 与 `versions` 都还在用（不触发未使用告警），
        # 而写出来的是 `"System.Collections.Generic.List..."`。
        "            tree[key] = versions.ToString();\n",
        ["PersistsGrantsOwnerOnlyAndRevokesOneRuntimeWithoutLosingTheOthers"],
        APPBOOT_TESTS,
    ),
    (
        "M28 建目录不走接缝",
        PROFILE,
        "        (fileSystem ?? PhysicalFileSystem.Instance).CreateDirectory(profileDir, mode: null);\n",
        "        _ = Directory.CreateDirectory(profileDir);\n",
        ["WritesThroughTheLockAndARandomSuffixSibling"],
        APPBOOT_TESTS,
    ),
    (
        "M29 写侧不校验身份",
        PROFILE,
        "        ValidateVersionExemption(packageVersion, runtimeVersion);\n",
        "        if (packageVersion.Length < 0) ValidateVersionExemption(packageVersion, runtimeVersion);\n",
        ["RejectsANoncanonicalIdentityBeforeAnythingIsWritten"],
        APPBOOT_TESTS,
    ),
]


def run(args, timeout=None):
    done = subprocess.run(
        args,
        cwd=str(REPO),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout,
    )
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    if not PRISTINE.exists():
        PRISTINE.mkdir(parents=True)
    for directory in (APPBOOT, CONFIG):
        for path in directory.glob("*.cs"):
            shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        for directory in (APPBOOT, CONFIG):
            if (directory / path.name).exists():
                destination = directory / path.name
                shutil.copyfile(path, destination)
                os.utime(destination, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and ".Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        if line.startswith("已通过!") or line.startswith("失败!"):
            return line.strip()
    return "<no summary line>"


def baseline():
    for tests in (APPBOOT_TESTS, CONFIG_TESTS):
        code, out = run(["dotnet", "build", str(REPO / tests), "-v", "q", "--nologo"])
        if code != 0:
            print(f"BASELINE BUILD FAILED ({tests}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return False

    for tests in (APPBOOT_TESTS, CONFIG_TESTS):
        code, out = run(["dotnet", "test", str(REPO / tests), "--no-build", "--nologo"])
        line = summary(out)
        print(f"BASELINE {Path(tests).parent.name}: {line}", flush=True)
        match = re.search(r"失败:\s*(\d+)", line)
        if code != 0 or match is None or int(match.group(1)) != 0:
            print("BASELINE IS RED -- aborting", flush=True)
            return False

    return True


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
    for image in ("Dsh.Boot.AppBoot.Tests.exe", "Dsh.Config.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    # **先丢旧快照再拍新的**，不能先 restore：上一次运行留下的 pristine 是**上一轮**的源码，
    # 用它去还原会把这一轮刚写的代码盖掉（§145 实测踩到：基线编不过，报的却是
    # 「SetVersionExemptionAsync 未定义」——它被上一轮的快照覆盖了）。
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    if not baseline():
        return 3

    wanted = [arg.upper() for arg in sys.argv[1:]]
    chosen = [m for m in MUTATIONS if not wanted or m[0].split()[0] in wanted]
    print(f"selected {len(chosen)}/{len(MUTATIONS)} mutations", flush=True)

    verdicts = []
    for label, (directory, filename), old, new, expected, tests in chosen:
        restore()
        target = directory / filename
        text = target.read_text(encoding="utf-8")

        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = run(["dotnet", "build", str(REPO / tests), "-v", "q", "--nologo"])
        if code != 0:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run(["dotnet", "test", str(REPO / tests), "--no-build", "--nologo"], timeout=240)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        landed = [name for name in expected if any(name in red for red in reds)]
        print(f"{label}: {state} | failed={reds[:4]} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    shutil.rmtree(PRISTINE, ignore_errors=True)
    snapshot()
    restore()
    for tests in (APPBOOT_TESTS, CONFIG_TESTS):
        code, _ = run(["dotnet", "build", str(REPO / tests), "-v", "q", "--nologo"])
        print(f"RESTORE BUILD {Path(tests).parent.name}: {'ok' if code == 0 else 'FAILED'}", flush=True)
        code, out = run(["dotnet", "test", str(REPO / tests), "--no-build", "--nologo"])
        print(f"RESTORE TEST {Path(tests).parent.name}: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
