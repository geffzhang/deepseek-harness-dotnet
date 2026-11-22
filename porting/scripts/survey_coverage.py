#!/usr/bin/env python3
"""覆盖面盘点：把上游 spec 包与"已落过的片"对照，列出真正没碰的包。

用法：
    python porting/scripts/survey_coverage.py [--repo PATH] [--port PATH]

口径：
  - 上游按 `packages/<父>/<子>` 统计 spec 数（排除 node_modules / fixtures）。
  - 本仓的"已落"**不靠目录名猜**（§551 教训：`ShellActivity` 早就落过，按目录名扫不出来），
    而是扫 `porting/05-roadmap.md` 里每个 § 标题引用的上游路径片段。
  - 一个包只要在某条 § 标题/正文里被提到"落位/落码/本片"，就算已碰过（粗判）。
  - 范围外目录（client/ui-*、experimental、browser-use、computer-use、web、document）
    按 `00-reference.md` §1 的声明排除。

输出：未落包按 spec 数降序——这才是下一片的候选清单。
"""
import argparse
import os
import re
import sys
from pathlib import Path

EXCLUDE_PARENTS = {"client", "experimental", "browser-use", "computer-use", "web", "document"}
SKIP_SUBPACKAGES = {"test-support"}


def spec_counts(repo: Path) -> dict[str, int]:
    """{ "父/子": spec 数 }。

    只 `os.scandir` 逐层走、按文件名后缀判断，且**剪掉** node_modules / fixtures / dist
    这些重目录——比 `rglob("*.spec.ts")` 快一个量级（后者会进每一个目录）。
    """
    counts: dict[str, int] = {}
    prefix = str(repo / "packages")
    skip = {"node_modules", "fixtures", "dist", "build", "obj", "bin", ".pnpm", ".git"}
    # 范围外父目录：`00-reference.md` §1「U 产品 UI 明确不做」＋ 未纳入批次的类目。
    # 不剪掉的话，`client/ui-*` 会一直排在候选清单最前面，把真正该做的包压下去。
    skip |= EXCLUDE_PARENTS | SKIP_SUBPACKAGES
    stack = [repo / "packages"]
    while stack:
        current = stack.pop()
        try:
            entries = list(os.scandir(current))
        except OSError:
            continue
        for entry in entries:
            if entry.is_dir(follow_symlinks=False):
                if entry.name not in skip:
                    stack.append(Path(entry.path))
                continue
            if not entry.name.endswith(".spec.ts"):
                continue
            relative = entry.path[len(prefix) + 1 :].replace("\\", "/")
            parts = relative.split("/")
            if len(parts) < 3:
                continue
            key = f"{parts[0]}/{parts[1]}"
            counts[key] = counts.get(key, 0) + 1
    return counts


def source_lines(repo: Path, key: str) -> int:
    """一个包的实现行数（排除 spec / fixtures / 重目录）。"""
    root = repo / "packages" / key
    if not root.is_dir():
        return 0
    total = 0
    skip = {"node_modules", "fixtures", "dist", "build", "obj", "bin", ".pnpm"}
    stack = [root]
    while stack:
        current = stack.pop()
        try:
            entries = list(os.scandir(current))
        except OSError:
            continue
        for entry in entries:
            if entry.is_dir(follow_symlinks=False):
                if entry.name not in skip:
                    stack.append(Path(entry.path))
                continue
            if not entry.name.endswith(".ts") or entry.name.endswith((".spec.ts", ".test.ts", ".e2e.ts")):
                continue
            try:
                with open(entry.path, "r", encoding="utf-8", errors="replace") as handle:
                    total += sum(1 for _ in handle)
            except OSError:
                continue
    return total



# 装配壳的特征：只做"把配置注册进某个 registry"，自身没有可独立判定的算法。
# 判据（正则，命中任一即视为装配壳）：
#   - `static inject = [...]`：声明依赖，典型的插件形态
#   - `export function apply(` / `export default class ... {`：cordis 插件入口
#   - `export {}`（空模块）：没有运行时接口
#   - `registerProvider(` / `registerConfigurableProviders(`：注册即全部行为
SHELL_PATTERNS = [
    re.compile(r"static\s+inject\s*="),
    re.compile(r"export\s+function\s+apply\s*\("),
    re.compile(r"export\s+default\s+class\s+\w+"),
    re.compile(r"^export\s*\{\s*\}$", re.M),
    re.compile(r"\.register(Provider|ConfigurableProviders)\s*\("),
]


