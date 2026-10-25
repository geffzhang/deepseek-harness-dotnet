#!/usr/bin/env python3
"""复算 00-reference.md 里的规模指纹。

用法：
    python porting/scripts/count-scale.py --repo "E:/GitHub/deepseek-harness"

统计口径（与账本严格一致，改动口径必须同步改账本）：
  - 生产源码：.ts / .tsx，排除 *.test.ts / *.spec.ts / *.e2e.ts
  - 排除目录：node_modules、dist、build、target、.git、obj、bin、snapshots、website、.pnpm
  - 测试文件：*.spec.ts / *.test.ts / *.e2e.ts

先跑 reference_lock.py check，确认被统计的 commit 就是锁定的那个。
"""
import argparse
import glob
import os
import sys

EXCLUDE_DIR_PARTS = {"node_modules", "dist", "build", "target", ".git", "obj", "bin",
                     "snapshots", "website", ".pnpm"}
TEST_SUFFIXES = (".test.ts", ".spec.ts", ".e2e.ts")

# 批次 -> (源码 glob, 用于统计测试文件的包根目录)
BATCHES = {
    "B0 插件内核": (
        ["vendor/cordis/src/**/*.ts", "vendor/schemastery/src/**/*.ts",
         "vendor/cosmokit/src/**/*.ts", "vendor/group/src/**/*.ts",
         "vendor/loader/src/**/*.ts", "vendor/include/src/**/*.ts",
         "vendor/timer/src/**/*.ts", "vendor/logger-console/src/**/*.ts",
         "packages/util/values/src/**/*.ts", "packages/util/brand/src/**/*.ts"],
        ["vendor/cordis", "vendor/schemastery", "vendor/cosmokit", "vendor/group",
         "vendor/loader", "vendor/include", "vendor/timer", "vendor/logger-console",
         "packages/util/values", "packages/util/brand"],
    ),
    "B1 LLM 适配与流": (
        ["packages/llm/llm/src/**/*.ts", "packages/llm/llm-deepseek/src/**/*.ts",
         "packages/llm/llm-deepseek-api-key/src/**/*.ts",
         "packages/llm/llm-retry/src/**/*.ts", "packages/llm/token-meter/src/**/*.ts"],
        ["packages/llm/llm", "packages/llm/llm-deepseek", "packages/llm/llm-deepseek-api-key",
         "packages/llm/llm-retry", "packages/llm/token-meter"],
    ),
    "B2 会话与持久化": (
        ["packages/core/session/src/**/*.ts",
         "packages/session/session-persistence-jsonl/src/**/*.ts",
         "packages/session/session-format*/src/**/*.ts",
         "packages/session/session-projection/src/**/*.ts"],
        ["packages/core/session", "packages/session/session-persistence-jsonl",
         "packages/session/session-format*", "packages/session/session-projection"],
    ),
    "B3 循环·工具·提示词": (
        ["packages/core/agent/src/**/*.ts", "packages/core/agent-loop/src/**/*.ts",
         "packages/core/tools/src/**/*.ts", "packages/core/system-prompt/src/**/*.ts",
         "packages/core/scope/src/**/*.ts", "packages/core/agent-default-model/src/**/*.ts"],
        ["packages/core/agent", "packages/core/agent-loop", "packages/core/tools",
         "packages/core/system-prompt", "packages/core/scope",
         "packages/core/agent-default-model"],
    ),
    "B4 装配与 CLI": (
        ["packages/boot/app-boot/src/**/*.ts", "packages/bundle/base/**/*.ts",
         "apps/cli/src/**/*.ts", "packages/settings/**/src/**/*.ts",
         "packages/credentials/**/src/**/*.ts"],
        ["packages/boot/app-boot", "packages/bundle/base", "apps/cli",
         "packages/settings", "packages/credentials"],
    ),
    "B5 协议服务": (
        ["packages/sdk/**/src/**/*.ts", "packages/acp/acp/src/**/*.ts"],
        ["packages/sdk", "packages/acp"],
    ),
    "T 测试基建": (
        ["packages/test-support/llm-mock-server/src/**/*.ts",
         "packages/test-support/llm-replay/src/**/*.ts",
         "packages/test-support/session-snapshot/src/**/*.ts",
         "packages/test-support/agent-loop-testkit/src/**/*.ts"],
        ["packages/test-support/llm-mock-server", "packages/test-support/llm-replay",
         "packages/test-support/session-snapshot", "packages/test-support/agent-loop-testkit"],
    ),
    "U 产品 UI": (
        ["packages/client/**/src/**/*.ts", "packages/client/**/src/**/*.tsx",
         "apps/web/**/*.ts", "apps/web/**/*.tsx", "apps/desktop/**/*.ts"],
        ["packages/client", "apps/web", "apps/desktop"],
    ),
}


