#!/usr/bin/env python3
"""Regenerate manifest/surability.json for Surability Launcher (python3 stdlib only).

Sources (all read-only):
  * server-mods.json  -> server packages + versions (authority)
  * r2modman mods.yml -> BepInExPack version, extra client mods' versions, dependency lists
  * manifest/sources.json -> extra client mods, own plugin zips (manifest/plugins-src/), configs (manifest/config/)

Without --write it only prints the summary/diff. With --write it bumps `revision` and rewrites
manifest/surability.json. Committing, pushing and creating the GitHub release stay manual (printed at the end).
"""
import argparse
import datetime
import hashlib
import json
import os
import sys
import urllib.request
import zipfile

REPO = "mfsuada/surability-launcher"
RAW_BASE = f"https://raw.githubusercontent.com/{REPO}/main"
RELEASE_BASE = f"https://github.com/{REPO}/releases/download"
FORBIDDEN = ("PovCannonWeapon", "PovCannonQuiver")
USER_AGENT = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
              "(KHTML, like Gecko) Chrome/124.0 Safari/537.36 SurabilityLauncher-gen")

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_SERVER_MODS = os.path.expanduser("~/.local/share/raznar-valheim/server-mods.json")
DEFAULT_MODS_YML = os.environ.get(
    "SURABILITY_MODS_YML",
    "/mnt/c/Users/mfsua/AppData/Roaming/r2modmanPlus-local/Valheim/profiles/Surability/mods.yml")


def die(msg):
    print(f"ERROR: {msg}", file=sys.stderr)
    sys.exit(1)


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 16), b""):
            h.update(chunk)
    return h.hexdigest()


def parse_mods_yml(path):
    """Minimal parser for r2modman's mods.yml: name, versionNumber, enabled, dependencies per entry."""
    mods = {}
    cur = None
    section = None
    with open(path, encoding="utf-8") as f:
        for raw in f:
            line = raw.rstrip("\r\n")
            if line.startswith("- "):
                cur = {"version": {}, "dependencies": [], "enabled": True}
                section = None
                line = "  " + line[2:]
            if cur is None:
                continue
            stripped = line.strip()
            indent = len(line) - len(line.lstrip(" "))
            if indent == 2 and ":" in stripped:
                key, _, value = stripped.partition(":")
                value = value.strip()
                section = key
                if key == "name":
                    cur["name"] = value.strip("'\"")
                    mods[cur["name"]] = cur
                elif key == "enabled":
                    cur["enabled"] = value.lower() == "true"
            elif indent >= 4 and section == "versionNumber" and ":" in stripped:
                k, _, v = stripped.partition(":")
                cur["version"][k.strip()] = v.strip()
            elif indent >= 4 and section == "dependencies" and stripped.startswith("- "):
                cur["dependencies"].append(stripped[2:].strip().strip("'\""))
    result = {}
    for name, m in mods.items():
        v = m["version"]
        result[name] = {
            "version": f"{v.get('major', '0')}.{v.get('minor', '0')}.{v.get('patch', '0')}",
            "dependencies": m["dependencies"],
            "enabled": m["enabled"],
        }
    return result


def split_dep(dep):
    parts = dep.split("-")
    if len(parts) == 3:
        return f"{parts[0]}-{parts[1]}", parts[2]
    if len(parts) == 2:
        return dep, None
    return None, None


def thunderstore_deps(package, version):
    author, name = package.split("-", 1)
    url = f"https://thunderstore.io/api/experimental/package/{author}/{name}/{version}/"
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    try:
        with urllib.request.urlopen(req, timeout=30) as resp:
            text = resp.read().decode("utf-8", "replace")
    except Exception as exc:  # noqa: BLE001 - report and continue
        print(f"  ! tidak bisa ambil dependensi {package} {version}: {exc}")
        return []
    data = json.loads(text, strict=False)
    return data.get("dependencies", [])


def read_zip_manifest(path):
    with zipfile.ZipFile(path) as z:
        names = {n.replace("\\", "/"): n for n in z.namelist()}
        if "manifest.json" not in names:
            die(f"{path} tidak berisi manifest.json (format Thunderstore)")
        data = json.loads(z.read(names["manifest.json"]).decode("utf-8-sig"), strict=False)
        bad = [n for n in names if any(f.lower() in n.lower() for f in FORBIDDEN)]
        if bad:
            die(f"{path} berisi file plugin pribadi: {', '.join(bad)}")
        dlls = [n for n in names if n.lower().endswith(".dll")]
        if not any(n.startswith("plugins/") for n in dlls):
            die(f"{path}: dll harus ada di plugins/<Nama>/")
    return data["name"], data["version_number"]


