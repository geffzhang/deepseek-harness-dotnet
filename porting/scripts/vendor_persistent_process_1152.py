"""§1152 C313：从上游已构建的真实 Node 持久 REPL bundle 生成可部署资产。

只做两处宿主传输/求值前门适配，Node repl、AsyncLocalStorage、JsonChannel、
输出账本、绑定命名空间全部保持上游逐字实现：
  1. 控制通道入口：DSH_PTC_CONTROL_NAMED_PIPE 存在时用 net.connect(pipeName)
     接入 .NET 全双工命名管道，否则回退上游 fd 7 单管；
  2. TypeScript 语法剥离：在真实 Node 进程内调用 node:module.stripTypeScriptTypes，
     对应上游 persistent.ts:342 的宿主侧剥离（C# 不内嵌 TS 剥离器）。
"""
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
UPSTREAM_DIR = Path('E:/GitHub/deepseek-harness/packages/ptc-runtime/ptc-runtime-node/lib')
DEST_DIR = ROOT / 'src/Dsh.Tools/Assets/ptc-runtime-node'

HEADER = '''/**
 * Vendored from upstream `packages/ptc-runtime/ptc-runtime-node/lib/persistent-process.js`
 * (built ESM bundle of `src/persistent-process.ts` + `src/persistent-process-entry.ts`)
 * by `porting/scripts/vendor_persistent_process_1152.py`.
 *
 * Only two host seams differ from the upstream bundle:
 *   - control transport: `DSH_PTC_CONTROL_NAMED_PIPE` prefers a .NET named-pipe duplex,
 *     otherwise falls back to the verbatim upstream fd 7 opener;
 *   - TypeScript stripping: calls `node:module.stripTypeScriptTypes` inside the real Node
 *     evaluation process (upstream calls it in `persistent.ts` before sending `data.code`).
 * The Node evaluation body (`repl` / `AsyncFunction`), `AsyncLocalStorage`, `JsonChannel`,
 * output capture and binding namespaces are the verbatim upstream execution body.
 */
'''

IMPORT_FROM = 'import { Socket } from "node:net";'
IMPORT_TO = 'import { Socket, connect } from "node:net";\nimport { stripTypeScriptTypes } from "node:module";'

SEAM = '''/** Host transport seam: .NET named-pipe control duplex instead of inherited fd 7. */
function openControlChannel() {
	const pipeName = process.env.DSH_PTC_CONTROL_NAMED_PIPE;
	if (pipeName !== undefined) {
		Reflect.deleteProperty(process.env, "DSH_PTC_CONTROL_NAMED_PIPE");
		return connect(pipeName);
	}
	return openInheritedControlChannel();
}
'''

ENTRY_FROM = 'runPersistentMain(openInheritedControlChannel(), Number(process.argv[2]), process);'
ENTRY_TO = SEAM + 'runPersistentMain(openControlChannel(), Number(process.argv[2]), process);'

PROGRAM_FROM = '\t\t\t\tconst program = data.code.trimStart().startsWith("{") ? `;${data.code}` : data.code;'
PROGRAM_TO = '''\t\t\t\tlet stripped;
\t\t\t\ttry {
\t\t\t\t\tstripped = stripTypeScriptTypes(data.code);
\t\t\t\t} catch (error) {
\t\t\t\t\tevaluation.finish(prepareException(error, logs.remainingOutputBytes(), data.maxOutputBytes));
\t\t\t\t\treturn;
\t\t\t\t}
\t\t\t\tconst program = stripped.trimStart().startsWith("{") ? `;${stripped}` : stripped;'''


STRIP_SEAM = '''/** Upstream index.ts:30-31,200-203: strip erasable TS inside an async function wrapper. */
const STRIP_PREFIX = "async function __dsh_program__() {\\n";
const STRIP_SUFFIX = "\\n}";
function stripProgram(code) {
	const stripped = stripTypeScriptTypes(STRIP_PREFIX + code + STRIP_SUFFIX);
	return stripped.slice(STRIP_PREFIX.length, stripped.length - STRIP_SUFFIX.length);
}
'''

PROCESS_ENTRY_FROM = 'runNodeMain(openInheritedControlChannel(), Number(process.argv[2]), process);'
PROCESS_ENTRY_TO = STRIP_SEAM + SEAM + 'runNodeMain(openControlChannel(), Number(process.argv[2]), process);'
PROCESS_CODE_FROM = "'use strict';\\n${data.code}"
PROCESS_CODE_TO = "'use strict';\\n${stripProgram(data.code)}"


def vendor(name: str, entry_from: str, entry_to: str, code_from: str | None = None,
           code_to: str | None = None) -> None:
    text = (UPSTREAM_DIR / f'{name}.js').read_text(encoding='utf-8')
    anchors = [IMPORT_FROM, entry_from]
    if code_from is not None:
        anchors.append(code_from)
    for anchor in anchors:
        assert text.count(anchor) == 1, f'upstream {name} anchor not unique: {anchor!r}'
    patched = HEADER + text.replace(IMPORT_FROM, IMPORT_TO)
    if code_from is not None:
        patched = patched.replace(code_from, code_to)
    patched = patched.replace(entry_from, entry_to)
    dest = DEST_DIR / f'{name}.js'
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_text(patched, encoding='utf-8', newline='\n')
    print(f'wrote {dest} ({len(patched)} bytes; upstream {len(text)} bytes)')


def main() -> None:
    vendor('persistent-process', ENTRY_FROM, ENTRY_TO, PROGRAM_FROM, PROGRAM_TO)
    vendor('process', PROCESS_ENTRY_FROM, PROCESS_ENTRY_TO, PROCESS_CODE_FROM, PROCESS_CODE_TO)


if __name__ == '__main__':
    main()
