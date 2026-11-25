"""§627 对拍：上游 collectConfigDumpLayers vs 本仓 ConfigDumpLayers.Collect。

用法：
    python porting/scripts/crosscheck_config_dump_layers.py

它做三件事：
1. 造几组场景（bundle 层 / profile 用户层在不在 / home 层在不在 / argv 覆盖层 / defaultOnly）；
2. 让**上游** `apps/cli/src/dump-config.ts` 的 `collectConfigDumpLayers` 跑一次，拿到基准；
3. 让**本仓** `Dsh.Corpus config-dump-layers` 跑一次，逐层逐字段比对。

⚠️ 两边都只比"层列表"（label + 补丁 id 序列），不比补丁的完整内容：
补丁在两边都是各自的强类型对象，逐字段比会陷进 YAML 方言的表示差异里，
而**层的顺序、label 的形状、"缺席"与"空"的区别**才是本片要守的东西。
"""

from __future__ import annotations

import json
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
UPSTREAM = REPO.parent / "deepseek-harness"
# ⚠️ runner 必须放在 `apps/cli/` 下：构建产物 `apps/cli/lib/dump-config-*.js` 的
# import 走的是**包名**（`@deepseek-ai/dsh-app-boot`），Node 靠"从文件所在目录往上找
# node_modules"来解析它。`apps/cli/node_modules/@deepseek-ai/dsh-app-boot` 是指向
# workspace 包的符号链接，所以只有从 `apps/cli/` 里 import 才解析得到
# （§618 记过同一个坑：上游包名在根 `node_modules` 里解析不到）。
NODE_RUNNER = UPSTREAM / "apps" / "cli" / "porting-crosscheck-dump-layers.mjs"
CORPUS = REPO / "src/Dsh.Corpus/bin/Debug/net11.0/Dsh.Corpus.exe"

CASES: list[dict] = [
    {
        "name": "bundle-only",
        "bundles": [{"packageName": "@scope/pkg-a", "patches": [{"id": "a"}]}],
        "profilePatch": None,
        "homePatch": None,
        "argv": [],
        "defaultOnly": False,
    },
    {
        "name": "profile-layer-present",
        "bundles": [{"packageName": "@scope/pkg", "patches": []}],
        "profilePatch": [{"id": "profile-layer"}],
        "homePatch": None,
        "argv": [],
        "defaultOnly": False,
    },
    {
        "name": "profile-layer-absent",
        "bundles": [{"packageName": "@scope/pkg", "patches": []}],
        "profilePatch": None,
        "homePatch": None,
        "argv": [],
        "defaultOnly": False,
    },
    {
        "name": "home-layer-present",
        "bundles": [{"packageName": "@scope/pkg", "patches": []}],
        "profilePatch": None,
        "homePatch": [{"id": "home-layer"}],
        "argv": [],
        "defaultOnly": False,
    },
    {
        "name": "home-layer-absent",
        "bundles": [{"packageName": "@scope/pkg", "patches": []}],
        "profilePatch": None,
        "homePatch": None,
        "argv": [],
        "defaultOnly": False,
    },
    {
        "name": "argv-overlays-in-order",
        "bundles": [],
        "profilePatch": None,
        "homePatch": None,
        "argv": [{"file": "a.yml", "patches": [{"id": "alpha"}]}, {"file": "b.yml", "patches": [{"id": "beta"}]}],
        "defaultOnly": False,
    },
    {
        "name": "default-only-skips-the-rest",
        "bundles": [{"packageName": "@scope/pkg", "patches": [{"id": "bundle"}]}],
        "profilePatch": [{"id": "profile-layer"}],
        "homePatch": [{"id": "home-layer"}],
        "argv": [{"file": "a.yml", "patches": [{"id": "alpha"}]}],
        "defaultOnly": True,
    },
    {
        "name": "all-four-kinds",
        "bundles": [{"packageName": "@scope/pkg", "patches": [{"id": "bundle"}]}],
        "profilePatch": [{"id": "profile-layer"}],
        "homePatch": [{"id": "home-layer"}],
        "argv": [{"file": "a.yml", "patches": [{"id": "alpha"}]}],
        "defaultOnly": False,
    },
]