def looks_like_shell(repo: Path, key: str) -> bool:
    """这个包是不是"装配壳"（只有注册、没有可独立判定的内核）。"""
    root = repo / "packages" / key
    if not root.is_dir():
        return False
    skip = {"node_modules", "fixtures", "dist", "build", "obj", "bin", ".pnpm"}
    sources: list[Path] = []
    stack = [root / "src"]
    while stack:
        current = stack.pop()
        try:
            entries = list(os.scandir(current))
        except OSError:
            continue
        for entry in entries:
            if entry.is_dir(follow_symlinks=False):
                if entry.name not in skip:
                    stack.append(Path(entry.path))
                continue
            if entry.name.endswith(".ts") and not entry.name.endswith((".spec.ts", ".test.ts", ".e2e.ts")):
                sources.append(Path(entry.path))
    if not sources:
        return False
    # 只看首 40 行：装配壳的标志都在文件开头，往深了看会误判"内部有个 helper 的纯函数包"。
    for source in sources:
        try:
            head = source.read_text(encoding="utf-8", errors="replace").splitlines()[:40]
        except OSError:
            continue
        text = "\n".join(head)
        if any(pattern.search(text) for pattern in SHELL_PATTERNS):
            return True
    return False


def touched_subpackages(port: Path) -> set[str]:
    """从账本里抽出被提到过的 `父/子` 包名。"""
    roadmap = port / "porting" / "05-roadmap.md"
    if not roadmap.is_file():
        return set()
    text = roadmap.read_text(encoding="utf-8", errors="replace")
    hits: set[str] = set()
    # 形如 `subprocess-local`、`packages/api/session-controller`、`api/terminal-controller`
    for match in re.finditer(r"([a-z][a-z0-9-]+)/([a-z][a-z0-9-]+)", text):
        hits.add(f"{match.group(1)}/{match.group(2)}")
    return hits


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", default=r"E:/GitHub/deepseek-harness")
    parser.add_argument("--port", default=str(Path(__file__).resolve().parents[2]))
    parser.add_argument("--top", type=int, default=20)
    parser.add_argument("--small", action="store_true",
                        help='只列实现 ≤600 行的包（按行数升序），适合当一片能收的候选')
    args = parser.parse_args()

    repo, port = Path(args.repo), Path(args.port)
    if not (repo / "packages").is_dir():
        print(f"上游路径不存在：{repo}")
        return 2

    counts = spec_counts(repo)
    touched = touched_subpackages(port)

    pending = [(name, n) for name, n in counts.items() if name not in touched]
    done = [(name, n) for name, n in counts.items() if name in touched]

    print(f"{'未落的包':<34}{'spec':>5}")
    print("-" * 41)
    for name, n in sorted(pending, key=lambda item: -item[1])[: args.top]:
        print(f"{name:<34}{n:>5}")

    if args.small:
        print("\n=== 小包候选（实现 ≤600 行，按行数升序）===")
        print(f"{'包':<34}{'spec':>5}{'实现行':>8}")
        print("-" * 49)
        small = []
        shells = 0
        for name, spec_n in pending:
            lines = source_lines(repo, name)
            if lines > 600:
                continue
            if looks_like_shell(repo, name):
                shells += 1
                continue
            small.append((name, spec_n, lines))
        for name, spec_n, lines in sorted(small, key=lambda item: item[2]):
            print(f"{name:<34}{spec_n:>5}{lines:>8}")
        print(f"\n小包候选（已滤掉装配壳）：{len(small)} 个，另滤掉 {shells} 个壳")

    print(f"\n未落（粗判）：{len(pending)} 包 / {sum(n for _, n in pending)} spec")
    print(f"已碰（粗判）：{len(done)} 包 / {sum(n for _, n in done)} spec")
    print("\n⚠️ 粗判：账本里提到过的包名即算已碰。判定某包是否**真正落完**仍要逐条核判据。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
