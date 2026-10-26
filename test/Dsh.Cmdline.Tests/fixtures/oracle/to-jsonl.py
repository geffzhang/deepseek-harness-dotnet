"""把 `oracle.json`（录制脚本的产物）转成 `args-oracle.jsonl`（测试读的语料）。

用法：
    python to-jsonl.py oracle.json [目标 args-oracle.jsonl]

**首行（`_note` 元数据）从目标文件里原样保留**，不在这里再写一份——两处各写一份说明，
迟早会有一处过期。目标文件不存在时，首行需要一个内置的兜底。

**这条检查是重点**：转换时逐行比对"目标文件里已有的行"与"新生成的前 N 行"，
必须**逐字节相同**（`existing_rows_unchanged`）。不同就退出码 2，不写文件。
补语料只允许**在末尾追加**——否则"扩充语料"会变成"悄悄改期望值"。
"""

import json
import pathlib
import sys

FALLBACK_NOTE = (
    '{"_note": "上游 apps/cli/src/args.ts 的 parseDshArgs 实跑生成，禁止手改。",'
    ' "_source": "E:/GitHub/deepseek-harness @ 687f282e, apps/cli/src/args.ts",'
    ' "_how": "commander 15.0.0；node 22.22.2 --experimental-strip-types；'
    'parseDshArgs(argv, \'1.2.3\', manage)，mock process.exit / stdout / stderr",'
    ' "_fields": "argv=参数数组；manage=是否允许 Desktop 管理插件（只对 plugin 分支有效）；'
    'exit+stdout+stderr=直接退出；invocation=解析出的调用"}'
)


def main(argv):
    if len(argv) < 2:
        print(__doc__)
        return 1

    source = pathlib.Path(argv[1])
    target = pathlib.Path(argv[2]) if len(argv) > 2 else pathlib.Path('args-oracle.jsonl')

    records = json.loads(source.read_text(encoding='utf-8'))
    generated = [json.dumps(record, ensure_ascii=False) for record in records]

    note = FALLBACK_NOTE
    previous = []
    if target.exists():
        existing = target.read_text(encoding='utf-8').split('\n')
        if existing and existing[0].strip():
            note = existing[0]
        previous = [line for line in existing[1:] if line.strip()]

    if previous:
        unchanged = (
            len(generated) >= len(previous)
            and all(generated[i] == previous[i] for i in range(len(previous)))
        )
        print(f'existing_rows_unchanged: {unchanged} ({len(previous)} rows)')
        if not unchanged:
            for i in range(min(len(previous), len(generated))):
                if generated[i] != previous[i]:
                    print(f'first difference at data row {i + 1} (file line {i + 2}):')
                    print('  old:', previous[i][:200])
                    print('  new:', generated[i][:200])
                    break
            print('refusing to write: extend the recorder, do not edit expectations')
            return 2

    target.write_text('\n'.join([note, *generated]) + '\n', encoding='utf-8', newline='\n')
    print(f'data rows: {len(generated)} -> {target}')
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
