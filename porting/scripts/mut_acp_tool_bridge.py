r"""§1083 定向变异：MCP 工具桥（两阶段注册进 ToolRuntime／世代回滚／结果形状校验／输出契约／投影文案／图像拒绝）。

判据：Dsh.Acp.Tests 557 条中的 20 条 §1083 判据（其余 526 条既有判据不回归）：

  T_REG      AcpMcpToolBridgeTests.SyncToolsRegistersToolsUnderServerQualifiedPublicNames
  T_TWO      AcpMcpToolBridgeTests.SyncToolsLetsTwoServersPublishSameRawNameSideBySide
  T_DUP      AcpMcpToolBridgeTests.SyncToolsRejectsToolListWithDuplicateRawName
  T_ROLLBACK AcpMcpToolBridgeTests.SyncToolsRollsBackWholeGenerationWhenForeignToolSquatsOnNamespace
  T_THROW    AcpMcpToolBridgeTests.SyncToolsThrowsRegistrationConflictWhenConfiguredToThrow
  T_RESYNC   AcpMcpToolBridgeTests.SyncToolsDisposesPreviousGenerationBeforeResyncing
  T_SCHEMA   AcpMcpToolBridgeTests.SyncToolsValidatesAdvertisedOutputSchemasAndFallsBackForUnsupportedVocabulary
  T_CALL     AcpMcpToolBridgeTests.SyncToolsCallsRawNameJoinsTextBlocksAndForwardsArguments
  T_RAWNAME  AcpMcpToolBridgeTests.SyncToolsSendsRawNameForNormalizedPublicName
  T_ISERROR  AcpMcpToolBridgeTests.SyncToolsMapsMcpIsErrorToFailure
  T_PROJECT  AcpMcpToolBridgeTests.SyncToolsProjectsNonTextBlocksIntoDiagnostics
  T_IMAGE    AcpMcpToolBridgeTests.SyncToolsRefusesImagesWithoutDurableRouteAndRejectsMalformedBatch
  T_TIMEOUT  AcpMcpToolBridgeTests.SyncToolsEnforcesToolCallTimeout
  T_ARGS     AcpMcpToolBridgeTests.CreateMcpToolDefinitionPreservesExecutionArgumentsAndStructuredResult
  T_INVALID  AcpMcpToolBridgeTests.CreateMcpToolDefinitionRejectsInvalidExternalResults
  T_TASK     AcpMcpToolBridgeTests.CreateMcpToolDefinitionRejectsTaskRequiredTools
  T_REPLACED AcpMcpToolBridgeTests.CreateMcpToolDefinitionProjectsReplacedCanonicalValues
  T_POSTEXEC AcpMcpToolBridgeTests.PostExecuteDecisionsWinOverPreparedImageProjection

  M1083-A  重复公开名检查失效 → 工具表重复名被后一条覆盖而不是整次拒绝。
  M1083-B  重复名错误消息破折号换成连字符 → 失败话术与上游不一致。
  M1083-C  上一代 disposer 不释放 → 重同步后旧工具仍留在注册表。
  M1083-D  注册冲突回滚不撤销已注册工具 → 冲突时同代不冲突那条也留在注册表。
  M1083-E  contain 冲突分支返回已回滚的 disposer 表（非空）→ 调用方以为有工具在册。
  M1083-F  Throw 模式不重抛注册冲突 → 初始严格同步静默成功。
  M1083-G  冲突日志缺 "no tools registered" 话术 → 日志不可辨。
  M1083-H  公开名不用服务端命名空间派生而用原始名 → mcp__srv__ 前缀消失。
  M1083-I  同步时丢弃工具描述 → 注册表描述恒为空串。
  M1083-J  同步时丢弃输出 schema → 缺 structuredContent 的输出不再违约。
  M1083-K  不支持的输出 schema 词表异常不吞掉 → 分页第二轮整次同步失败。
  M1083-L  有输出 schema 时 required 不要求 structuredContent → 缺结构化字段也通过。
  M1083-M  执行器不把 structuredContent 放进规范值 → 结构化结果丢失。
  M1083-N  TaskRequired 不拒 → 任务式执行工具仍去调服务端。
  M1083-O  MCP isError 不抛 → 服务端错误被当成功。
  M1083-P  形状问题不抛 → 非法外部结果被当成功（坏块被静默丢）。
  M1083-Q  base64 长度 mod 4 == 1 不拒 → "A" 被当合法 base64。
  M1083-R  base64 字母表检查失效 → "AQ=" 被当合法 base64。
  M1083-S  形状校验不剥尾部 padding → "AQ==" 被当非法 base64。
  M1083-T  规范 base64 不把 FormatException 判成非法 → "AR==" 非零填充位的 FormatException 逃出图像校验。
  M1083-U  图像媒体类型白名单失效 → image/bmp 被当可接受图像。
  M1083-V  无附件存储的诊断理由改写 → 拒绝文案漂移。
  M1083-W  未经校验图像的默认诊断理由截短 → 非图像路径投影文案漂移。
  M1083-Y  工具调用超时不设 → 慢服务端无限等待后成功。
  M1083-Z  超时消息单位由 ms 写成 s → 失败文案错。
  M1083-AA 线上调用丢模型参数 → 服务端收到空实参。
  M1083-AB 执行器丢模型参数 → Call 回调收不到参数。
  M1083-AC 线上调用发公开名而非原始名 → 规范化名工具服务端找不到。
  M1083-AD 结果还原丢 structuredContent → 结构化值不进规范值。
  M1083-AE 结果还原丢 isError → 错误标志不被映射。
  M1083-AF 图像块 data 被二次 base64 → 规范值里的 base64 变形。
  M1083-AG 连续文本块不以换行合并 → 模型文本粘连。
  M1083-AH 资源链接投影丢 URI → 只给名字。
  M1083-AI 缺 name/uri 的资源链接诊断改写 → 文案漂移。
  M1083-AJ 音频诊断话术改写 → 文案漂移。
  M1083-AK 嵌入资源诊断话术改写 → 文案漂移。
  M1083-AL 未知内容类型诊断话术改写 → 文案漂移。
  M1083-AM 非对象块诊断话术改写 → 文案漂移。
  M1083-AN 空结果诊断话术改写 → 文案漂移。
  M1083-AO 含图像结果不准备图像投影 → 走默认未准入诊断而非"无附件存储"。
  M1083-AR 图像诊断缺 mimeType 时的兜底词改写 → 文案漂移。

  （无 M1083-AP/AQ：上游 projectContent 的值／内容复检是防御性分支——运行时把投影排在
  post-execute 之前且投影回调只用一次，进入回调时值与内容必然还是准备时的那份，删掉复检
  在当前管线下没有任何可观察后果，故不硬造变异，只在源码 remarks 里注明。）

用法：python porting/scripts/mut_acp_tool_bridge.py [M1083-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
BRIDGE = REPO / "src/Dsh.Acp/AcpMcpToolBridge.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_REG = "AcpMcpToolBridgeTests.SyncToolsRegistersToolsUnderServerQualifiedPublicNames"
T_TWO = "AcpMcpToolBridgeTests.SyncToolsLetsTwoServersPublishSameRawNameSideBySide"
T_DUP = "AcpMcpToolBridgeTests.SyncToolsRejectsToolListWithDuplicateRawName"
T_ROLLBACK = "AcpMcpToolBridgeTests.SyncToolsRollsBackWholeGenerationWhenForeignToolSquatsOnNamespace"
T_THROW = "AcpMcpToolBridgeTests.SyncToolsThrowsRegistrationConflictWhenConfiguredToThrow"
T_RESYNC = "AcpMcpToolBridgeTests.SyncToolsDisposesPreviousGenerationBeforeResyncing"
T_SCHEMA = "AcpMcpToolBridgeTests.SyncToolsValidatesAdvertisedOutputSchemasAndFallsBackForUnsupportedVocabulary"
T_CALL = "AcpMcpToolBridgeTests.SyncToolsCallsRawNameJoinsTextBlocksAndForwardsArguments"
T_RAWNAME = "AcpMcpToolBridgeTests.SyncToolsSendsRawNameForNormalizedPublicName"
T_ISERROR = "AcpMcpToolBridgeTests.SyncToolsMapsMcpIsErrorToFailure"
T_PROJECT = "AcpMcpToolBridgeTests.SyncToolsProjectsNonTextBlocksIntoDiagnostics"
T_IMAGE = "AcpMcpToolBridgeTests.SyncToolsRefusesImagesWithoutDurableRouteAndRejectsMalformedBatch"
T_TIMEOUT = "AcpMcpToolBridgeTests.SyncToolsEnforcesToolCallTimeout"
T_ARGS = "AcpMcpToolBridgeTests.CreateMcpToolDefinitionPreservesExecutionArgumentsAndStructuredResult"
T_INVALID = "AcpMcpToolBridgeTests.CreateMcpToolDefinitionRejectsInvalidExternalResults"
T_TASK = "AcpMcpToolBridgeTests.CreateMcpToolDefinitionRejectsTaskRequiredTools"
T_REPLACED = "AcpMcpToolBridgeTests.CreateMcpToolDefinitionProjectsReplacedCanonicalValues"
T_POSTEXEC = "AcpMcpToolBridgeTests.PostExecuteDecisionsWinOverPreparedImageProjection"

DUP_CHECK = """            if (definitions.ContainsKey(publicName))
            {
                throw new InvalidOperationException("""
DUP_CHECK_OFF = """            if (definitions.ContainsKey(publicName) && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-A
            {
                throw new InvalidOperationException("""

DUP_MESSAGE = r'''                    $"mcp-client({options.ServerName}): server listed tool \"{tool.RawName}\" more than once — invalid tool list");'''
DUP_MESSAGE_OFF = r'''                    $"mcp-client({options.ServerName}): server listed tool \"{tool.RawName}\" more than once - invalid tool list");  // 变异 M1083-B'''

PREVIOUS_DISPOSE = """            foreach (var dispose in previous.Values)
            {
                dispose();
            }"""
PREVIOUS_DISPOSE_OFF = """            foreach (var dispose in previous.Values)
            {
                _ = dispose;  // 变异 M1083-C
            }"""

ROLLBACK_DISPOSE = """            foreach (var dispose in disposers.Values)
            {
                dispose();
            }"""
ROLLBACK_DISPOSE_OFF = """            foreach (var dispose in disposers.Values)
            {
                _ = dispose;  // 变异 M1083-D
            }"""

CONTAIN_RETURN = """            return new Dictionary<string, Action>(StringComparer.Ordinal);
        }

        return disposers;"""
CONTAIN_RETURN_OFF = """            return disposers;  // 变异 M1083-E
        }

        return disposers;"""

THROW_RETHROW = "            if (options.RegistrationFailure == AcpMcpRegistrationFailure.Throw)"
THROW_RETHROW_OFF = "            if (options.RegistrationFailure == AcpMcpRegistrationFailure.Throw && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-F"

CONFLICT_LOG = '                $"mcp-client({options.ServerName}): tool registration failed, no tools registered: {error}");'
CONFLICT_LOG_OFF = '                $"mcp-client({options.ServerName}): tool registration failed: {error}");  // 变异 M1083-G'

PUBLIC_NAME_MAP = "            var publicName = AcpMcpClient.PublicToolName(options.ServerName, tool.RawName);"
PUBLIC_NAME_MAP_OFF = "            var publicName = tool.RawName;  // 变异 M1083-H"

DESCRIPTION_MAP = "                Description = tool.Description,"
DESCRIPTION_MAP_OFF = "                Description = string.Empty,  // 变异 M1083-I"

OUTPUT_SCHEMA_MAP = "                OutputSchema = tool.OutputSchema is { } outputSchema ? FromJsonElement(outputSchema) : null,"
OUTPUT_SCHEMA_MAP_OFF = "                OutputSchema = null,  // 变异 M1083-J"

SCHEMA_CATCH = """        catch (Exception)
        {
            return null;
        }"""
SCHEMA_CATCH_OFF = """        catch (Exception) when (DateTime.UtcNow.Ticks < 0)
        {
            return null;  // 变异 M1083-K
        }"""

OUTPUT_REQUIRED = '                : new List<object?> { "content", "structuredContent" },'
OUTPUT_REQUIRED_OFF = '                : new List<object?> { "content" },  // 变异 M1083-L'

STRUCTURED_IN_VALUE = """            if (validated.HasStructuredContent)
            {
                value["structuredContent"] = validated.StructuredContent;
            }"""
STRUCTURED_IN_VALUE_OFF = """            if (validated.HasStructuredContent && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-M
            {
                value["structuredContent"] = validated.StructuredContent;
            }"""

TASK_GUARD = "            if (options.TaskRequired)"
TASK_GUARD_OFF = "            if (options.TaskRequired && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-N"

IS_ERROR_THROW = """            if (validated.IsError)
            {
                throw new InvalidOperationException(text);
            }"""
IS_ERROR_THROW_OFF = """            if (validated.IsError && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-O
            {
                throw new InvalidOperationException(text);
            }"""

ISSUES_THROW = """        if (issues.Count > 0)
        {
            throw new InvalidOperationException(
                $"Tool \\"{rawName}\\" returned an invalid MCP result: {string.Join("; ", issues)}");
        }"""
ISSUES_THROW_OFF = """        if (issues.Count > 0 && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-P
        {
            throw new InvalidOperationException(
                $"Tool \\"{rawName}\\" returned an invalid MCP result: {string.Join("; ", issues)}");
        }"""

BASE64_LENGTH_ONE = """        if (length % 4 == 1)
        {
            return false;
        }"""
BASE64_LENGTH_ONE_OFF = """        if (length % 4 == 1 && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-Q
        {
            return false;
        }"""

BASE64_ALPHABET = """            var character = buffer[index];
            if (!(character is >= 'A' and <= 'Z'"""
BASE64_ALPHABET_OFF = """            var character = buffer[index];
            if (DateTime.UtcNow.Ticks < 0 && !(character is >= 'A' and <= 'Z'  // 变异 M1083-R"""

BASE64_PADDING = """        if (length % 4 == 0)
        {
            if (length > 0 && buffer[length - 1] == '=')"""
BASE64_PADDING_OFF = """        if (length % 4 == 0 && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-S
        {
            if (length > 0 && buffer[length - 1] == '=')"""

CANONICAL_FORMAT = """        catch (FormatException)
        {
            return false;
        }

        return true;"""
CANONICAL_FORMAT_OFF = """        catch (FormatException) when (DateTime.UtcNow.Ticks < 0)  // 变异 M1083-T
        {
            return false;
        }

        return true;"""

MEDIA_TYPE_GUARD = '        if (mediaType is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif"))'
MEDIA_TYPE_GUARD_OFF = '        if (mediaType is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif") && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-U'

NO_STORE_REASON = '            (block, _) => new TextBlock(ImageDiagnostic(block, "no attachment store is mounted")));'
NO_STORE_REASON_OFF = '            (block, _) => new TextBlock(ImageDiagnostic(block, "attachments are not mounted")));  // 变异 M1083-V'

DEFAULT_IMAGE_REASON = '                            block, "this result was not admitted to durable model context")));'
DEFAULT_IMAGE_REASON_OFF = '                            block, "this result was not admitted")));  // 变异 M1083-W'

TIMEOUT_ARM = "            timeoutCts.CancelAfter(Math.Max(0, options.ToolCallTimeoutMs));"
TIMEOUT_ARM_OFF = "            _ = Math.Max(0, options.ToolCallTimeoutMs);  // 变异 M1083-Y"

TIMEOUT_MESSAGE = r'''                    $"mcp-client({options.ServerName}): tool call \"{rawName}\" timed out after {options.ToolCallTimeoutMs}ms");'''
TIMEOUT_MESSAGE_OFF = r'''                    $"mcp-client({options.ServerName}): tool call \"{rawName}\" timed out after {options.ToolCallTimeoutMs}s");  // 变异 M1083-Z'''

CALL_ARGS = """            var argsObj = args as IReadOnlyDictionary<string, object?> ?? EmptyArguments;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(execution.Signal.Token);"""
CALL_ARGS_OFF = """            _ = args;  // 变异 M1083-AA
            var argsObj = EmptyArguments;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(execution.Signal.Token);"""

EXECUTOR_ARGS = """            // 模型偶尔会输出裸字符串／数字／null；退化成空对象让服务端给出具体的缺参错误。
            var argsObj = args as IReadOnlyDictionary<string, object?> ?? EmptyArguments;"""
EXECUTOR_ARGS_OFF = """            // 模型偶尔会输出裸字符串／数字／null；退化成空对象让服务端给出具体的缺参错误。
            _ = args;  // 变异 M1083-AB
            var argsObj = EmptyArguments;"""

WIRE_RAW_NAME = "                Call = CreateCall(connection, options, tool.RawName),"
WIRE_RAW_NAME_OFF = "                Call = CreateCall(connection, options, publicName),  // 变异 M1083-AC"

JSON_STRUCTURED = """        if (result.StructuredContent is { } structured)
        {
            value["structuredContent"] = FromJsonElement(structured);
        }"""
JSON_STRUCTURED_OFF = """        if (result.StructuredContent is { } structured && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-AD
        {
            value["structuredContent"] = FromJsonElement(structured);
        }"""

JSON_IS_ERROR = """        if (result.IsError is { } isError)
        {
            value["isError"] = isError;
        }"""
JSON_IS_ERROR_OFF = """        if (result.IsError is { } isError && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-AE
        {
            value["isError"] = isError;
        }"""

IMAGE_BLOCK_DATA = """            case ImageContentBlock image:
                json["data"] = Encoding.UTF8.GetString(image.Data.Span);
                json["mimeType"] = image.MimeType;
                break;"""
IMAGE_BLOCK_DATA_OFF = """            case ImageContentBlock image:
                json["data"] = Convert.ToBase64String(image.Data.Span);  // 变异 M1083-AF
                json["mimeType"] = image.MimeType;
                break;"""

TEXT_JOIN = "            projected.Add(new TextBlock(string.Join('\\n', text)));"
TEXT_JOIN_OFF = "            projected.Add(new TextBlock(string.Join(string.Empty, text)));  // 变异 M1083-AG"

RESOURCE_LINK_TEXT = r'''                        text.Add($"Resource link: {FormatValue(block["name"])} ({FormatValue(block["uri"])})");'''
RESOURCE_LINK_TEXT_OFF = r'''                        text.Add($"Resource link: {FormatValue(block["name"])}");  // 变异 M1083-AH'''

RESOURCE_LINK_MISSING = '                        text.Add("[resource link unavailable: the MCP block is missing its name or URI]");'
RESOURCE_LINK_MISSING_OFF = '                        text.Add("[resource link unavailable: missing its name or URI]");  // 变异 M1083-AI'

AUDIO_TEXT = """                    text.Add(
                        $"[audio result unsupported: {mediaType}; raw audio data remains available to programmatic callers]");"""
AUDIO_TEXT_OFF = """                    text.Add(
                        $"[audio result unsupported: {mediaType}; raw audio data stays available to programmatic callers]");  // 变异 M1083-AJ"""

RESOURCE_TEXT = '                    text.Add("[embedded resource unsupported; raw resource data remains available to programmatic callers]");'
RESOURCE_TEXT_OFF = '                    text.Add("[embedded resource unsupported; raw resource data stays available to programmatic callers]");  // 变异 M1083-AK'

UNKNOWN_TYPE_TEXT = '                    text.Add($"[unsupported MCP content type: {type ?? "undefined"}]");'
UNKNOWN_TYPE_TEXT_OFF = '                    text.Add($"[unsupported MCP content type: {type ?? "undefined"} (unknown)]");  // 变异 M1083-AL'

NON_OBJECT_TEXT = '                text.Add("[unsupported MCP content block: expected an object]");'
NON_OBJECT_TEXT_OFF = '                text.Add("[unsupported MCP content block]");  // 变异 M1083-AM'

EMPTY_TEXT = '            : [new TextBlock($"({toolName} returned no model-visible content)")];'
EMPTY_TEXT_OFF = '            : [new TextBlock($"({toolName} returned no content)")];  // 变异 M1083-AN'

CONTAINS_IMAGE_GUARD = "            if (ContainsImage(content))"
CONTAINS_IMAGE_GUARD_OFF = "            if (ContainsImage(content) && DateTime.UtcNow.Ticks < 0)  // 变异 M1083-AO"

IMAGE_MEDIA_FALLBACK = """        var mediaType = block.TryGetValue("mimeType", out var mimeValue) && mimeValue is string declared
            ? declared
            : "unknown media type";
        return $"[image unavailable: {mediaType}; {reason}; raw image data remains available to programmatic callers]";"""
IMAGE_MEDIA_FALLBACK_OFF = """        var mediaType = block.TryGetValue("mimeType", out var mimeValue) && mimeValue is string declared
            ? declared
            : "unknown";  // 变异 M1083-AR
        return $"[image unavailable: {mediaType}; {reason}; raw image data remains available to programmatic callers]";"""

MUTATIONS = [
    ("M1083-A", BRIDGE, DUP_CHECK, DUP_CHECK_OFF, {T_DUP}),
    ("M1083-B", BRIDGE, DUP_MESSAGE, DUP_MESSAGE_OFF, {T_DUP}),
    ("M1083-C", BRIDGE, PREVIOUS_DISPOSE, PREVIOUS_DISPOSE_OFF, {T_RESYNC}),
    ("M1083-D", BRIDGE, ROLLBACK_DISPOSE, ROLLBACK_DISPOSE_OFF, {T_ROLLBACK, T_THROW}),
    ("M1083-E", BRIDGE, CONTAIN_RETURN, CONTAIN_RETURN_OFF, {T_ROLLBACK}),
    ("M1083-F", BRIDGE, THROW_RETHROW, THROW_RETHROW_OFF, {T_THROW}),
    ("M1083-G", BRIDGE, CONFLICT_LOG, CONFLICT_LOG_OFF, {T_ROLLBACK}),
    ("M1083-H", BRIDGE, PUBLIC_NAME_MAP, PUBLIC_NAME_MAP_OFF, {T_REG, T_TWO, T_RAWNAME}),
    ("M1083-I", BRIDGE, DESCRIPTION_MAP, DESCRIPTION_MAP_OFF, {T_REG}),
    ("M1083-J", BRIDGE, OUTPUT_SCHEMA_MAP, OUTPUT_SCHEMA_MAP_OFF, {T_SCHEMA}),
    ("M1083-K", BRIDGE, SCHEMA_CATCH, SCHEMA_CATCH_OFF, {T_SCHEMA}),
    ("M1083-L", BRIDGE, OUTPUT_REQUIRED, OUTPUT_REQUIRED_OFF, {T_SCHEMA}),
    ("M1083-M", BRIDGE, STRUCTURED_IN_VALUE, STRUCTURED_IN_VALUE_OFF, {T_ARGS, T_SCHEMA}),
    ("M1083-N", BRIDGE, TASK_GUARD, TASK_GUARD_OFF, {T_TASK}),
    ("M1083-O", BRIDGE, IS_ERROR_THROW, IS_ERROR_THROW_OFF, {T_ISERROR, T_IMAGE}),
    ("M1083-P", BRIDGE, ISSUES_THROW, ISSUES_THROW_OFF, {T_INVALID}),
    ("M1083-Q", BRIDGE, BASE64_LENGTH_ONE, BASE64_LENGTH_ONE_OFF, {T_INVALID}),
    ("M1083-R", BRIDGE, BASE64_ALPHABET, BASE64_ALPHABET_OFF, {T_INVALID}),
    ("M1083-S", BRIDGE, BASE64_PADDING, BASE64_PADDING_OFF, {T_IMAGE, T_PROJECT}),
    ("M1083-T", BRIDGE, CANONICAL_FORMAT, CANONICAL_FORMAT_OFF, {T_IMAGE}),
    ("M1083-U", BRIDGE, MEDIA_TYPE_GUARD, MEDIA_TYPE_GUARD_OFF, {T_IMAGE}),
    ("M1083-V", BRIDGE, NO_STORE_REASON, NO_STORE_REASON_OFF, {T_IMAGE}),
    ("M1083-W", BRIDGE, DEFAULT_IMAGE_REASON, DEFAULT_IMAGE_REASON_OFF, {T_IMAGE, T_REPLACED}),
    ("M1083-Y", BRIDGE, TIMEOUT_ARM, TIMEOUT_ARM_OFF, {T_TIMEOUT}),
    ("M1083-Z", BRIDGE, TIMEOUT_MESSAGE, TIMEOUT_MESSAGE_OFF, {T_TIMEOUT}),
    ("M1083-AA", BRIDGE, CALL_ARGS, CALL_ARGS_OFF, {T_CALL}),
    ("M1083-AB", BRIDGE, EXECUTOR_ARGS, EXECUTOR_ARGS_OFF, {T_ARGS}),
    ("M1083-AC", BRIDGE, WIRE_RAW_NAME, WIRE_RAW_NAME_OFF, {T_CALL, T_RAWNAME}),
    ("M1083-AD", BRIDGE, JSON_STRUCTURED, JSON_STRUCTURED_OFF, {T_SCHEMA}),
    ("M1083-AE", BRIDGE, JSON_IS_ERROR, JSON_IS_ERROR_OFF, {T_ISERROR, T_IMAGE}),
    ("M1083-AF", BRIDGE, IMAGE_BLOCK_DATA, IMAGE_BLOCK_DATA_OFF, {T_IMAGE}),
    ("M1083-AG", BRIDGE, TEXT_JOIN, TEXT_JOIN_OFF, {T_CALL, T_REPLACED}),
    ("M1083-AH", BRIDGE, RESOURCE_LINK_TEXT, RESOURCE_LINK_TEXT_OFF, {T_PROJECT}),
    ("M1083-AI", BRIDGE, RESOURCE_LINK_MISSING, RESOURCE_LINK_MISSING_OFF, {T_REPLACED}),
    ("M1083-AJ", BRIDGE, AUDIO_TEXT, AUDIO_TEXT_OFF, {T_PROJECT, T_REPLACED}),
    ("M1083-AK", BRIDGE, RESOURCE_TEXT, RESOURCE_TEXT_OFF, {T_PROJECT}),
    ("M1083-AL", BRIDGE, UNKNOWN_TYPE_TEXT, UNKNOWN_TYPE_TEXT_OFF, {T_REPLACED}),
    ("M1083-AM", BRIDGE, NON_OBJECT_TEXT, NON_OBJECT_TEXT_OFF, {T_REPLACED}),
    ("M1083-AN", BRIDGE, EMPTY_TEXT, EMPTY_TEXT_OFF, {T_PROJECT, T_REPLACED}),
    ("M1083-AO", BRIDGE, CONTAINS_IMAGE_GUARD, CONTAINS_IMAGE_GUARD_OFF, {T_IMAGE}),
    ("M1083-AR", BRIDGE, IMAGE_MEDIA_FALLBACK, IMAGE_MEDIA_FALLBACK_OFF, {T_REPLACED}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1083")}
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
        and re.search(r"总计:\s*557", output) is not None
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
