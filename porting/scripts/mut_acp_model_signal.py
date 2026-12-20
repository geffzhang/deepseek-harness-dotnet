r"""§1095 变异：model-control 配置面的 signal 透传与并发目录列举。

判据：Dsh.Acp.Tests 632 条中本刀新增的 §1095 判据与既有目录隔离判据。
按用户口径只实跑本脚本必要子集，其余既有脚本未跑单列。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SRC_ACP = REPO / "src/Dsh.Acp"
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "acp": (
        REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj",
        "Dsh.Acp.Tests",
        632,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(target: str, name: str, method: str) -> str:
    return f"{name}.{method}"


MODEL = "AcpModelControlTests"
SESSION = "AcpSessionTests"
BRIDGE = "AcpBridgeHandlersTests"

OPTIONS_TOKEN = t("acp", MODEL, "OptionsForwardsTheRequestTokenToCatalogQueries")
SET_TOKEN = t("acp", MODEL, "SetForwardsTheRequestTokenToCatalogQueries")
CONCURRENT = t("acp", MODEL, "OptionsStartsProviderCatalogListingsConcurrentlyAndKeepsProviderOrder")
FROM_RUNTIME = t("acp", MODEL, "FromLlmRuntimeForwardsTheRequestTokenToRuntimeQueries")
CATALOG_UNAVAILABLE = t("acp", MODEL, "KeepsTheSelectedRouteWhenItsProviderCatalogIsUnavailable")
SESSION_CONFIG = t("acp", SESSION, "ConfigSurfacesForwardTheRequestTokenToTheBoundControl")
SESSION_NEW = t("acp", SESSION, "NewForwardsTheRequestTokenToSessionConfigOptions")
SESSION_RESUME = t("acp", SESSION, "ResumeForwardsTheRequestTokenToSessionConfigOptions")
BRIDGE_SET = t("acp", BRIDGE, "SessionSetConfigOptionForwardsTheRequestTokenToTheControl")
BRIDGE_RESUME_FALLBACK = t("acp", BRIDGE, "SessionResumeFallbackForwardsTheRequestTokenToControlOptions")

MUTATIONS = [
    (
        "M1095-A",
        "acp",
        SRC_ACP / "AcpModelControl.cs",
        """    public ValueTask<IReadOnlyList<AcpConfigOption>> OptionsAsync(
        CancellationToken cancellationToken = default) =>
        new(Serialize(async () => (await StateAsync(cancellationToken)).Options));""",
        """    public ValueTask<IReadOnlyList<AcpConfigOption>> OptionsAsync(
        CancellationToken cancellationToken = default) =>
        new(Serialize(async () => (await StateAsync(default)).Options));""",
        {OPTIONS_TOKEN, FROM_RUNTIME, SESSION_CONFIG, SESSION_NEW, SESSION_RESUME, BRIDGE_RESUME_FALLBACK},
    ),
    (
        "M1095-B",
        "acp",
        SRC_ACP / "AcpModelControl.cs",
        """    public ValueTask<IReadOnlyList<AcpConfigOption>> SetAsync(
        string configId, object? value, CancellationToken cancellationToken = default) =>
        new(Serialize(() => SetCoreAsync(configId, value, cancellationToken)));""",
        """    public ValueTask<IReadOnlyList<AcpConfigOption>> SetAsync(
        string configId, object? value, CancellationToken cancellationToken = default) =>
        new(Serialize(() => SetCoreAsync(configId, value, default)));""",
        {SET_TOKEN, SESSION_CONFIG, SESSION_NEW, BRIDGE_SET},
    ),
    (
        "M1095-C",
        "acp",
        SRC_ACP / "AcpModelControl.cs",
        "        var call = await _catalog.ResolveCallConfig(selection, cancellationToken);",
        "        var call = await _catalog.ResolveCallConfig(selection, default);",
        {
            OPTIONS_TOKEN,
            SET_TOKEN,
            FROM_RUNTIME,
            SESSION_CONFIG,
            SESSION_NEW,
            SESSION_RESUME,
            BRIDGE_SET,
            BRIDGE_RESUME_FALLBACK,
        },
    ),
    (
        "M1095-D",
        "acp",
        SRC_ACP / "AcpModelControl.cs",
        """            var info = await _catalog.ResolveModelInfo(
                current.Provider, current.Model, cancellationToken);""",
        """            var info = await _catalog.ResolveModelInfo(
                current.Provider, current.Model, default);""",
        {SET_TOKEN, SESSION_CONFIG, SESSION_NEW, BRIDGE_SET},
    ),
    (
        "M1095-E",
        "acp",
        SRC_ACP / "AcpModelControl.cs",
        """            var info = await _catalog.ResolveModelInfo(
                resolved.Provider, resolved.Model, cancellationToken);""",
        """            var info = await _catalog.ResolveModelInfo(
                resolved.Provider, resolved.Model, default);""",
        {
            OPTIONS_TOKEN,
            SET_TOKEN,
            FROM_RUNTIME,
            SESSION_CONFIG,
            SESSION_NEW,
            SESSION_RESUME,
            BRIDGE_SET,
            BRIDGE_RESUME_FALLBACK,
        },
    ),
    (
        "M1095-F",
        "acp",
        SRC_ACP / "AcpModelControl.cs",
        "        return (await StateAsync(cancellationToken)).Options;",
        "        return (await StateAsync(default)).Options;",
        {SET_TOKEN, SESSION_CONFIG, SESSION_NEW, BRIDGE_SET},
    ),
    (
        "M1095-G",
        "acp",
        SRC_ACP / "AcpModelControl.cs",
        """            resolved = await ResolveSelectionAsync(selected, cancellationToken);
            _hasResolvedState = true;""",
        """            resolved = await ResolveSelectionAsync(selected, default);
            _hasResolvedState = true;""",
        {
            OPTIONS_TOKEN,
            SET_TOKEN,
            FROM_RUNTIME,
            SESSION_CONFIG,
            SESSION_NEW,
            SESSION_RESUME,
            BRIDGE_SET,
            BRIDGE_RESUME_FALLBACK,
        },
    ),
    (
        "M1095-H",
        "acp",
        SRC_ACP / "AcpModelControl.cs",
        """        var providers = _catalog.ListProviders();
        var listings = new Task<IReadOnlyList<LlmModelInfo>>[providers.Count];
        for (var i = 0; i < providers.Count; i++)
        {
            listings[i] = ListModelsAsync(providers[i]);
        }

        var catalog = await Task.WhenAll(listings);""",
        """        var providers = _catalog.ListProviders();
        var catalog = new IReadOnlyList<LlmModelInfo>[providers.Count];
        for (var i = 0; i < providers.Count; i++)
        {
            catalog[i] = await ListModelsAsync(providers[i]);
        }""",
        {CONCURRENT},
    ),
    (
        "M1095-I",
        "acp",
        SRC_ACP / "AcpModelControl.cs",
        """                }, cancellationToken)),""",
        """                }, default)),""",
        {FROM_RUNTIME},
    ),
    (
        "M1095-J",
        "acp",
        SRC_ACP / "AcpModelControl.cs",
        """                llm.ResolveModelInfoAsync(provider, model, cancellationToken)));""",
        """                llm.ResolveModelInfoAsync(provider, model)));""",
        {FROM_RUNTIME},
    ),
    (
        "M1095-K",
        "acp",
        SRC_ACP / "AcpSession.cs",
        """        AssertActive();
        return RequireModelControl().OptionsAsync(cancellationToken);""",
        """        AssertActive();
        return RequireModelControl().OptionsAsync();""",
        {SESSION_CONFIG, SESSION_NEW, SESSION_RESUME},
    ),
    (
        "M1095-L",
        "acp",
        SRC_ACP / "AcpSession.cs",
        """        ArgumentNullException.ThrowIfNull(configId);
        AssertActive();
        return RequireModelControl().SetAsync(configId, value, cancellationToken);""",
        """        ArgumentNullException.ThrowIfNull(configId);
        AssertActive();
        return RequireModelControl().SetAsync(configId, value);""",
        {SESSION_CONFIG, SESSION_NEW},
    ),
    (
        "M1095-M",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                        return await owned.SetConfigAsync(configId, value, cancellationToken).ConfigureAwait(false);""",
        """                        return await owned.SetConfigAsync(configId, value).ConfigureAwait(false);""",
        {SESSION_NEW},
    ),
    (
        "M1095-N",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                    return await control.SetAsync(configId, value, cancellationToken).ConfigureAwait(false);""",
        """                    return await control.SetAsync(configId, value).ConfigureAwait(false);""",
        {BRIDGE_SET},
    ),
    (
        "M1095-O",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                options = owned is not null && owned.ModelControl is not null
                    ? await owned.ConfigOptionsAsync(cancellationToken).ConfigureAwait(false)
                    : configOptionsFactory is null""",
        """                options = owned is not null && owned.ModelControl is not null
                    ? await owned.ConfigOptionsAsync().ConfigureAwait(false)
                    : configOptionsFactory is null""",
        {SESSION_NEW},
    ),
    (
        "M1095-P",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                options = ownedResume is not null && ownedResume.ModelControl is not null
                    ? await ownedResume.ConfigOptionsAsync(cancellationToken).ConfigureAwait(false)
                    : control is not null""",
        """                options = ownedResume is not null && ownedResume.ModelControl is not null
                    ? await ownedResume.ConfigOptionsAsync().ConfigureAwait(false)
                    : control is not null""",
        {SESSION_RESUME},
    ),
    (
        "M1095-Q",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                    : control is not null
                        ? await control.OptionsAsync(cancellationToken).ConfigureAwait(false)
                        : await configOptionsFactory!(sessionId).ConfigureAwait(false);""",
        """                    : control is not null
                        ? await control.OptionsAsync().ConfigureAwait(false)
                        : await configOptionsFactory!(sessionId).ConfigureAwait(false);""",
        {BRIDGE_RESUME_FALLBACK},
    ),
    (
        "M1095-R",
        "acp",
        SRC_ACP / "AcpModelControl.cs",
        """        try
        {
            return await _catalog.ListModels(provider.Id);
        }
        catch (Exception)
        {
            // 上游 catch (_providerCatalogUnavailable) 返回空组。
            return [];
        }""",
        """        return await _catalog.ListModels(provider.Id);""",
        {CATALOG_UNAVAILABLE},
    ),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run(target: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(target: str, output: str) -> set[str]:
    _, name, _ = TARGETS[target]
    prefix = f"{name}."
    result = set()
    for full in FAIL_RE.findall(output):
        found = full[len(prefix):] if full.startswith(prefix) else full
        result.add(found)
    return result


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[2] for entry in MUTATIONS}}
    for label, _, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, target, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build(target)
                if code != 0:
                    rows.append((label, target, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run(target)
                (LOGDIR / f"mut1095_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(target, output)
                rows.append((label, target, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_ok = True
    touched_targets = sorted({entry[1] for entry in MUTATIONS})
    for target in touched_targets:
        restore_code, restore_out = build(target)
        run_code, output = run(target) if restore_code == 0 else (1, "")
        _, name, total = TARGETS[target]
        baseline_ok = (
            restore_code == 0
            and run_code == 0
            and not reds(target, output)
            and f"Total: {total}," in output
        )
        print(f"RESTORE {target} build={restore_code} run={run_code} baseline_ok={baseline_ok}")
        if not baseline_ok:
            print(restore_out[-800:])
            print(output[-800:])
        restore_ok &= baseline_ok

    ok = restore_ok
    for label, _, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
