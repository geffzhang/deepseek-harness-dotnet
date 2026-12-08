#!/usr/bin/env python3
"""复算 00-reference.md 的规模指纹与新口径产品面分母。

用法：
    python porting/scripts/count-scale.py --repo "E:/GitHub/deepseek-harness"

统计口径（与账本严格一致，改动口径必须同步改账本）：
  - 生产源码：.ts / .tsx，排除 *.test.ts / *.spec.ts / *.e2e.ts
  - 排除目录：node_modules、dist、build、target、.git、obj、bin、snapshots、website、.pnpm
  - 测试文件：*.spec.ts / *.test.ts / *.e2e.ts
  - 新范围：B0–B5 + U 全量 UI + 其余产品能力；scripts/ 与 T 测试基建不计入产品面
"""
import argparse
import os
import re
import subprocess
import sys

EXCLUDE_DIR_PARTS = {"node_modules", "dist", "build", "target", ".git", "obj", "bin",
                     "snapshots", "website", ".pnpm"}
TEST_SUFFIXES = (".test.ts", ".spec.ts", ".e2e.ts")
UI_PREFIXES = ("packages/client/", "apps/web/", "apps/desktop/")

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


def git_files(repo, kinds=("*.ts", "*.tsx")):
    out = subprocess.check_output(
        ["git", "-C", repo, "ls-files", "-z", *kinds], text=False)
    return [p.replace("\\", "/") for p in out.decode("utf-8", "replace").split("\0") if p]


def pattern_to_re(pattern):
    text = re.escape(pattern).replace(r"\*\*/", r"(?:.*/)?").replace(r"\*", r"[^/]*")
    return re.compile("^" + text + "$")


def matches(path, patterns):
    return any(pattern_to_re(pattern).match(path) for pattern in patterns)


def count_sources(repo, patterns, all_sources):
    files = [p for p in all_sources if matches(p, patterns)]
    return sum(count_lines(os.path.join(repo, p)) for p in files), len(files)


def count_tests(repo, roots, all_test_files):
    n = 0
    for root in roots:
        prefix_re = pattern_to_re(root.rstrip("/") + "/**/*")
        n += sum(1 for p in all_test_files if prefix_re.match(p))
    return n


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True, help="参照仓根目录")
    args = ap.parse_args()
    repo = os.path.abspath(args.repo)
    if not os.path.isdir(repo):
        print("仓库路径不存在：" + repo)
        return 1

    all_files = [p for p in git_files(repo)
                 if not excluded(p) and not p.endswith(TEST_SUFFIXES)
                 and os.path.isfile(os.path.join(repo, p))]
    all_tests = [p for p in git_files(repo, ("*.spec.ts", "*.test.ts", "*.e2e.ts"))
                 if not excluded(p)]
    total_loc = sum(count_lines(os.path.join(repo, p)) for p in all_files)

    print("| 批次 | 行数 | 文件 | 测试文件 |")
    print("|---|---|---|---|")
    b_loc = t_loc = b_files = t_files = 0
    for name, (patterns, roots) in BATCHES.items():
        loc, files = count_sources(repo, patterns, all_files)
        tests = count_tests(repo, roots, all_tests)
        print(f"| {name} | {loc:,} | {files} | {tests} |")
        if name.startswith("B"):
            b_loc += loc
            b_files += files
        if name.startswith("T"):
            t_loc += loc
            t_files += files

    ui_all = [p for p in all_files if p.startswith(UI_PREFIXES)]
    scripts = [p for p in all_files if p.startswith("scripts/")]
    ui_all_loc = sum(count_lines(os.path.join(repo, p)) for p in ui_all)
    scripts_loc = sum(count_lines(os.path.join(repo, p)) for p in scripts)
    other_product_loc = total_loc - b_loc - t_loc - ui_all_loc - scripts_loc
    product_scope = b_loc + ui_all_loc + other_product_loc

    print()
    print(f"B0–B5：{b_loc:,} 行 / {b_files} 文件")
    print(f"T 测试基建：{t_loc:,} 行 / {t_files} 文件")
    print(f"U 全量 UI（packages/client + apps/web + apps/desktop）：{ui_all_loc:,} 行 / {len(ui_all)} 文件")
    print(f"scripts/：{scripts_loc:,} 行 / {len(scripts)} 文件（不计入产品面）")
    print(f"其余产品能力：{other_product_loc:,} 行")
    print(f"新口径产品面分母：{product_scope:,} 行")
    print(f"新口径产品面占比：{product_scope / total_loc * 100:.1f}%")
    return 0


if __name__ == "__main__":
    sys.exit(main())
