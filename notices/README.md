# Bundled dependency notices

These license/NOTICE texts preserve the original copyright and license wording;
three files have only the whitespace normalization described below. They do not
replace the repository's root MIT `LICENSE` or separate Strømligning CC BY-NC data terms.

`manifest.json` maps **exact restored package IDs/versions** to these files and
records their source URLs and SHA-256 digests. `sha256` always identifies the
vendored bytes copied into the archive. For the three normalized files,
`sourceSha256` separately preserves the original raw-source digest and
`normalization` explicitly describes the whitespace-only transformation. For all
other files, `sha256` identifies both raw-source and vendored/packaged bytes.
Copyright and license values and nuspec digests were transcribed from the
corresponding restored NuGet packages.
`licenseType` distinguishes SPDX expressions from package-relative license files.
The original upstream copyright/license/NOTICE text is never rewritten to match a
package's copyright metadata; both are preserved in the archive.

The Spectre, Microsoft.Data.Sqlite and SQLitePCLRaw package nuspecs declare license
expressions but omit the full texts. Their texts were retrieved using public HTTPS
at the **repository commits recorded by those packages**. SQLite's `LICENSE.txt`
comes directly from its 3.53.4 nupkg. SQLitePCLRaw.bundle_e_sqlite3 is a metadata-only
package whose nuspec has no repository commit; it declares Apache-2.0 and requires
SQLitePCLRaw.config.e_sqlite3 3.0.5. Its license/NOTICE are supplied from that exact
config dependency's recorded commit, explicitly identified in `licenseSource`.
The core/provider and config commits have byte-identical license/NOTICE texts but
retain separate provenance. No license terms or copyright dates were invented.

Only `sqlite/LICENSE.txt`, `sqlitepclraw-core/NOTICE.TXT` and
`sqlitepclraw-config/NOTICE.TXT` are normalized: trim trailing ASCII spaces per line,
remove redundant final blank lines, and retain one final LF. Leading/internal blank
lines and every non-whitespace byte remain unchanged. The original source URLs,
commits and raw-source hashes remain recorded. TC06 reconstructs the exact captured
raw whitespace, validates its original hash and the precise transformation, and
checks packaged bytes and provenance. Packaging still rejects any changed vendored
bytes against `sha256`; normalization is not performed or tolerated during packaging.

## Archive contract

`scripts/release.py package-cli` reads `stroem.deps.json` from the actual publish
output and NuGet package folders from `src/Stroem.Cli/obj/project.assets.json`.
For the **actual runtime RID/version**, it copies both `LICENSE.TXT` and
`THIRD-PARTY-NOTICES.TXT` directly from the restored
`Microsoft.NETCore.App.Runtime.RID/VERSION` pack. They are not hard-coded to this
checkout's host or runtime version, and are not downloaded during packaging.
Both runtime files remain byte-identical to the restored pack; the three vendored
whitespace transformations above never apply to runtime legal files.

Each archive contains:

- root `LICENSE`: this repository's unchanged MIT notice;
- `licenses/PACKAGE_ID/VERSION/`: full applicable license/NOTICE files;
- `licenses/PROVENANCE.json`: exact dependency identities, original package copyright
  metadata, source URLs and digests for every included notice. Runtime source URLs
  identify the exact NuGet pack and internal file. Other dependency entries also
  retain the NuGet content hash from the published deps file.

All six standalone CI RIDs use this same packaging path. A missing runtime pack,
missing/empty required text, changed vendored text, unknown dependency/version,
missing runtime or mismatched publish/archive RID **fails** packaging. Build/publish
must precede packaging; copying only the publish directory to another machine
without the restored runtime notices is intentionally insufficient.

When upgrading dependencies, review their exact package/repository license and
applicable NOTICE texts, update this manifest and provenance, and rerun TC05 and
all distribution checks. Do not silently drop a notice or substitute a generic
license summary. Tests use synthetic RID/cache layouts for propagation/failure
cases, plus an actual current-host self-contained publish/archive/extract check;
these fixtures do not establish foreign-platform execution.
