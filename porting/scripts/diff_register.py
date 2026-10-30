#!/usr/bin/env python3
"""差异登记账的维护工具。

机器可读源是 `differences.jsonl`；`02-differences.md` 的登记表由本脚本的 `render` 生成。

用法：
    python diff_register.py list
    python diff_register.py new --title "…" --what "…" --cause "…" --decision "…" --test "…" [--status accepted]
    python diff_register.py update C001 --test "tests/…"
    python diff_register.py render

纪律（与 02-differences.md 正文一致）：
  - 不得手改 `02-differences.md` 的登记表区域（`<!-- RENDER:START -->` 与 `<!-- RENDER:END -->` 之间）。
  - 新条目必须先查表，避免同一件事登记两次。
  - `new` 默认写 `gap`：只有确实补齐了才允许 `accepted`，且必须给出可执行的测试落点。
    （空口"已接受"是这本账最容易退化成摆设的方式。）
"""

from __future__ import annotations

import argparse
import datetime
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
JSONL = ROOT / "differences.jsonl"
MD = ROOT / "02-differences.md"

RENDER_START = "<!-- RENDER:START -->"
RENDER_END = "<!-- RENDER:END -->"

HEADER = [
    "| 编号 | 标题 | 现象 | 原因 | 决策 | 测试 | 状态 |",
    "|---|---|---|---|---|---|---|",
]

STATUS_LABEL = {
    "accepted": "已接受",
    "gap": "真实缺口",
    "resolved": "已闭合",
    "retired": "不适用",
}

ID_RE = re.compile(r"^([A-Z])(\d{3})$")


def load() -> list[dict]:
    if not JSONL.exists():
        return []
    entries = []
    with JSONL.open(encoding="utf-8") as handle:
        for number, line in enumerate(handle, start=1):
            line = line.strip()
            if not line:
                continue
            try:
                entries.append(json.loads(line))
            except json.JSONDecodeError as error:
                raise SystemExit(f"{JSONL}:{number}: 不是合法 JSON：{error}") from error
    return entries


def save(entries: list[dict]) -> None:
    entries = sorted(entries, key=sort_key)
    with JSONL.open("w", encoding="utf-8", newline="\n") as handle:
        for entry in entries:
            handle.write(json.dumps(entry, ensure_ascii=False) + "\n")


def sort_key(entry: dict) -> tuple[str, int]:
    match = ID_RE.match(entry["id"])
    if not match:
        raise SystemExit(f"编号不合规（应为一个大写字母 + 三位数字）：{entry['id']}")
    return (match.group(1), int(match.group(2)))


def next_id(entries: list[dict], prefix: str) -> str:
    numbers = [sort_key(entry)[1] for entry in entries if sort_key(entry)[0] == prefix]
    return f"{prefix}{(max(numbers) + 1) if numbers else 1:03d}"


def cell(value: str) -> str:
    """把一段文字安全地放进表格单元格。

    竖线必须转义：单元格里的裸 `|` 会切断整行，让这一条的各个字段错位到别的列去，
    而 Markdown 不会报错——它只是安静地渲染成一张歪掉的表。已经被转义过的先还原成裸竖线
    再统一转义，否则重复渲染会累积反斜杠。
    """
    return value.replace("\\|", "|").replace("|", "\\|").replace("\n", "<br>")


def render(entries: list[dict]) -> str:
    lines = list(HEADER)
    for entry in sorted(entries, key=sort_key):
        status = STATUS_LABEL.get(entry["status"], entry["status"])
        cells = [
            cell(f"`{entry['id']}`"),
            cell(entry["title"]),
            cell(entry["what"]),
            cell(entry["cause"]),
            cell(entry["decision"]),
            cell(entry.get("test", "")),
            cell(status),
        ]
        lines.append("| " + " | ".join(cells) + " |")
    return "\n".join(lines)


def cmd_list(args: argparse.Namespace) -> int:
    entries = load()
    for entry in sorted(entries, key=sort_key):
        print(f"{entry['id']}  {entry['status']:9}  {entry['title']}")
    print(f"\n共 {len(entries)} 条")
    return 0


