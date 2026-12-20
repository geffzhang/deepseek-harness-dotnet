r"""§1092 变异：本地附件后端（探测、规范化、存储、文件流、请求图片、并发与配置）。

判据：Dsh.Attachment.Local.Tests 44 条（上游 attachment-local 测试的托管等价判据）。
变异只针对本刀新增实现的关键边界，按用户口径只实跑本脚本子集，其余已有脚本未跑单列。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SRC = REPO / "src/Dsh.Attachment.Local"
PROJECT = REPO / "test/Dsh.Attachment.Local.Tests/Dsh.Attachment.Local.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")
EXE = (
    Path(ARTIFACTS) / "bin/Dsh.Attachment.Local.Tests/debug/Dsh.Attachment.Local.Tests.exe"
    if ARTIFACTS
    else REPO / "test/Dsh.Attachment.Local.Tests/bin/Debug/net11.0/Dsh.Attachment.Local.Tests.exe"
)

NORMAL = "AttachmentNormalizationTests"
PROBE = "AttachmentImageProbeTests"
EDGE = "AttachmentProbeEdgeTests"
STORE = "AttachmentImageStoreTests"
READ = "AttachmentImageReadTests"
FILES = "AttachmentFileStoreTests"
REQ = "AttachmentRequestImageTests"
LOCAL = "LocalAttachmentStoreTests"
CONC = "AttachmentConcurrencyTests"
SHARED = "SharedRequestTests"


def t(name: str, method: str) -> str:
    return f"{name}.{method}"


MUTATIONS = [
    (
        "M1092-A",
        SRC / "AttachmentNormalization.cs",
        '? $"{(detected.Depth == "ushort" ? "16-bit" : detected.Depth)} PNG"',
        '? $"{(detected.Depth == "ushort" ? "16 bit" : detected.Depth)} PNG"',
        {
            t(NORMAL, "NormalizeImage_RejectsNonPassThroughWithStableConversionMessages"),
            t(LOCAL, "Store_KeepsAdmittedHistoryReadableUnderStricterLimitsAndFailsNonPassThroughSaves"),
        },
    ),
    (
        "M1092-B",
        SRC / "AttachmentNormalization.cs",
        "            && !detected.CarriesMetadata\n",
        "\n",
        {t(NORMAL, "CanPassThroughNormalization_AcceptsCleanInBudgetSourcesAndRefusesOtherwise")},
    ),
    (
        "M1092-C",
        SRC / "AttachmentFileStore.cs",
        "        if (!validDigest || !string.Equals(reference.Name, FileLeafName(reference.Name), StringComparison.Ordinal))",
        "        if (!validDigest)",
        {
            t(FILES, "StoredFilePath_RejectsMalformedDigestAndUnsanitizedNames"),
            t(FILES, "ReadFileStreamVerbatim_ReturnsBoundedChunksEmptyAndMapsStorageFailures"),
        },
    ),
    (
        "M1092-D",
        SRC / "AttachmentImageStore.cs",
        "            File.Move(source, target, overwrite: false);",
        "            File.Move(source, target, overwrite: true);",
        {
            t(READ, "SaveImage_RejectsConflictingObjectsAndMapsPublicationFailures"),
            t(FILES, "SaveFileVerbatim_StoresSanitizedNamesAndRejectsConflictingAliasAndMissingSource"),
        },
    ),
    (
        "M1092-E",
        SRC / "AttachmentImageStore.cs",
        "        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);",
        "        File.GetAttributes(path);",
        {
            t(FILES, "SaveFileVerbatim_StoresExactReadOnlyBytesZeroByteAndDeduplicates"),
            t(STORE, "SaveImage_PublishesContentAddressedObjectAndDeduplicates"),
            t(LOCAL, "Store_SavesReadsAndStreamsThroughServiceBoundary"),
        },
    ),
    (
        "M1092-F",
        SRC / "AttachmentImageStore.cs",
        "        if (inputs.Count > limits.MaxImagesPerMessage)",
        "        if (inputs.Count < 0)",
        {t(LOCAL, "Store_PreparesImageBatchBeforeAnyWriteAndPreservesInputOrder")},
    ),
    (
        "M1092-G",
        SRC / "AttachmentImageStore.cs",
        '"Declared image type does not match its bytes.", AttachmentErrorCodes.ImageTypeMismatch);',
        '"Declared image type does not match its bytes.", AttachmentErrorCodes.InvalidImage);',
        {t(STORE, "SaveImage_RejectsEmptyMismatchLimitsAndDropsControlOnlyName")},
    ),
    (
        "M1092-H",
        SRC / "AttachmentImageStore.cs",
        "            if (!limits.MediaTypes.Contains(input.MediaType))",
        "            if (!limits.MediaTypes.Contains(input.MediaType) && input.MediaType == ImageMediaType.Gif)",
        {t(LOCAL, "Store_PreparesImageBatchBeforeAnyWriteAndPreservesInputOrder")},
    ),
    (
        "M1092-I",
        SRC / "AttachmentFileStore.cs",
        "            input.Signal).ConfigureAwait(false);",
        "            CancellationToken.None).ConfigureAwait(false);",
        {t(FILES, "SaveFileStreamVerbatim_StoresOrderedChunksAndCleansUpOnCancellationAndSourceFailure")},
    ),
    (
        "M1092-J",
        SRC / "AttachmentFileStore.cs",
        "            if (bytes != reference.Bytes\n                || !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), sha256, StringComparison.Ordinal))",
        "            if (bytes != reference.Bytes)",
        {t(FILES, "ReadFileStreamVerbatim_DetectsChangedBytesAndRecordedLengthAndPreservesCancellation")},
    ),
    (
        "M1092-K",
        SRC / "AttachmentImageProbe.cs",
        "            if (Crc32(data.AsSpan(position + 4, 4 + (int)length)) != storedCrc)",
        "            if (Crc32(data.AsSpan(position + 4, 4 + (int)length)) != storedCrc && position < 0)",
        {t(EDGE, "ProbeImage_PngAnimationTransparencyMetadataAndMalformedChunks")},
    ),
    (
        "M1092-L",
        SRC / "AttachmentImageProbe.cs",
        "                frames = declaredFrames > int.MaxValue ? int.MaxValue : (int)declaredFrames;",
        "                frames = 1;",
        {t(EDGE, "ProbeImage_PngAnimationTransparencyMetadataAndMalformedChunks")},
    ),
    (
        "M1092-M",
        SRC / "AttachmentImageProbe.cs",
        "        if (orientation >= 5)",
        "        if (orientation < 0)",
        {t(PROBE, "ProbeImage_ReportsJpegOrientationWebpAndGifMetadata")},
    ),
    (
        "M1092-N",
        SRC / "AttachmentImageProbe.cs",
        '''            else if (fourcc.SequenceEqual("EXIF"u8)
                || fourcc.SequenceEqual("XMP "u8)
                || fourcc.SequenceEqual("ICCP"u8))
            {
                carriesMetadata = true;
            }
''',
        "            // M1092-N: webp metadata ignored\n",
        {t(EDGE, "ProbeImage_WebpAnimatedExtendedAlphaMetadataAndMalformed")},
    ),
    (
        "M1092-O",
        SRC / "AttachmentImageProbe.cs",
        "        if (maxPixels is { } pixelLimit && (long)detected.Width * detected.Height > pixelLimit)",
        "        if (maxPixels is { } pixelLimit && (long)detected.Width * detected.Height >= pixelLimit)",
        {
            t(PROBE, "DetectImage_RejectsMalformedTruncatedAndAppliesLimitsInOrder"),
            t(STORE, "SaveImage_RejectsEmptyMismatchLimitsAndDropsControlOnlyName"),
            t(EDGE, "DetectImage_ChecksPixelBudgetBeforeDimensionAndSupportsOptionalLimits"),
        },
    ),
    (
        "M1092-P",
        SRC / "AttachmentRequestImage.cs",
        '        CheckedPositive(target.MaxBytes, "Image request maxBytes");\n',
        "        // M1092-P: maxBytes validation removed\n",
        {t(REQ, "ValidateTarget_RejectsNonPositiveWidthHeightAndBudget")},
    ),
    (
        "M1092-Q",
        SRC / "AttachmentRequestImage.cs",
        '        builder.Append(",\\"webpEffort\\":").Append(ImageEncodingRules.WebpEffort);',
        '        builder.Append(",\\"webpEffort\\":").Append(1);',
        {t(REQ, "VariantId_HashesExactDescriptorAndChangesWithEveryRouteInput")},
    ),
    (
        "M1092-R",
        SRC / "AttachmentRequestImage.cs",
        "                || detected.Width > target.Width\n",
        "\n",
        {t(REQ, "ReadRequestImageFile_ReusesCompatibleCacheAndRejectsEveryStaleShape")},
    ),
    (
        "M1092-S",
        SRC / "CompressionLimiter.cs",
        "            if (_active < Concurrency)",
        "            if (_active <= Concurrency)",
        {t(CONC, "CompressionLimiter_EnforcesFifoConcurrencyAndReleasesOnCompletion")},
    ),
    (
        "M1092-T",
        SRC / "LocalAttachmentStore.cs",
        "        if (concurrency < 1 || concurrency > AttachmentLocalDefaults.MaxImageCompressionConcurrency)",
        "        if (concurrency < 1)",
        {t(LOCAL, "Store_ResolvesDefaultsMediaTypesHostPathsAndRejectsInvalidConcurrency")},
    ),
    (
        "M1092-U",
        SRC / "LocalAttachmentStore.cs",
        '''        foreach (var image in prepared)
        {
            refs.Add(await AttachmentImageStore.CommitPreparedImageFileAsync(Root, image).ConfigureAwait(false));
        }
''',
        "        refs.Add(await AttachmentImageStore.CommitPreparedImageFileAsync(Root, prepared[0]).ConfigureAwait(false));\n",
        {t(LOCAL, "Store_PreparesImageBatchBeforeAnyWriteAndPreservesInputOrder")},
    ),
    (
        "M1092-V",
        SRC / "SharedRequest.cs",
        "            if (cancelled && _waiters == 0 && !_settled)",
        "            if (cancelled && !_settled)",
        {t(SHARED, "SharedRequest_CancellingOneWaiterKeepsTransformAliveForRemainingWaiter")},
    ),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str]:
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    result = set()
    prefix = "Dsh.Attachment.Local.Tests."
    for full in FAIL_RE.findall(output):
        name = full[len(prefix):] if full.startswith(prefix) else full
        result.add(name)
    return result


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[1] for entry in MUTATIONS}}
    for label, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1092_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*44\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={baseline_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
