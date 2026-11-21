r"""P0 第二部分：同语义多处实现对照表。

目标：找出上游「同一段逻辑被写了多遍」的模式，检查 C# 侧是否已有一份、
或者将来落第二份时会不会分岔。

做法（保守，只报高置信）：
1. 从上游 packages/ 的实现文件里，抽取**长度 >= 40 字符的完整代码行**（归一化空白），
   把在 2 个以上**不同文件**里重复出现的行作为「同语义疑点」。
2. 对每个疑点，列出上游出现位置 + C# 侧是否已有对应实现（按该行的关键子串 grep）。

只读，不改文件。
"""

from __future__ import annotations

import re
import sys
from collections import defaultdict
from pathlib import Path

UPSTREAM = Path(r"E:\GitHub\deepseek-harness\packages")
REPO = Path(__file__).resolve().parents[2]
CS_ROOTS = [REPO / "src", REPO / "test"]

# 只扫实现（不扫测试），排除类型声明噪音
SKIP_PARTS = {"node_modules", "dist", "build", "tests", "__tests__", "spec"}
# 这些行太常见，重复不代表同语义
NOISE = re.compile(
    r"^\s*(?:import|export\s+\{|\}|//|/\*|\*|const\s+\w+\s*=\s*require|return\s+\w+;?$"
    r"|if\s*\(\s*\w+\s*===\s*undefined\s*\)|else\s*\{|try\s*\{|\}\s*catch"
    # 模板化/脚手架行：模块声明、默认导出、apply 签名、常见 null 检查
    r"|declare\s+module|export\s+default|export\s+function\s+apply\s*\(|export\s+const\s+\w+\s*="
    r"|typeof\s+\w+\s*===\s*'object'|addEventListener\(\s*'abort'|removeEventListener\(\s*'abort'"
    r"|new\s+AbortController\(\)|AbortSignal\.any|signal\.throwIfAborted|\.cleanup\b)"
)
MIN_LEN = 55


def upstream_impls() -> list[Path]:
    out = []
    for path in UPSTREAM.rglob("*.ts"):
        parts = {p.lower() for p in path.parts}
        if parts & SKIP_PARTS:
            continue
        if path.name.endswith(".spec.ts") or path.name.endswith(".test.ts"):
            continue
        if path.name.endswith(".d.ts"):
            continue
        out.append(path)
    return sorted(out)


def normalize(line: str) -> str:
    return re.sub(r"\s+", " ", line.strip())


def main() -> int:
    lines_by_text: dict[str, list[tuple[Path, int]]] = defaultdict(list)

    for path in upstream_impls():
        try:
            text = path.read_text(encoding="utf-8", errors="replace")
        except OSError:
            continue
        for index, line in enumerate(text.split("\n")):
            stripped = line.strip()
            if len(stripped) < MIN_LEN or NOISE.match(line):
                continue
            if stripped.startswith("*") or stripped.startswith("//"):
                continue
            lines_by_text[normalize(line)].append((path, index + 1))

    # 只保留跨文件的
    cross: list[tuple[str, list[tuple[Path, int]]]] = []
    for text, places in lines_by_text.items():
        files = {p for p, _ in places}
        if len(files) >= 2:
            cross.append((text, places))

    cross.sort(key=lambda item: -len({p for p, _ in item[1]}))

    print(f"上游实现文件 {len(upstream_impls())} 个；跨文件重复的代码行 {len(cross)} 条候选\n")

    if not cross:
        print("没有发现跨文件重复代码行。")
        return 0

    # 读 C# 侧全部代码行，用于判断"是否已有对应实现"
    cs_lines: list[str] = []
    for root in CS_ROOTS:
        for path in root.rglob("*.cs"):
            if "obj" in path.parts or "bin" in path.parts:
                continue
            cs_lines.append(path.read_text(encoding="utf-8", errors="replace"))
    cs_blob = "\n".join(cs_lines)

    reported = 0
    for text, places in cross[:40]:
        files = sorted({str(p.relative_to(UPSTREAM.parent)) for p, _ in places})
        # 找一个能代表这段逻辑的"指纹串"：取最长的连续标识符/字符串片段
        tokens = re.findall(r"[A-Za-z_][A-Za-z0-9_]{3,}|'[^']{4,}'|\"[^\"]{4,}\"", text)
        fingerprint = max(tokens, key=len) if tokens else ""
        present = bool(fingerprint) and fingerprint in cs_blob

        print(f"--- 跨 {len(files)} 个文件 ---")
        print(f"  行：{text[:130]}")
        for place in files[:4]:
            print(f"    {place}")
        if len(files) > 4:
            print(f"    …共 {len(files)} 处")
        print(f"  C# 侧指纹 `{fingerprint}`：{'已存在' if present else '未出现'}")
        print()
        reported += 1

    print(f"（已列前 {reported} 条；总候选 {len(cross)}）")
    return 0


if __name__ == "__main__":
    sys.exit(main())