def cmd_new(args: argparse.Namespace) -> int:
    entries = load()
    prefix = args.prefix.upper()
    if args.id:
        if any(entry["id"] == args.id for entry in entries):
            raise SystemExit(f"编号 {args.id} 已存在")
        new_id = args.id.upper()
    else:
        new_id = next_id(entries, prefix)

    entry = {
        "id": new_id,
        "title": args.title,
        "what": args.what,
        "cause": args.cause,
        "decision": args.decision,
        "test": args.test,
        "status": args.status,
        "created": args.created,
    }
    entries.append(entry)
    save(entries)
    cmd_render(argparse.Namespace())
    print(f"已登记 {new_id}")
    return 0


def cmd_update(args: argparse.Namespace) -> int:
    entries = load()
    target = next((entry for entry in entries if entry["id"] == args.id.upper()), None)
    if target is None:
        raise SystemExit(f"找不到 {args.id}")

    for field in ("title", "what", "cause", "decision", "test", "status", "created"):
        value = getattr(args, field, None)
        if value is not None:
            target[field] = value

    save(entries)
    cmd_render(argparse.Namespace())
    print(f"已更新 {target['id']}")
    return 0


def cmd_render(args: argparse.Namespace) -> int:
    entries = load()
    text = MD.read_text(encoding="utf-8")

    start = text.find(RENDER_START)
    end = text.find(RENDER_END)
    if start < 0 or end < 0 or end < start:
        raise SystemExit("02-differences.md 缺少 RENDER:START / RENDER:END 标记")

    head = text[: start + len(RENDER_START)]
    tail = text[end:]
    # 显式写 LF：Path.write_text 的默认 newline=None 会在 Windows 上把整篇翻成 CRLF，
    # 让一次"只改一行"的登记变成 109 行全变。
    with MD.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write(head + "\n" + render(entries) + "\n" + tail)
    print(f"已重新渲染 {len(entries)} 条")
    return 0


# ---------------------------------------------------------------------------
# check：把"登记前先 grep 测试名"这条纪律变成可机检的东西
# ---------------------------------------------------------------------------

# `SessionPositionsTests.SeqRejectsNegativeZero` 这种 Class.Method 形态。
# `(?!cs\b)` 必须留着：`EventDispatchTests.cs` 的文件名也匹配 Class.Method 的形状，
# 少了它会把每一个测试文件名都当成一个不存在的方法报出来（第一次写这条规则时正是如此）。
# `Tests` 必须**在捕获组里面**：写成 `([A-Z]\w*)Tests\.` 时类名会丢掉后缀，
# 于是 `per_class` 永远查不到键，"方法在、但不在这个类里"这条检查静默失效。
TEST_ID_RE = re.compile(r"\b([A-Z]\w*Tests)\.(?!cs\b)(\w+)")
CS_PATH_RE = re.compile(r"[\w./-]*\.cs\b")

# 仓根是 `porting/` 的父目录。
REPO = ROOT.parent


def collect_test_surface() -> tuple[set[str], dict[str, set[str]]]:
    """扫 `test/` 下全部 C# 测试，收集方法名集合与"类 → 方法"映射。"""
    methods: set[str] = set()
    per_class: dict[str, set[str]] = {}
    for path in (REPO / "test").rglob("*.cs"):
        text = path.read_text(encoding="utf-8", errors="replace")
        current: str | None = None
        for line in text.splitlines():
            declared = re.search(r"\bclass (\w+)", line)
            if declared:
                current = declared.group(1)
            found = re.search(r"public (?:void|async Task) (\w+)", line)
            if found:
                methods.add(found.group(1))
                if current:
                    per_class.setdefault(current, set()).add(found.group(1))
    return methods, per_class


def resolve_cs_path(fragment: str) -> bool:
    """一个 `.cs` 片段是否指向真实文件（容忍 `tests/` 与 `test/` 的历史混写）。"""
    fragment = fragment.strip().strip("`*")
    if not fragment:
        return False
    candidates = [fragment]
    if fragment.startswith("tests/"):
        candidates.append("test/" + fragment[len("tests/"):])
    elif fragment.startswith("test/"):
        candidates.append("tests/" + fragment[len("test/"):])
    return any((REPO / candidate).exists() for candidate in candidates)


def has_landing(test: str, methods: set[str], per_class: dict[str, set[str]]) -> bool:
    """`test` 字段里是否至少有一个**此刻就能跑**的落点。

    只认两类：真实存在的 `.cs` 文件、真实存在的方法名。`corpus/` 一律不算——
    语料目录目前只有一个 README，把"计划要造语料"当成落点等于什么都没检查。
    """
    for match in TEST_ID_RE.finditer(test):
        cls, method = match.group(1), match.group(2)
        if method in methods and (cls not in per_class or method in per_class[cls]):
            return True
    return any(resolve_cs_path(fragment) for fragment in CS_PATH_RE.findall(test))


