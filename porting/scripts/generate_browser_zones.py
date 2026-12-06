"""Regenerate the invariant Host's browser time-zone data using Node Intl and IANA tzdata."""

import json
from pathlib import Path
import subprocess
from zoneinfo import available_timezones


if __name__ == "__main__":
    names = sorted(zone for zone in available_timezones() if "/" in zone or zone == "UTC")
    if "Asia/Chongqing" not in names:
        raise RuntimeError("An IANA database with backward links is required")
    script = """
const zones = JSON.parse(require('node:fs').readFileSync(0, 'utf8'));
for (const name of zones) {
  let canonical;
  try { canonical = new Intl.DateTimeFormat('en-US', {timeZone:name}).resolvedOptions().timeZone; }
  catch (error) { if (error instanceof RangeError) continue; throw error; }
  console.log(name + '=' + canonical);
}
"""
    result = subprocess.run(["node", "-e", script], input=json.dumps(names), text=True,
                            capture_output=True, check=True)
    target = Path(__file__).resolve().parents[2] / "src" / "Dsh.Desktop.Host" / "BrowserZones.txt"
    target.write_text(result.stdout, encoding="ascii", newline="\n")