def content_key(m):
    """The parts of a manifest that matter to friends (ignores revision/updatedAt/notes)."""
    return json.dumps({k: m.get(k) for k in ("bepinex", "mods", "plugins", "configs", "game", "server")}, sort_keys=True)


def diff(old, new):
    lines = []
    if not old:
        return ["(manifest baru)"]
    ob, nb = old.get("bepinex", {}), new["bepinex"]
    if ob.get("version") != nb["version"]:
        lines.append(f"~ BepInExPack {ob.get('version')} -> {nb['version']}")
    om = {m["package"]: m["version"] for m in old.get("mods", [])}
    nm = {m["package"]: m["version"] for m in new["mods"]}
    for p, v in nm.items():
        if p not in om:
            lines.append(f"+ mod {p} {v}")
        elif om[p] != v:
            lines.append(f"~ mod {p} {om[p]} -> {v}")
    lines += [f"- mod {p} {v}" for p, v in om.items() if p not in nm]
    op = {p["name"]: p for p in old.get("plugins", [])}
    for p in new["plugins"]:
        o = op.get(p["name"])
        if not o:
            lines.append(f"+ plugin {p['name']} {p['version']}")
        elif o["version"] != p["version"] or o["sha256"] != p["sha256"]:
            lines.append(f"~ plugin {p['name']} {o['version']} -> {p['version']}")
    lines += [f"- plugin {n}" for n in op if n not in {p['name'] for p in new['plugins']}]
    oc = {c["file"]: c for c in old.get("configs", [])}
    for c in new["configs"]:
        o = oc.get(c["file"])
        if not o:
            lines.append(f"+ config {c['file']} ({c['mode']})")
        elif o["sha256"] != c["sha256"] or o["mode"] != c["mode"]:
            lines.append(f"~ config {c['file']}")
    lines += [f"- config {f}" for f in oc if f not in {c['file'] for c in new['configs']}]
    return lines


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--server-mods", default=DEFAULT_SERVER_MODS)
    ap.add_argument("--mods-yml", default=DEFAULT_MODS_YML, help="r2modman profile mods.yml (read-only)")
    ap.add_argument("--sources", default=os.path.join(ROOT, "manifest", "sources.json"))
    ap.add_argument("--out", default=os.path.join(ROOT, "manifest", "surability.json"))
    ap.add_argument("--notes", help="one line shown in the app as 'what changed'")
    ap.add_argument("--write", action="store_true", help="write the manifest (bumps revision)")
    ap.add_argument("--force", action="store_true", help="write even when nothing changed")
    ap.add_argument("--offline", action="store_true", help="never query Thunderstore for dependencies")
    args = ap.parse_args()

    for p in (args.server_mods, args.mods_yml, args.sources):
        if not os.path.exists(p):
            die(f"tidak ditemukan: {p}")

    with open(args.server_mods, encoding="utf-8") as f:
        server = json.load(f)
    with open(args.sources, encoding="utf-8") as f:
        sources = json.load(f)
    yml = parse_mods_yml(args.mods_yml)
    old = None
    if os.path.exists(args.out):
        with open(args.out, encoding="utf-8") as f:
            old = json.load(f)
    revision = (old or {}).get("revision", 0) + 1

    server_pkgs = {k: v["version"] for k, v in server.get("packages", {}).items()}
    bep_pkg = sources.get("bepinex", {}).get("package", "denikson-BepInExPack_Valheim")
    bep_ver = sources.get("bepinex", {}).get("version") or yml.get(bep_pkg, {}).get("version")
    if not bep_ver:
        die(f"versi {bep_pkg} tidak ada di mods.yml / sources.json")

    mods = dict(server_pkgs)
    for extra in sources.get("extraClientMods", []):
        if extra not in yml:
            die(f"extraClientMods {extra} tidak ada di mods.yml")
        mods.setdefault(extra, yml[extra]["version"])

    # Expand dependencies until closed.
    queue = list(mods)
    added_deps = []
    while queue:
        pkg = queue.pop()
        ver = mods[pkg]
        if pkg in yml and yml[pkg]["version"] == ver:
            deps = yml[pkg]["dependencies"]
        elif args.offline:
            deps = yml.get(pkg, {}).get("dependencies", [])
        else:
            deps = thunderstore_deps(pkg, ver)
        for dep in deps:
            dep_id, dep_ver = split_dep(dep)
            if not dep_id or dep_id.split("-", 1)[1].startswith("BepInExPack") or dep_id in mods:
                continue
            mods[dep_id] = server_pkgs.get(dep_id) or yml.get(dep_id, {}).get("version") or dep_ver
            added_deps.append(f"{dep_id} {mods[dep_id]} (dependensi {pkg})")
            queue.append(dep_id)

    plugins = []
    for p in sources.get("plugins", []):
        path = os.path.join(ROOT, "manifest", "plugins-src", p["file"])
        if not os.path.exists(path):
            die(f"plugin zip tidak ada: {path}")
        name, version = read_zip_manifest(path)
        tag = p.get("tag") or f"manifest-r{revision}"
        plugins.append({"name": name, "version": version, "url": f"{RELEASE_BASE}/{tag}/{p['file']}",
                        "sha256": sha256_file(path)})

    configs = []
    for c in sources.get("configs", []):
        if any(f.lower() in c["file"].lower() for f in FORBIDDEN):
            die(f"config plugin pribadi tidak boleh masuk manifest: {c['file']}")
        path = os.path.join(ROOT, "manifest", "config", c["file"])
        if not os.path.exists(path):
            die(f"config tidak ada: {path}")
        mode = c.get("mode", "force")
        if mode not in ("force", "default"):
            die(f"mode config {c['file']} harus force/default")
        configs.append({"file": c["file"], "mode": mode, "url": f"{RAW_BASE}/manifest/config/{c['file']}",
                        "sha256": sha256_file(path)})

    names = list(mods) + [p["name"] for p in plugins]
    leaked = [n for n in names if any(f.lower() in n.lower() for f in FORBIDDEN)]
    if leaked:
        die(f"plugin pribadi tidak boleh masuk manifest: {', '.join(leaked)}")

    now = datetime.datetime.now(datetime.timezone(datetime.timedelta(hours=7))).replace(microsecond=0)
    manifest = {
        "schemaVersion": 1,
        "name": sources.get("name", "Surability"),
        "revision": revision,
        "updatedAt": now.isoformat(),
        "notes": "",
        "game": {"steamAppId": 892970, "valheimVersion": sources.get("valheimVersion")},
        "bepinex": {"package": bep_pkg, "version": bep_ver},
        "mods": [{"package": k, "version": mods[k], "required": True} for k in sorted(mods, key=str.lower)],
        "plugins": plugins,
        "configs": configs,
        "server": sources.get("server"),
    }
    changes = diff(old, manifest)
    if old:
        # Plugin URLs move to the new release tag every revision; that alone is not a change.
        same = content_key({**old, "plugins": [{**p, "url": ""} for p in old.get("plugins", [])]}) == \
            content_key({**manifest, "plugins": [{**p, "url": ""} for p in plugins]})
    else:
        same = False
    manifest["notes"] = args.notes or (f"r{revision}: " + ("; ".join(changes[:6]) if changes else "tanpa perubahan isi"))

    print(f"Manifest {manifest['name']} r{revision} ({manifest['updatedAt']})")
    print(f"  BepInExPack {bep_ver}")
    print(f"  {len(manifest['mods'])} mod Thunderstore ({len(server_pkgs)} dari server-mods.json):")
    for m in manifest["mods"]:
        print(f"    {m['package']} {m['version']}")
    for d in added_deps:
        print(f"  + {d}")
    for p in plugins:
        print(f"  plugin {p['name']} {p['version']} sha256 {p['sha256'][:12]}…")
    for c in configs:
        print(f"  config {c['file']} ({c['mode']})")
    print("Perubahan dibanding manifest sekarang:")
    for line in changes or ["(tidak ada)"]:
        print(f"  {line}")

    if not args.write:
        print("\nDry run. Tambahkan --write untuk menulis manifest/surability.json.")
        return
    if same and not args.force:
        print("\nTidak ada perubahan isi; manifest tidak ditulis (pakai --force untuk tetap bump revisi).")
        return
    with open(args.out, "w", encoding="utf-8", newline="\n") as f:
        json.dump(manifest, f, indent=2, ensure_ascii=False)
        f.write("\n")
    zips = " ".join(f"manifest/plugins-src/{p['file']}" for p in sources.get("plugins", []))
    print(f"\nDitulis: {os.path.relpath(args.out, ROOT)}")
    print("Langkah berikut (manual, urutan penting — release dulu supaya URL plugin sudah hidup):")
    print(f"  gh release create manifest-r{revision} --repo {REPO} --prerelease --latest=false "
          f"--title \"Manifest r{revision}\" --notes \"{manifest['notes']}\" {zips}")
    summary = manifest["notes"].split(": ", 1)[1] if manifest["notes"].startswith(f"r{revision}: ") else manifest["notes"]
    print(f"  git add manifest/surability.json manifest/config && git commit -m \"manifest: r{revision} — {summary}\" && git push origin HEAD:main")


if __name__ == "__main__":
    main()
