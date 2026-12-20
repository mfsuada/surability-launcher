# Manifest Surability

The launcher syncs every friend's profile to one published JSON file:

```
https://raw.githubusercontent.com/mfsuada/surability-launcher/main/manifest/surability.json
```

It never talks to the Raznar server and holds no server credentials. Plugin zips that are not on Thunderstore are GitHub Release assets of a prerelease tagged `manifest-r<N>`.

## Schema v1

```json
{
  "schemaVersion": 1,
  "name": "Surability",
  "revision": 1,
  "updatedAt": "2026-12-19T14:30:00+07:00",
  "notes": "one line shown in the app as 'what changed' (header + the 'Manifest rN tersedia' banner)",
  "game": { "steamAppId": 892970, "valheimVersion": "1.0.32" },
  "bepinex": { "package": "denikson-BepInExPack_Valheim", "version": "5.4.2360" },
  "mods": [ { "package": "treextr-PathOfValheiman", "version": "7.5.7", "required": true } ],
  "plugins": [ { "name": "PovEpicRings", "version": "1.0.0",
                 "url": "https://github.com/mfsuada/surability-launcher/releases/download/manifest-r1/Fajar-PovEpicRings-1.0.0.zip",
                 "sha256": "<hex>" } ],
  "configs": [ { "file": "treextr.pathofvalheiman.cfg", "mode": "force",
                 "url": "https://raw.githubusercontent.com/mfsuada/surability-launcher/main/manifest/config/treextr.pathofvalheiman.cfg",
                 "sha256": "<hex>" } ],
  "server": { "label": "Surability", "address": "game-gnl-jh3.raznar.net:27047" }
}
```

Since v0.1.2 the app shows `notes` in the update banner and computes the change list itself (packages added/updated, own plugins whose version or file changed, forced configs, mods dropped from the manifest) by comparing the manifest with the friend's profile. There is no separate "changes" field: keep `notes` to one short human line, e.g. `r3: SeneaL PoV Bridge 6.5.1 -> 6.8.0`.

| Field | Meaning |
|---|---|
| `revision` | Increases on every publish. The app shows "Ada update rN" when it is higher than the profile's `syncedRevision` (stored in the profile's `mods.json`). |
| `bepinex` | BepInExPack installed into the profile root. |
| `mods` | Thunderstore packages pinned by version (`Author-Name`), downloaded from `https://thunderstore.io/package/download/<Author>/<Name>/<ver>/`. The generator already expands dependencies; the app also installs any dependency a zip declares that nobody provides (latest version). |
| `plugins` | Own plugins in Thunderstore format (`manifest.json`, `icon.png`, `README.md`, `plugins/<Name>/<Name>.dll`). The app verifies `sha256` after download. Installed to `BepInEx/plugins/<Name>/`. |
| `configs` | Files for `BepInEx/config/`. `force` = overwrite on every Sync (the old file is backed up once to `<file>.bak-<ts>`), `default` = copy only when absent. Content lives in `manifest/config/`. |
| `server` | Shown in the app for reference. |

Sync rules: install missing/outdated mods and plugins at the pinned version (old folder removed first), enable them, apply configs. Mods that are not in the manifest are never removed or disabled.

`PovCannonWeapon` and `PovCannonQuiver` are admin-only and may never appear in the manifest; both the generator and the in-app publisher hard-fail if they do.

## Regenerate after a server mod update (CLI, PC division)

Inputs, all read-only:

- `~/.local/share/raznar-valheim/server-mods.json`: the authority for server packages and versions.
- The boss's r2modman profile `mods.yml` (`/mnt/c/Users/mfsua/AppData/Roaming/r2modmanPlus-local/Valheim/profiles/Surability/mods.yml`): BepInExPack version, versions of `extraClientMods`, dependency lists.
- `manifest/sources.json` (hand-maintained): `extraClientMods` (client add-ons friends should have, today `SatanicPanic-SeneaL_PoV_Bridge`), `plugins` (zip file names in `manifest/plugins-src/`, optional `tag`), `configs` (file names in `manifest/config/` + mode), `valheimVersion`, `server`.

Steps:

1. Update the inputs: refresh `server-mods.json` (skill `raznar-valheim-server`), drop new plugin zips into `manifest/plugins-src/` and list them in `sources.json`, edit configs in `manifest/config/`.
2. Dry run and read the diff:
   ```
   python3 tools/gen-manifest.py
   ```
3. Write it (bumps `revision` and `updatedAt`; refuses when nothing changed unless `--force`):
   ```
   python3 tools/gen-manifest.py --write --notes "r2: EpicLoot 0.16.4"
   ```
4. Run the two commands it prints, **release first** so the plugin URLs exist before friends see the new manifest:
   ```
   gh release create manifest-r<N> --repo mfsuada/surability-launcher --prerelease --latest=false --title "Manifest r<N>" --notes "..." manifest/plugins-src/*.zip
   git add manifest/surability.json manifest/config && git commit -m "manifest: r<N> — ..." && git push origin HEAD:main
   ```
5. Check: open the launcher, click **Cek update**; the header shows `Manifest Surability r<N>`.

Options: `--offline` (no Thunderstore lookups for dependencies), `--server-mods`, `--mods-yml`, `--sources`, `--out`.

## Publish from the app (admin mode)

On the boss's PC: **Pengaturan → Mode admin** (GitHub fine-grained token with Contents read/write on this repo, stored in Windows Credential Manager under `SurabilityLauncher/github`, or **Pakai token gh**). Each mod/plugin gets a **Publish / Pribadi** switch (default: Publish if it is in the live manifest), configs are flagged in the **Admin** tab. **Siapkan publish…** builds the manifest from the Publish items (dependencies included, own plugins zipped from `BepInEx/plugins/<Name>/`), fetches the live manifest, and shows the diff plus exactly what will be committed and uploaded. Only **Ya, publish** pushes: release `manifest-r<N>` + assets first, then `manifest/config/*`, then `manifest/surability.json`.

Rollback: the previous revision stays available as its own release; revert the commit on GitHub (or re-run the generator) to go back.
