r"""§1189 加速版变异：JS String(number) 数字文本口径（增量编译 + 受影响类过滤）。

按 §1188 固化纪律，仅 RESTORE 跑全量 Dsh.Tools.Tests.exe 兜底。
"""

from __future__ import annotations

from mut_fast_template import REPO, DEFAULT_FLAKY, run_mutations

PROD = REPO / "src/Dsh.Tools/PtcJsonValue.cs"

# 直接引用 PtcJsonValue / LosslessJsonNumber / JsonByteMeter / PtcJsonValueBytes 的判据类。
CLASSES = [
    "Dsh.Tools.Tests.JsonByteMeterTests",
    "Dsh.Tools.Tests.JsonChannelTests",
    "Dsh.Tools.Tests.LosslessJsonNumberTextTests",
    "Dsh.Tools.Tests.NodePtcRuntimeTests",
    "Dsh.Tools.Tests.OutputLedgerTests",
    "Dsh.Tools.Tests.PtcChildProcessTests",
    "Dsh.Tools.Tests.PtcHostControlTests",
    "Dsh.Tools.Tests.PtcHostExecutionTests",
    "Dsh.Tools.Tests.PtcHostFailureTests",
    "Dsh.Tools.Tests.PtcHostLaunchTests",
    "Dsh.Tools.Tests.PtcJsonWireCodecTests",
    "Dsh.Tools.Tests.PtcNativeOutputTests",
    "Dsh.Tools.Tests.PtcOsProcessTests",
    "Dsh.Tools.Tests.PtcPersistentKernelControlTests",
    "Dsh.Tools.Tests.PtcPersistentProcessTests",
    "Dsh.Tools.Tests.PtcProgramBindingsTests",
    "Dsh.Tools.Tests.PtcProgramEvaluatorAdapterTests",
    "Dsh.Tools.Tests.PtcProgramOutputTests",
    "Dsh.Tools.Tests.PtcProgramRunnerTests",
    "Dsh.Tools.Tests.PtcProcessTerminationTests",
]

T3014 = "LosslessJsonNumberTextTests.T3014FormatsFiniteNumbersAsJsStringDoes"
T3015 = "LosslessJsonNumberTextTests.T3015MetersExactJsNumberBytesAtAndBelowCap"
T3016 = "LosslessJsonNumberTextTests.T3016SerializesAndMetersNestedNumbersWithJsThreshold"

# A: 完全退回 .NET "R" 文本；B: 定点上界 21→20；C: 定点下界 -6→-5；
# D: 指数改大写 E；E: 丢掉负号。
MUTATIONS = [
    (
        "M1189-A",
        PROD,
        '        return negative ? "-" + text : text;',
        '        return value.ToString("R", CultureInfo.InvariantCulture);',
        {T3014, T3015, T3016},
    ),
    (
        "M1189-B",
        PROD,
        "        if (count <= position && position <= 21)",
        "        if (count <= position && position <= 20)",
        {T3014, T3015},
    ),
    (
        "M1189-C",
        PROD,
        "        else if (-6 < position && position <= 0)",
        "        else if (-5 < position && position <= 0)",
        {T3014, T3015, T3016},
    ),
    (
        "M1189-D",
        PROD,
        '            text = shortMantissa + "e" + (e >= 0 ? "+" : "-")',
        '            text = shortMantissa + "E" + (e >= 0 ? "+" : "-")',
        {T3014, T3016},
    ),
    (
        "M1189-E",
        PROD,
        '        return negative ? "-" + text : text;',
        "        return text;",
        {T3014, T3016},
    ),
]

raise SystemExit(run_mutations(
    log_prefix="mut1189fast",
    mutations=MUTATIONS,
    classes=CLASSES,
    collateral={
        # E 丢掉负号，-3.5 少 1 字节，使 T2710 的 28 字节紧预算不再超预算（同因）。
        "M1189-E": {
            "PtcProgramOutputTests.T2710PrepareCompletionMeasuresNestedLosslessValuesAtExactBoundary",
        },
    },
    flaky=DEFAULT_FLAKY,
))