def excluded(path):
    parts = set(path.replace("\\", "/").split("/"))
    return bool(parts & EXCLUDE_DIR_PARTS)


def count_lines(path):
    try:
        with open(path, encoding="utf-8", errors="ignore") as f:
            return sum(1 for _ in f)
    except OSError:
        return 0


def collect_sources(repo, patterns):
    seen = set()
    for pat in patterns:
        for p in glob.glob(os.path.join(repo, pat), recursive=True):
            if excluded(p) or p in seen:
                continue
            if p.endswith(TEST_SUFFIXES):
                continue
            seen.add(p)
    return seen


def count_tests(repo, roots):
    n = 0
    for root in roots:
        for base in glob.glob(os.path.join(repo, root)):
            for pat in ("**/*.spec.ts", "**/*.test.ts", "**/*.e2e.ts"):
                for p in glob.glob(os.path.join(base, pat), recursive=True):
                    if not excluded(p):
                        n += 1
    return n


def count_tests_under(repo, prefixes):
    n = 0
    for prefix in prefixes:
        for pat in ("**/*.spec.ts", "**/*.test.ts", "**/*.e2e.ts"):
            for p in glob.glob(os.path.join(repo, prefix, pat), recursive=True):
                if not excluded(p):
                    n += 1
    return n


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True, help="参照仓根目录")
    args = ap.parse_args()
    repo = os.path.abspath(args.repo)
    if not os.path.isdir(repo):
        print("仓库路径不存在：" + repo)
        return 1

    print("| 批次 | 行数 | 文件 | 测试文件 |")
    print("|---|---|---|---|")
    spine_loc = spine_files = spine_tests = 0
    for name, (patterns, roots) in BATCHES.items():
        files = collect_sources(repo, patterns)
        loc = sum(count_lines(p) for p in files)
        tests = count_tests(repo, roots)
        print(f"| {name} | {loc:,} | {len(files)} | {tests} |")
        if name.startswith(("B", "T")):
            spine_loc += loc
            spine_files += len(files)
            spine_tests += tests

    total_loc = total_files = total_tests = 0
    for root, dirs, files in os.walk(repo):
        dirs[:] = [d for d in dirs if d not in EXCLUDE_DIR_PARTS]
        for name in files:
            if not (name.endswith(".ts") or name.endswith(".tsx")):
                continue
            if name.endswith(TEST_SUFFIXES):
                total_tests += 1
                continue
            total_loc += count_lines(os.path.join(root, name))
            total_files += 1

    print()
    print(f"脊柱 B0–B5 + T：{spine_loc:,} 行 / {spine_files} 文件 / {spine_tests} 测试文件")
    print(f"其余（含 scripts/ 工具链与未纳入批次的产品能力）："
          f"{total_loc - spine_loc:,} 行")
    print(f"全仓生产源码：{total_loc:,} 行 / {total_files} 文件")
    print(f"全仓测试文件：{total_tests}；其中 packages/ 与 apps/ 内 "
          f"{count_tests_under(repo, ['packages', 'apps'])}")
    if total_loc:
        print(f"脊柱占比：{spine_loc / total_loc * 100:.1f}%")
    return 0


if __name__ == "__main__":
    sys.exit(main())
