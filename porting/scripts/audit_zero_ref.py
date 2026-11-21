r"""P0 跨片一致性复盘：逐条验证「零引用」类判重断言是否仍然成立。

做法：
1. 从每个 src/*.cs 的注释里抽出「零引用 / 零命中 / 零判重」附近的符号名（反引号包裹的标识符）。
2. 对每个符号，在全仓 src/ 与 test/ 里 grep 引用（排除定义文件本身）。
3. 报告：
   - STALE   ：断言说零引用，但实际已有引用（断言失效，通常因为后来的新片用上了）
   - HOLDS   ：断言仍成立
   - UNPARSE ：那条注释里抽不出可验证的符号（人工看）

不修改任何文件，只报告。
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SRC = REPO / "src"
TEST = REPO / "test"

# 断言关键词
MARKER = re.compile(r"零引用|零命中|零判重")
# 反引号里的标识符（允许点号，取最后一段做符号）
BACKTICK = re.compile(r"`([A-Za-z_][A-Za-z0-9_.]*)`")
# 本仓注释主要用 <c>符号</c> 形式
CTAG = re.compile(r"<c>([A-Za-z_][A-Za-z0-9_.]*)</c>")
# 「零引用」断言常写成一串符号，用「／」「/」「、」「，」分隔


def all_cs(root: Path) -> list[Path]:
    return sorted(p for p in root.rglob("*.cs") if "obj" not in p.parts and "bin" not in p.parts)


def find_assertions() -> list[tuple[Path, int, str, list[str]]]:
    """返回 (文件, 行号, 断言原文, 抽出的符号列表)。

    只取「零引用/零命中/零判重」关键词**之前**紧邻的符号串——那才是被断言的符号。
    后面顺带提到的（如「同一处置」「§432 xxx 是…」）不算。
    """
    out: list[tuple[Path, int, str, list[str]]] = []
    for path in all_cs(SRC):
        text = path.read_text(encoding="utf-8", errors="replace")
        lines = text.split("\n")
        for index, line in enumerate(lines):
            match = MARKER.search(line)
            if not match:
                continue
            # 关键词之前的部分才是断言主体；若关键词在行首附近，往上一行找符号串
            before = line[: match.start()]
            symbols_raw = BACKTICK.findall(before) + CTAG.findall(before)
            if not symbols_raw and index > 0:
                prev = lines[index - 1]
                symbols_raw = BACKTICK.findall(prev) + CTAG.findall(prev)
            seen: list[str] = []
            for symbol in symbols_raw:
                name = symbol.split(".")[-1]
                if not name or name in seen or is_noise(name):
                    continue
                seen.append(name)
            out.append((path, index + 1, line.strip(), seen))
    return out


NAMESPACES = {
    "Dsh", "Ai", "Infra", "Tools", "Session", "Acp", "AgentLoop", "Cordis", "Cosmokit",
    "Scope", "Schema", "Semver", "Boot", "Ptc", "Sandbox", "Loader", "Sdk",
    "SystemPrompt", "AtomicWrite", "Projection", "Persist", "Acp", "Updates",
    "realpath", "true",
}


def is_noise(name: str) -> bool:
    if name in NAMESPACES:
        return True
    if re.fullmatch(r"C\d+", name):
        return True
    # 全小写单词多半是字段名/普通名词，仍保留（它们可能是被断言的字段）
    return False


# 预热：一次性把所有 .cs 读进内存，避免每个符号都全盘扫。
_corpus: list[tuple[Path, list[str]]] | None = None


def _load_corpus() -> list[tuple[Path, list[str]]]:
    global _corpus
    if _corpus is None:
        _corpus = []
        for root in (SRC, TEST):
            for path in all_cs(root):
                text = path.read_text(encoding="utf-8", errors="replace")
                _corpus.append((path, text.split("\n")))
    return _corpus


# 预热：一次性把所有 .cs 读进内存（只保留代码行，剔除 /// 与 // 注释行）。
_corpus: list[tuple[Path, list[tuple[int, str]]]] | None = None


def _code_lines(text: str) -> list[tuple[int, str]]:
    out: list[tuple[int, str]] = []
    for index, line in enumerate(text.split("\n")):
        stripped = line.lstrip()
        if stripped.startswith("///") or stripped.startswith("//") or stripped.startswith("*"):
            continue
        out.append((index + 1, line))
    return out


def _load_corpus() -> list[tuple[Path, list[tuple[int, str]]]]:
    global _corpus
    if _corpus is None:
        _corpus = []
        for root in (SRC, TEST):
            for path in all_cs(root):
                text = path.read_text(encoding="utf-8", errors="replace")
                _corpus.append((path, _code_lines(text)))
    return _corpus


def references(symbol: str, definition_file: Path) -> tuple[int, list[str]]:
    """代码行里对该符号的**完整标识符**引用次数，排除定义文件自身与注释。

    只匹配完整标识符边界：`AcpSession` 不算 `AcpSessionList` 的引用。
    """
    # 标识符边界：前后不能是标识符字符
    pattern = re.compile(r"(?<![A-Za-z0-9_])" + re.escape(symbol) + r"(?![A-Za-z0-9_])")
    count = 0
    hits: list[str] = []
    def_resolved = definition_file.resolve()
    # 断言的原意是「除了本片实现＋本片判据之外，别处零引用」。
    stem = definition_file.stem
    test_names = {f"{stem}Tests.cs", f"{stem}Test.cs"}
    for path, lines in _load_corpus():
        resolved = path.resolve()
        if resolved == def_resolved:
            continue
        if path.name in test_names:
            continue
        for lineno, line in lines:
            if not pattern.search(line):
                continue
            count += 1
            if len(hits) < 3:
                hits.append(f"{path.relative_to(REPO)}:{lineno}: {line.strip()[:130]}")
    return count, hits


def main() -> int:
    assertions = find_assertions()
    print(f"共找到 {len(assertions)} 条「零引用/零命中/零判重」断言\n")

    stale: list[tuple[Path, int, str, str, int, list[str]]] = []
    holds = 0
    unparsed: list[tuple[Path, int, str]] = []

    for path, lineno, text, symbols in assertions:
        if not symbols:
            unparsed.append((path, lineno, text))
            continue
        # 对这条断言里的每个符号查引用；只要有一个已有外部引用，就是 STALE
        found_any = False
        for symbol in symbols:
            count, hits = references(symbol, path)
            if count > 0:
                stale.append((path, lineno, text, symbol, count, hits))
                found_any = True
        if not found_any:
            holds += 1

    if stale:
        print("=" * 70)
        print(f"‼️ STALE：{len(stale)} 处符号已被引用（断言失效）")
        print("=" * 70)
        for path, lineno, text, symbol, count, hits in stale:
            rel = path.relative_to(REPO)
            print(f"\n{rel}:{lineno}")
            print(f"  断言：{text[:140]}")
            print(f"  符号 `{symbol}` 外部引用 {count} 处：")
            for hit in hits:
                print(f"    {hit[:150]}")
    else:
        print("✅ 没有发现失效的零引用断言")

    if unparsed:
        print("\n" + "=" * 70)
        print(f"❓ UNPARSE：{len(unparsed)} 条抽不出可验证符号（需人工看）")
        print("=" * 70)
        for path, lineno, text in unparsed:
            print(f"  {path.relative_to(REPO)}:{lineno}  {text[:120]}")

    print(f"\n汇总：断言 {len(assertions)} 条 / 仍成立 {holds} / 失效符号 {len(stale)} / 待人工 {len(unparsed)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