NODE_SOURCE = """\
import { readFileSync, mkdtempSync, mkdirSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
// ⚠️ 从**构建产物** import（不是 .ts 源）：`node --experimental-strip-types`
// 不支持 TypeScript 的参数属性（`constructor(message, readonly entries)`），
// 上游 `packages/boot/app-boot/src/index.ts` 里就有 ⇒ strip 模式直接 SyntaxError。
// 产物里的导出名被 minify 过：`collectConfigDumpLayers` 是 `t`。
import { t as collectConfigDumpLayers } from './lib/dump-config-CWs_HdOc.js'

const request = JSON.parse(readFileSync(0, 'utf8'))
const dir = mkdtempSync(join(tmpdir(), 'dsh-cc-'))
const home = join(dir, 'home')
mkdirSync(home, { recursive: true })
process.env.DSH_HOME = home

const profileDir = join(dir, 'profile')
mkdirSync(profileDir, { recursive: true })
const patchPath = join(profileDir, 'cordis.patch.yml')

const writePatches = (file, patches) => {
  if (patches === null) return
  const body = patches.map(p => `- id: ${p.id}\\n  disabled: true\\n`).join('')
  writeFileSync(file, body)
}

// profile 用户层：present ⇒ 写文件；absent ⇒ 不写。
writePatches(patchPath, request.profilePatch)

// home 用户层：present ⇒ 写文件；absent ⇒ 不写。
const homePatchFile = join(home, 'cordis.patch.yml')
writePatches(homePatchFile, request.homePatch)

// argv 覆盖层：按 argv 顺序写文件。
for (const overlay of request.argv) {
  writeFileSync(join(dir, overlay.file), overlay.patches.map(p => `- id: ${p.id}\\n  disabled: true\\n`).join(''))
}

const loaded = {
  name: 'custom',
  dir: profileDir,
  layers: request.bundles.map(b => ({
    packageName: b.packageName,
    packageDir: join(dir, 'pkg'),
    patchPaths: [],
    patches: b.patches.map(p => ({ id: p.id, overrides: { disabled: true } })),
  })),
  patchPath,
  patches: (request.profilePatch ?? []).map(p => ({ id: p.id, overrides: { disabled: true } })),
  skippedBundles: [],
}

const layers = collectConfigDumpLayers(loaded, request.defaultOnly, request.argv.map(o => join(dir, o.file)))

// 只投影能比的部分：label（**原样**输出绝对路径）＋ 补丁 id 序列。
// ⚠️ 归一化放在 Python 侧做：两边的临时目录**前缀不同**
// （上游 `dsh-cc-`、本仓 `dsh-corpus-layers-`），若在各自进程里替换成同一个占位符，
// 规则就得写成"认自己的前缀"，两边规则不同 ⇒ 归一化结果可能不同形。
// 统一在 Python 侧按同一条正则剥前缀，两边输入同形 ⇒ 输出必然同形。
const projected = layers.map(layer => ({
  label: layer.label,
  ids: layer.patches.map(p => p.id ?? null),
}))
process.stdout.write(JSON.stringify(projected))
"""

CORPUS_SOURCE = """\
using System.Text.Json;
using Dsh.Boot.AppBoot;
using Dsh.Cli;
using Dsh.Config;

var request = JsonDocument.Parse(Console.In.ReadToEnd()).RootElement;
var dir = Path.Combine(Path.GetTempPath(), "dsh-cc-" + Guid.NewGuid().ToString("n"));
var home = Path.Combine(dir, "home");
Directory.CreateDirectory(home);
var profileDir = Path.Combine(dir, "profile");
Directory.CreateDirectory(profileDir);
var patchPath = Path.Combine(profileDir, "cordis.patch.yml");

static string PatchBody(JsonElement patches)
{
    var lines = new List<string>();
    foreach (var patch in patches.EnumerateArray())
    {
        lines.Add("- id: " + patch.GetProperty("id").GetString() + "\\n  disabled: true\\n");
    }
    return string.Join("", lines);
}

if (request.GetProperty("profilePatch").ValueKind != JsonValueKind.Null)
{
    File.WriteAllText(patchPath, PatchBody(request.GetProperty("profilePatch")));
}

var homePatchFile = Path.Combine(home, "cordis.patch.yml");
if (request.GetProperty("homePatch").ValueKind != JsonValueKind.Null)
{
    File.WriteAllText(homePatchFile, PatchBody(request.GetProperty("homePatch")));
}

var argv = new List<string>();
foreach (var overlay in request.GetProperty("argv").EnumerateArray())
{
    var file = Path.Combine(dir, overlay.GetProperty("file").GetString()!);
    File.WriteAllText(file, PatchBody(overlay.GetProperty("patches")));
    argv.Add(file);
}

var bundles = new List<ProfileLayer>();
foreach (var bundle in request.GetProperty("bundles").EnumerateArray())
{
    var patches = new List<PatchOptions>();
    foreach (var patch in bundle.GetProperty("patches").EnumerateArray())
    {
        patches.Add(new PatchOptions
        {
            Id = patch.GetProperty("id").GetString(),
            Overrides = new Dsh.Loader.EntryOptionsPatch { Disabled = Dsh.Cosmokit.Optional<bool?>.Of(true) },
        });
    }
    bundles.Add(new ProfileLayer(
        bundle.GetProperty("packageName").GetString()!, Path.Combine(dir, "pkg"), [], patches));
}

var profilePatches = new List<PatchOptions>();
foreach (var patch in request.GetProperty("profilePatch").EnumerateArray())
{
    profilePatches.Add(new PatchOptions
    {
        Id = patch.GetProperty("id").GetString(),
        Overrides = new Dsh.Loader.EntryOptionsPatch { Disabled = Dsh.Cosmokit.Optional<bool?>.Of(true) },
    });
}

var loaded = new Profile("custom", profileDir, bundles, patchPath, profilePatches, []);
var layers = ConfigDumpLayers.Collect(loaded, request.GetProperty("defaultOnly").GetBoolean(), argv, home: home);

var portable = dir.Replace('\\\\', '/');
var projected = layers.Select(layer => new
{
    label = layer.Label.Replace(portable, "{{dir}}").Replace('\\\\', '/'),
    ids = layer.Patches.Select(patch => patch.Id).ToArray(),
}).ToArray();

Console.Out.Write(JsonSerializer.Serialize(projected));
"""