def cmd_check(args: argparse.Namespace) -> int:
    entries = load()
    methods, per_class = collect_test_surface()

    errors: list[str] = []
    unlanded: list[str] = []
    titles: dict[str, str] = {}

    for entry in sorted(entries, key=sort_key):
        identifier = entry["id"]
        if entry.get("status") not in STATUS_LABEL:
            errors.append(f"{identifier}: 状态 {entry.get('status')!r} 不在 {sorted(STATUS_LABEL)} 里")

        duplicate = titles.get(entry["title"])
        if duplicate is not None:
            errors.append(f"{identifier}: 标题与 {duplicate} 重复（同一件事登记了两次？）")
        else:
            titles[entry["title"]] = identifier

        test = entry.get("test", "")
        if entry.get("status") in ("accepted", "resolved") and not test.strip():
            # `new` 默认写 gap 就是为这一步：空口"已接受"是这本账最容易退化成摆设的方式。
            errors.append(f"{identifier}: {entry['status']} 但 test 字段为空")

        for match in TEST_ID_RE.finditer(test):
            cls, method = match.group(1), match.group(2)
            if method not in methods:
                errors.append(f"{identifier}: 引用了不存在的测试 {cls}.{method}")
            elif cls in per_class and method not in per_class[cls]:
                errors.append(f"{identifier}: {method} 存在，但不在 {cls} 里")

        if entry.get("status") == "accepted" and not has_landing(test, methods, per_class):
            unlanded.append(f"{identifier}: {test[:100]}")

    print(f"检查 {len(entries)} 条：硬错误 {len(errors)}，accepted 里测试路径仍是规划 {len(unlanded)}")
    for message in errors:
        print(f"  错误 {message}")

    if unlanded:
        # 这不是硬错误。《02-differences.md》第 22 行对 accepted 的定义是
        # "已定设计决策、测试路径已规划"——方案阶段（C001–C034、E/N/S/T 系列）登记的那批
        # 正是这个意思，字段里写着"（规划）"。B0 之后的口径收紧成"路径要真实"，
        # 两层的差别靠这个计数显式保留着，而不是靠人记。
        #
        # 默认只计数、`--strict` 才逐条列出来并失败：规则要能被日常跑，才有防假绿的作用；
        # 一跑就红 60 条的检查，第二天就没人跑了。
        print("  （逐条明细用 --strict 看）")
        if args.strict:
            for message in unlanded:
                print(f"  规划中 {message}")

    return 1 if errors or (args.strict and unlanded) else 0


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)

    sub.add_parser("list").set_defaults(func=cmd_list)
    sub.add_parser("render").set_defaults(func=cmd_render)

    check = sub.add_parser("check", help="校验台账：引用的测试是否真的存在、有无重复与空口 accepted")
    check.add_argument("--strict", action="store_true", help="accepted 无可达落点也逐条列出并失败")
    check.set_defaults(func=cmd_check)

    new = sub.add_parser("new")
    new.add_argument("--id", default=None, help="显式编号；省略则按前缀自增")
    new.add_argument("--prefix", default="C", help="省略 --id 时使用的编号前缀")
    new.add_argument("--title", required=True)
    new.add_argument("--what", required=True)
    new.add_argument("--cause", required=True)
    new.add_argument("--decision", required=True)
    new.add_argument("--test", default="")
    new.add_argument("--status", default="gap", choices=sorted(STATUS_LABEL))
    # ⚠️ 以前这里写死 `"2026-10-23"`，于是每一次 `new` 都静默记成那一天：
    # 台账里"最近加的条目"看起来比老的还早，而没有任何东西会红。改成取当天。
    new.add_argument("--created", default=datetime.date.today().isoformat())
    new.set_defaults(func=cmd_new)

    update = sub.add_parser("update")
    update.add_argument("id")
    # `created` 也在可改之列：一条写错日期的条目除了删号重登没有别的办法，
    # 而重登会换掉编号——编号正是别处引用的东西。
    for field in ("title", "what", "cause", "decision", "test", "status", "created"):
        update.add_argument(f"--{field}", default=None)
    update.set_defaults(func=cmd_update)

    args = parser.parse_args(argv)
    return args.func(args)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
