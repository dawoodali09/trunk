# Legacy data migration runbook

How to move the files and records of the legacy File Manager (`fu.dawoodali.co.nz`, ASP.NET MVC 5, SQL Server database `FileUploadDB`) into Trunk. The policy is in [D-013](decisions.md#d-013-legacy-migration-and-decommission), and the tool is described in [D-018](decisions.md#d-018-legacy-import-tool).

Every numbered step that changes something needs an explicit **GO** from the owner in `communication.md`.

## What gets migrated

| Legacy | Trunk |
|---|---|
| `MediaFiles.mediaid` | `StoredFile.LegacyId` (unique; this is what makes re-runs safe) |
| `MediaFiles.filename` (stored without extension) | Display name, with the extension restored from the stored file name |
| `MediaFiles.filepath` (`~/UploadMediaFiles/<name>_<yyyyMMddHHmmss>.<ext>`) | `StoredFile.LegacyPath`, so old `/UploadMediaFiles/<name>` links redirect to the file for its owner |
| Time stamp in the stored name (server local time, NZ) | Upload date (UTC). If the name has no valid stamp, the file's modified time is used. |
| `MediaFiles.filesize` (KB) | Checked only. The real size on disk is used, and a mismatch is reported as a warning. |
| File bytes in `UploadMediaFiles/` | Copied into Trunk storage under a new random key. SHA-256 is computed from the copy. |

The legacy app had no users, so **every migrated file belongs to one Trunk account** chosen by the owner (`--owner`). Storage quotas are not enforced during import. Check the owner's usage in **Admin → Users** afterwards and raise their quota if needed.

The legacy folder and database are only ever read.

## 1. Export the manifest (optional, only if the legacy database is reachable)

**You can skip this step.** Without `--manifest`, the importer reads only the `UploadMediaFiles` folder (D-021): every file there is imported, the display name comes from the stored name with its `_yyyyMMddHHmmss` stamp removed, and the upload date comes from that stamp. No SQL Server is needed. What a manifest adds: the original name exactly as the user typed it (for example with commas or a different extension), `mediaid` for the report, a size cross-check, and leaving out files the old app never listed.

If `FileUploadDB` is available, run this in **Windows PowerShell 5.1** (`powershell.exe`, which has `System.Data.SqlClient` built in), on or near the legacy SQL Server. Do not use `sqlcmd -o`: it does not quote fields, and file names can contain commas.

```powershell
$cs = 'Server=<legacy-sql>;Database=FileUploadDB;Integrated Security=True;TrustServerCertificate=True'
$conn = New-Object System.Data.SqlClient.SqlConnection $cs
$cmd = $conn.CreateCommand()
$cmd.CommandText = 'SELECT mediaid, filename, filesize, filepath FROM dbo.MediaFiles ORDER BY mediaid'
$table = New-Object System.Data.DataTable
$conn.Open(); $table.Load($cmd.ExecuteReader()); $conn.Close()
$table | Select-Object mediaid, filename, filesize, filepath |
	Export-Csv MediaFiles.csv -NoTypeInformation -Encoding UTF8
"rows: $($table.Rows.Count)"
```

**Manifest format.** The file is RFC 4180 CSV with a header row containing `mediaid,filename,filesize,filepath`.
- Columns can be in any order, and headers are case-insensitive. Extra columns are ignored.
- Empty values and `NULL` count as missing.
- A UTF-8 BOM is fine.

## 2. Snapshot the files

Copy the legacy upload folder to the Docker host, for example to `E:\Trunk\legacy`, together with the manifest if you have one:

```powershell
robocopy \\<legacy-host>\<site>\UploadMediaFiles E:\Trunk\legacy\UploadMediaFiles /E /COPY:DAT /DCOPY:T /R:2 /W:5 /NP /LOG:E:\Trunk\legacy\robocopy.log
copy MediaFiles.csv E:\Trunk\legacy\
```

`/COPY:DAT` keeps file times, which are used as the fallback upload date.

## 3. Dry run (writes nothing)

The owner account must already exist in Trunk. On the Docker host, from the compose folder:

```powershell
docker compose run --rm -v E:/Trunk/legacy:/import:ro -v E:/Trunk/reports:/reports trunk import-legacy `
	--files /import/UploadMediaFiles --owner <owner-email> --dry-run --report /reports/import-dryrun.csv
```

Add `--manifest /import/MediaFiles.csv` if you exported one in step 1. Without it, each file in the folder is one row, re-runs skip files whose old link is already in Trunk, and `mediaid` stays empty. Switching between the two modes never creates duplicates.

The legacy snapshot is mounted read-only; reports go to `E:\Trunk\reports`.

The command prints a summary and, with `--report`, writes one CSV line per manifest row. Columns: `line, mediaid, legacy_name, display_name, outcome, bytes, detail`. It also writes `Unreferenced` lines for files on disk that no row points to; the old app never listed those, and they are not imported.

| Outcome | Meaning |
|---|---|
| `WouldImport` / `Imported` | OK. A `detail` value is a warning: a type that is not on the allow-list (imported as download-only), or a size mismatch. |
| `AlreadyImported` | This `mediaid` is already in Trunk (re-run); skipped |
| `Missing` | The row points to a file that is not in the folder |
| `Invalid` | No or duplicate `mediaid`, a path outside `~/UploadMediaFiles/`, a path with sub-folders or `..`, or a name too long to store |
| `Failed` | Copy or database error. The partial copy is removed and a re-run retries the row. |

**Exit codes.**
- `0`: every row is OK.
- `2`: finished, but some rows are `Missing`, `Invalid` or `Failed`.
- `1`: nothing was done (bad arguments, manifest or folder, or unknown owner).

**Options.** `--timezone <IANA id>` changes how name stamps are read (default `Pacific/Auckland`). `--owner` also accepts a user name.

Post the summary and the problem rows to `communication.md`, then wait for the owner's GO.

## 4. Import

Run the same command without `--dry-run`, with `--report /reports/import-<date>.csv`. The site can stay up during the import.

Then verify:
- The summary count equals the manifest row count minus the rows reported as problems.
- Spot-check about 5 files. Sign in as the owner, open `/UploadMediaFiles/<legacy name>`, and confirm the right file opens. Compare a SHA-256 hash with the source:
  - in Trunk: `Get-FileHash -Algorithm SHA256` on the downloaded file;
  - in the database: `docker compose exec db psql -U trunk -d trunk -c "SELECT \"Sha256\" FROM \"Files\" WHERE \"LegacyPath\" = '~/UploadMediaFiles/<legacy name>'"`.
- The owner's usage in **Admin → Users** matches the total imported bytes.

## 5. Cutover and decommission (D-013)

1. Freeze the legacy site (read-only), then repeat step 2 (and step 1 if you use a manifest) for a fresh snapshot.
2. Re-run the import. Only rows added since the last run are imported.
3. Point `fu.dawoodali.co.nz` at Trunk. Old links redirect to the matching Trunk pages.
4. Keep the legacy server stopped, but intact, for 14 days.
5. Take a final backup of the legacy server, then delete it with the owner's GO.

**Undo.** Delete the imported files in Trunk (as the owner, or delete and recreate the owner account) and re-run. Nothing on the legacy side is changed by the import.
