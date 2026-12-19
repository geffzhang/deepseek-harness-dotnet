r"""§1087 定向变异：MCP 工具结果图片准入与投影（解码／存储／目录／路由／取消／写失败分类／原位投影）。

判据：Dsh.Acp.Tests 602 条中的 6 条 §1087 判据 + 1 条 §1083 既有批诊断判据：

  T1   AcpMcpToolBridgeTests.SyncToolsProjectsAdmittedImagesInPlaceAndPreservesCanonicalValue
  T2   AcpMcpToolBridgeTests.SyncToolsRefusesImagesWithStableDiagnosticsAtEachAdmissionGate
  T3   AcpMcpToolBridgeTests.SyncToolsReportsCancellationBeforeImageStorage
  T4   AcpMcpToolBridgeTests.SyncToolsClassifiesImageStorageFailures
  T5   AcpMcpToolBridgeTests.SyncToolsProjectsDiagnosticForEveryImageWhenStorageRejectsBatch
  T6   AcpMcpPluginHostTests.PluginPropagatesImageAdmissionToSyncedTools
  TO   AcpMcpToolBridgeTests.SyncToolsRefusesImagesWithoutDurableRouteAndRejectsMalformedBatch

  M1087-A   SyncToolsAsync 不再把 ImageAdmission 传给工具定义 → 注入服务失效、图片退回无存储诊断。
  M1087-B   CreateExecutor 调用投影时不传 ImageAdmission → 同上。
  M1087-C   媒体类型白名单失效 → image/bmp 通过解码。
  M1087-D   规范 base64 校验失效 → 非规范数据逃出解码校验。
  M1087-E   混批中合法图片的连带诊断文案改写 → 批诊断不可辨。
  M1087-F   准入解析异常诊断丢原始消息 → 各道门外诊断变成固定话术。
  M1087-G   存储挂载位失效 → 未挂载存储也继续走保存。
  M1087-H   路由无法解析文案改写 → 路由门诊断漂移。
  M1087-I   目录服务挂载位失效 → 无 llm 服务时不再拒绝。
  M1087-J   目录查询抛错文案改写 → 不可验证诊断漂移。
  M1087-K   模态检查改为要求 text 而非 image → 只接受文本的模型被放行图片。
  M1087-L   写前取消检查失效 → 已中止调用仍调用保存。
  M1087-M   写前取消文案改写 → 取消诊断漂移。
  M1087-N   写失败分类恒走耐久故障 → 准入策略错误不再带 image admission 前缀。
  M1087-O   写失败分类恒走准入错误 → 耐久故障被误报成调用方可纠正。
  M1087-P   准入拒绝前缀改写 → 文案漂移。
  M1087-Q   耐久存储拒绝文案改写 → 文案漂移。
  M1087-R   成功投影按图像序号而非原内容下标建表 → 图片位置错配/缺键。
  M1087-S   投影出的图片块被标成 Offloaded → 引用标记错误。
  M1087-T   保存入参把解码后的媒体类型硬写成 png → JPEG 声明丢失。
  M1087-U   目录查询的 provider/model 参数对调 → 路由查询错位。
  M1087-V   目录查询不传执行取消令牌 → 查询收不到调用方取消。
  M1087-W   模型信息解引用去掉空安全 → 目录返回 null 时崩成不可验证诊断。
  M1087-X   监督器不把 ImageAdmission 传给桥选项 → 插件挂载路径丢失准入服务。
  M1087-Y   保存调用传空批次 → 存储服务收不到解码图像。
  M1087-Z   解码校验失败批次不再短路投影 → 畸形批次报无存储诊断而非逐项原因。

用法：python porting/scripts/mut_acp_mcp_image_projection.py [M1087-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
BRIDGE = REPO / "src/Dsh.Acp/AcpMcpToolBridge.cs"
SUPERVISOR = REPO / "src/Dsh.Acp/AcpMcpConnectionSupervisor.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T1 = "AcpMcpToolBridgeTests.SyncToolsProjectsAdmittedImagesInPlaceAndPreservesCanonicalValue"
T2 = "AcpMcpToolBridgeTests.SyncToolsRefusesImagesWithStableDiagnosticsAtEachAdmissionGate"
T3 = "AcpMcpToolBridgeTests.SyncToolsReportsCancellationBeforeImageStorage"
T4 = "AcpMcpToolBridgeTests.SyncToolsClassifiesImageStorageFailures"
T5 = "AcpMcpToolBridgeTests.SyncToolsProjectsDiagnosticForEveryImageWhenStorageRejectsBatch"
T6 = "AcpMcpPluginHostTests.PluginPropagatesImageAdmissionToSyncedTools"
TO = "AcpMcpToolBridgeTests.SyncToolsRefusesImagesWithoutDurableRouteAndRejectsMalformedBatch"

MUTATIONS = [
    (
        "M1087-A",
        BRIDGE,
        "                ImageAdmission = options.ImageAdmission,",
        "                ImageAdmission = null,  // 变异 M1087-A",
        {T1, T6},
    ),
    (
        "M1087-B",
        BRIDGE,
        "                    content, rawName, options.ImageAdmission, run.Execution).ConfigureAwait(false);",
        "                    content, rawName, null, run.Execution).ConfigureAwait(false);  // 变异 M1087-B",
        {T1, T2, T3, T4, T5, T6},
    ),
    (
        "M1087-C",
        BRIDGE,
        '        if (mediaType is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif"))',
        '        if (mediaType is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif" or "image/bmp"))  // 变异 M1087-C',
        {TO},
    ),
    (
        "M1087-D",
        BRIDGE,
        "        if (data is null || !IsCanonicalBase64(data))",
        "        if (data is null || (!IsCanonicalBase64(data) && DateTime.UtcNow.Ticks < 0))  // 变异 M1087-D",
        {TO},
    ),
    (
        "M1087-E",
        BRIDGE,
        '                        : "another image in the same result was invalid")));',
        '                        : "another image in the same result was bad")));  // 变异 M1087-E',
        {TO},
    ),
    (
        "M1087-F",
        BRIDGE,
        """        catch (Exception error)
        {
            return ProjectContent(
                content,
                toolName,
                (block, _) => new TextBlock(ImageDiagnostic(block, error.Message)));
        }""",
        """        catch (Exception error)
        {
            return ProjectContent(
                content,
                toolName,
                (block, _) => new TextBlock(ImageDiagnostic(block, error.GetType().Name)));  // 变异 M1087-F
        }""",
        {T2, T3, TO},
    ),
    (
        "M1087-G",
        BRIDGE,
        "        if (services is null || !services.StoreMounted)",
        "        if (services is null)  // 变异 M1087-G",
        {T2},
    ),
    (
        "M1087-H",
        BRIDGE,
        '            throw new InvalidOperationException("the current model route could not be resolved");',
        '            throw new InvalidOperationException("the current model route could not be found");  // 变异 M1087-H',
        {T2},
    ),
    (
        "M1087-I",
        BRIDGE,
        "        if (route is null || !services.LlmMounted)",
        "        if (route is null)  // 变异 M1087-I",
        {T2},
    ),
    (
        "M1087-J",
        BRIDGE,
        '            throw new InvalidOperationException("the current model route could not be verified");',
        '            throw new InvalidOperationException("the current model route could not be checked");  // 变异 M1087-J',
        {T2},
    ),
    (
        "M1087-K",
        BRIDGE,
        "        if (!ModelModalities.Contains(info?.InputModalities, ModelModality.Image))",
        "        if (!ModelModalities.Contains(info?.InputModalities, ModelModality.Text))  // 变异 M1087-K",
        {T2},
    ),
    (
        "M1087-L",
        BRIDGE,
        "        if (execution.Signal.IsAborted)",
        "        if (execution.Signal.IsAborted && DateTime.UtcNow.Ticks < 0)  // 变异 M1087-L",
        {T3},
    ),
    (
        "M1087-M",
        BRIDGE,
        '            throw new InvalidOperationException("the tool call was canceled before image storage");',
        '            throw new InvalidOperationException("the tool call was aborted before image storage");  // 变异 M1087-M',
        {T3},
    ),
    (
        "M1087-N",
        BRIDGE,
        "            var reason = AcpAttachmentCodes.IsImageAdmissionError(error)",
        "            var reason = AcpAttachmentCodes.IsImageAdmissionError(error) && DateTime.UtcNow.Ticks < 0  // 变异 M1087-N",
        {T4, T5},
    ),
    (
        "M1087-O",
        BRIDGE,
        "            var reason = AcpAttachmentCodes.IsImageAdmissionError(error)",
        "            var reason = AcpAttachmentCodes.IsImageAdmissionError(error) || DateTime.UtcNow.Ticks > 0  // 变异 M1087-O",
        {T4},
    ),
    (
        "M1087-P",
        BRIDGE,
        '                ? $"image admission rejected the result: {error.Message}"',
        '                ? $"image admission failed: {error.Message}"  // 变异 M1087-P',
        {T4, T5},
    ),
    (
        "M1087-Q",
        BRIDGE,
        '                : "durable image storage rejected the result";',
        '                : "image storage rejected the result";  // 变异 M1087-Q',
        {T4},
    ),
    (
        "M1087-R",
        BRIDGE,
        "            byIndex[imageIndexes[offset]] = refs[offset];",
        "            byIndex[offset] = refs[offset];  // 变异 M1087-R",
        {T1},
    ),
    (
        "M1087-S",
        BRIDGE,
        "            (_, index) => new ImageBlock(byIndex[index]));",
        "            (_, index) => new ImageBlock(byIndex[index], Offloaded: true));  // 变异 M1087-S",
        {T1, T6},
    ),
    (
        "M1087-T",
        BRIDGE,
        "        return new AcpSavedImage(Convert.FromBase64String(data), mediaType);",
        '        return new AcpSavedImage(Convert.FromBase64String(data), "image/png");  // 变异 M1087-T',
        {T1},
    ),
    (
        "M1087-U",
        BRIDGE,
        "            info = await services.ResolveModelInfo(route.Provider, route.Model, execution.Signal.Token)",
        "            info = await services.ResolveModelInfo(route.Model, route.Provider, execution.Signal.Token)  // 变异 M1087-U",
        {T1},
    ),
    (
        "M1087-V",
        BRIDGE,
        "            info = await services.ResolveModelInfo(route.Provider, route.Model, execution.Signal.Token)",
        "            info = await services.ResolveModelInfo(route.Provider, route.Model, CancellationToken.None)  // 变异 M1087-V",
        {T1},
    ),
    (
        "M1087-W",
        BRIDGE,
        "        if (!ModelModalities.Contains(info?.InputModalities, ModelModality.Image))",
        "        if (!ModelModalities.Contains(info!.InputModalities, ModelModality.Image))  // 变异 M1087-W",
        {T2},
    ),
    (
        "M1087-X",
        SUPERVISOR,
        "            ImageAdmission = options.ImageAdmission,",
        "            ImageAdmission = null,  // 变异 M1087-X",
        {T6},
    ),
    (
        "M1087-Y",
        BRIDGE,
        "            refs = await attachments.SaveImages(decoded).ConfigureAwait(false);",
        "            refs = await attachments.SaveImages([]).ConfigureAwait(false);  // 变异 M1087-Y",
        {T1, T6},
    ),
    (
        "M1087-Z",
        BRIDGE,
        "        if (validationErrors.Count > 0)",
        "        if (validationErrors.Count > 0 && DateTime.UtcNow.Ticks < 0)  // 变异 M1087-Z",
        {TO},
    ),
]

FAIL_RE = re.compile(r"失败\s+Dsh\.Acp\.Tests\.([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)")


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:100]!r}")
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1087")}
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
                    rows.append((label, "INVALID_BUILD", set(), expected, expected))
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
        and re.search(r"总计:\s*602", output) is not None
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
