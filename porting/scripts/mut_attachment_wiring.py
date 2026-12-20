r"""§1093 变异：附件存储抽象基类、LlmRuntime 占位、本地存储服务装配与宿主接线。

判据：Dsh.Ai.Tests 277 条、Dsh.Attachment.Local.Tests 47 条、Dsh.Llm.Tests 109 条、
Dsh.Acp.Tests 616 条、Dsh.Desktop.Host.Tests 113 条中本刀新增/触及的判据。
按用户口径只实跑本脚本必要子集，其余既有脚本未跑单列。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SRC_AI = REPO / "src/Dsh.Ai"
SRC_LOCAL = REPO / "src/Dsh.Attachment.Local"
SRC_LLM = REPO / "src/Dsh.Llm"
SRC_ACP = REPO / "src/Dsh.Acp"
SRC_DESKTOP = REPO / "src/Dsh.Desktop.Host"
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "ai": (
        REPO / "test/Dsh.Ai.Tests/Dsh.Ai.Tests.csproj",
        "Dsh.Ai.Tests",
        277,
    ),
    "local": (
        REPO / "test/Dsh.Attachment.Local.Tests/Dsh.Attachment.Local.Tests.csproj",
        "Dsh.Attachment.Local.Tests",
        47,
    ),
    "llm": (
        REPO / "test/Dsh.Llm.Tests/Dsh.Llm.Tests.csproj",
        "Dsh.Llm.Tests",
        109,
    ),
    "acp": (
        REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj",
        "Dsh.Acp.Tests",
        616,
    ),
    "desktop": (
        REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj",
        "Dsh.Desktop.Host.Tests",
        113,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(target: str, name: str, method: str) -> str:
    return f"{name}.{method}"


BASE = "AttachmentStoreBaseTests"
LOCAL = "AttachmentStoreServiceTests"
PLACE = "AttachmentServicePlaceholderTests"
WIRING = "AcpAttachmentWiringTests"
DESKTOP = "DesktopAttachmentTests"

MUTATIONS = [
    (
        "M1093-A",
        "ai",
        SRC_AI / "AttachmentStore.cs",
        """        foreach (var input in inputs)
        {
            await ValidateImageAsync(input).ConfigureAwait(false);
        }

        var refs = new List<ImageAttachmentRef>(inputs.Count);
        foreach (var input in inputs)
        {
            refs.Add(await SaveImageAsync(input).ConfigureAwait(false));
        }""",
        """        var refs = new List<ImageAttachmentRef>(inputs.Count);
        foreach (var input in inputs)
        {
            await ValidateImageAsync(input).ConfigureAwait(false);
            refs.Add(await SaveImageAsync(input).ConfigureAwait(false));
        }""",
        {t("ai", BASE, "DefaultSaveImagesValidatesTheWholeBatchBeforeSavingAndPreservesOrder")},
    ),
    (
        "M1093-B",
        "ai",
        SRC_AI / "AttachmentStore.cs",
        """                throw new AttachmentException(
                    $"Image type {input.MediaType.ToWire()} is not accepted by this deployment.",
                    AttachmentErrorCodes.UnsupportedImageType);""",
        """                throw new AttachmentException(
                    $"Image type {input.MediaType.ToWire()} is not accepted by this deployment.",
                    AttachmentErrorCodes.InvalidImage);""",
        {t("ai", BASE, "DefaultSaveImagesEnforcesCountAggregateBytesAndMediaTypes")},
    ),
    (
        "M1093-C",
        "ai",
        SRC_AI / "AttachmentStore.cs",
        "    public virtual bool IsMounted => false;",
        "    public virtual bool IsMounted => true;",
        {t("ai", BASE, "HostPathPlaceholderKeepsPathRegistrationAndFailsLoudForBackendOperations")},
    ),
    (
        "M1093-D",
        "local",
        SRC_LOCAL / "LocalAttachmentStore.cs",
        "            _ = new LocalAttachmentStore(ctx, ParseConfig(config));",
        "            _ = new LocalAttachmentStore(ParseConfig(config));",
        {t("local", LOCAL, "PluginMountsRealStoreAsAttachmentsServiceAndOverridesAllOperations")},
    ),
    (
        "M1093-E",
        "local",
        SRC_LOCAL / "LocalAttachmentStore.cs",
        """        if (existing is not null)
        {
            throw new InvalidOperationException(
                "attachment-local: an attachments placeholder is already registered; mount attachment-local before constructing LlmRuntime");
        }

        return new LocalAttachmentStore(ctx, config);""",
        "        return new LocalAttachmentStore(ctx, config);",
        {t("local", LOCAL, "InstallIsIdempotentAndRefusesPlaceholderRegisteredByModelRuntime")},
    ),
    (
        "M1093-F",
        "local",
        SRC_LOCAL / "LocalAttachmentStore.cs",
        '            MaxImagesPerMessage = ReadInt32(map, "maxImagesPerMessage"),',
        '            MaxImagesPerMessage = ReadInt32(map, "maxImages"),',
        {
            t("local", LOCAL, "ParseConfigReadsEveryUpstreamKeyDefaultsTypedAndRejectsInvalidShapes"),
            t("local", LOCAL, "PluginMountsRealStoreAsAttachmentsServiceAndOverridesAllOperations"),
        },
    ),
    (
        "M1093-H",
        "llm",
        SRC_LLM / "LlmRuntime.cs",
        "            ctx.Provide(AttachmentStore.ServiceName, new HostPathAttachmentStore());",
        "            _ = new HostPathAttachmentStore();",
        {
            t("llm", PLACE, "ModelRuntimeProvidesHostPathPlaceholderWhenAttachmentsServiceIsAbsent"),
            t("llm", "AttachmentReadPathTests", "T2416ARegisteredAttachmentGetsAReadOnlyPathOnlyThroughBothServices"),
        },
    ),
    (
        "M1093-I",
        "acp",
        SRC_ACP / "AcpCliHost.cs",
        "        _ = LocalAttachmentStore.Install(ctx, attachmentConfig);",
        "        _ = attachmentConfig;",
        {t("acp", WIRING, "CliHostMountsLocalAttachmentStoreServiceForTheProcess")},
    ),
    (
        "M1093-J",
        "acp",
        SRC_ACP / "AcpProcessHost.cs",
        """        return new AcpImagePromptFacts(
            true,""",
        """        return new AcpImagePromptFacts(
            false,""",
        {t("acp", WIRING, "ProcessHostDerivesImageCapabilityAndPromptAdmissionFromMountedStore")},
    ),
    (
        "M1093-K",
        "acp",
        SRC_ACP / "AcpProcessHost.cs",
        """                var stored = await store.ReadImageAsync(reference).ConfigureAwait(false);
                return new AcpStoredImage(stored.Ref, stored.Data);""",
        """                var stored = await store.ReadImageAsync(reference).ConfigureAwait(false);
                return new AcpStoredImage(stored.Ref, []);""",
        {t("acp", WIRING, "ProcessHostDefaultDeliveryProjectsStoredAssistantImageThroughRealStore")},
    ),
    (
        "M1093-L",
        "acp",
        SRC_ACP / "AcpProcessHost.cs",
        """    private static ImageMediaType ParseMediaType(string wire) => wire switch
    {
        "image/png" => ImageMediaType.Png,""",
        """    private static ImageMediaType ParseMediaType(string wire) => wire switch
    {
        "image/png" => ImageMediaType.Jpeg,""",
        {t("acp", WIRING, "ProcessHostDerivesImageCapabilityAndPromptAdmissionFromMountedStore")},
    ),
    (
        "M1093-M",
        "acp",
        SRC_ACP / "AcpImageAdmission.cs",
        """        || (error is IAttachmentCodedError { Code: string attachmentCode }
            && ImageAdmissionCodes.Contains(attachmentCode));""",
        """        || (error is IAttachmentCodedError { Code: string attachmentCode }
            && attachmentCode.Length < 0);""",
        {t("acp", WIRING, "AttachmentCodesClassifySharedAttachmentExceptionsByStableCode")},
    ),
    (
        "M1093-N",
        "desktop",
        SRC_DESKTOP / "DesktopHost.cs",
        """        _ = await ctx.Plugin(
            LocalAttachmentStore.Plugin,
            options.Attachments ?? new AttachmentLocalConfig()).AwaitAsync().ConfigureAwait(false);""",
        "        _ = options.Attachments;",
        {t("desktop", DESKTOP, "DesktopMountsConfiguredLocalAttachmentStoreAsAttachmentsService")},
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
                (LOGDIR / f"mut1093_{label}.log").write_text(output, encoding="utf-8")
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
