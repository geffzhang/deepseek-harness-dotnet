"""§1172 C313：离线核对 vendored 真 Node bundle 与上游 lib 产物的逐字一致性。

按 `vendor_persistent_process_1152.py` 的宿主 seam 规则重放上游变换，与随包资产逐字比对；
任何漂移（上游未同步或 seam 被误改）都会以非零退出码失败。
"""

from __future__ import annotations

import importlib.util
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
VENDOR = ROOT / "porting/scripts/vendor_persistent_process_1152.py"

spec = importlib.util.spec_from_file_location("vendor_persistent_process_1152", VENDOR)
assert spec is not None and spec.loader is not None
vendor = importlib.util.module_from_spec(spec)
spec.loader.exec_module(vendor)

CASES = [
    ("persistent-process", vendor.ENTRY_FROM, vendor.ENTRY_TO, vendor.PROGRAM_FROM, vendor.PROGRAM_TO),
    ("process", vendor.PROCESS_ENTRY_FROM, vendor.PROCESS_ENTRY_TO, vendor.PROCESS_CODE_FROM, vendor.PROCESS_CODE_TO),
]


def main() -> int:
    ok = True
    for name, entry_from, entry_to, code_from, code_to in CASES:
        upstream = (vendor.UPSTREAM_DIR / f"{name}.js").read_text(encoding="utf-8")
        expected = vendor.HEADER + upstream.replace(vendor.IMPORT_FROM, vendor.IMPORT_TO)
        if code_from is not None:
            expected = expected.replace(code_from, code_to)
        expected = expected.replace(entry_from, entry_to)
        actual = (vendor.DEST_DIR / f"{name}.js").read_text(encoding="utf-8")
        match = actual == expected
        ok &= match
        print(f"{name}: {'MATCH' if match else 'DRIFT'} upstream={len(upstream)} patched={len(expected)} vendored={len(actual)}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