def run_node(payload: dict) -> list:
    NODE_RUNNER.write_text(NODE_SOURCE, encoding="utf-8")
    try:
        proc = subprocess.run(
            ["node", str(NODE_RUNNER)],
            cwd=str(UPSTREAM / "apps" / "cli"),
            input=json.dumps(payload).encode("utf-8"),
            capture_output=True,
            timeout=180,
        )
    finally:
        NODE_RUNNER.unlink(missing_ok=True)
    if proc.returncode != 0:
        raise RuntimeError(
            "node runner failed:\n" + proc.stderr.decode("utf-8", "replace")[-3000:])
    return json.loads(proc.stdout.decode("utf-8"))


def run_corpus(payload: dict) -> list:
    proc = subprocess.run(
        [str(CORPUS), "config-dump-layers"],
        cwd=str(REPO),
        input=json.dumps(payload).encode("utf-8"),
        capture_output=True,
        timeout=180,
    )
    if proc.returncode != 0:
        raise RuntimeError(
            "corpus runner failed:\n" + proc.stderr.decode("utf-8", "replace")[-3000:])
    return json.loads(proc.stdout.decode("utf-8"))


def normalize(layers: list) -> list:
    """把 label 里的临时目录前缀剥掉，只留相对部分。

    ⚠️ 两边的临时目录**前缀不同**（上游 `dsh-cc-`、本仓 `dsh-corpus-layers-`），
    所以归一化必须**在 Python 侧按同一条正则做**——若在各自进程里替换成同一个占位符，
    两边的规则就得写成"认自己的前缀"，规则不同则归一化结果可能不同形。
    """
    out = []
    for layer in layers:
        label = layer["label"].replace("\\", "/")
        # 剥掉 `<盘符>/.../Temp/dsh-cc-XXXX/` 与 `.../dsh-corpus-layers-XXXX/` 这类前缀。
        match = re.search(r"/(dsh-(?:cc|corpus-layers)-[^/]+)(/.*)?$", label)
        if match:
            label = "{{dir}}" + (match.group(2) or "")
        out.append({"label": label, "ids": layer["ids"]})
    return out


def main() -> int:
    if not CORPUS.exists():
        print(f"corpus exe missing: {CORPUS}")
        return 1

    failures = 0
    for case in CASES:
        payload = {
            "bundles": case["bundles"],
            "profilePatch": case["profilePatch"],
            "homePatch": case["homePatch"],
            "argv": case["argv"],
            "defaultOnly": case["defaultOnly"],
        }
        try:
            upstream = normalize(run_node(payload))
            mine = normalize(run_corpus(payload))
        except RuntimeError as error:
            print(f"{case['name']}: ERROR {error}")
            failures += 1
            continue

        if upstream == mine:
            print(f"{case['name']}: OK  {json.dumps(mine, ensure_ascii=False)}")
        else:
            failures += 1
            print(f"{case['name']}: MISMATCH")
            print(f"  upstream = {json.dumps(upstream, ensure_ascii=False)}")
            print(f"  mine     = {json.dumps(mine, ensure_ascii=False)}")

    print(f"\ncases={len(CASES)} failures={failures}")
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
