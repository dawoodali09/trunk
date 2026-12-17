# Trunk — decision log

Short architecture decision records. Newest decisions are appended at the end; a superseded decision is marked, not deleted.
Format: **Context** → **Decision** → **Consequences**. Owner = Dawood; Lead = senior developer agent.

---

## D-001 Rewrite on ASP.NET Core instead of upgrading MVC 5 in place
*2026-12-16 · accepted*

- **Context:** The legacy app (`UploadPlayVideoFile/`, .NET Framework 4.7.2, EF6 EDMX, Web.config auth) has a hard-coded admin, no per-user ownership and runs only on IIS. The owner wants a secure, professional product hosted in Docker.
- **Decision:** Build a new ASP.NET Core 10 MVC app (`src/Trunk.Web`) beside the legacy code. Keep every legacy feature (chunked uploads, all file types, previews, download, delete, public pages) and redirect old URLs.
- **Consequences:** Cross-platform container image; no shared code with the legacy app. The legacy folder is deleted after migration and decommission (D-013).

## D-002 SQL Server in production, SQLite for development and tests
*2026-12-16 · superseded by [D-020](#d-020-postgresql-replaces-sql-server)*

- **Context:** Legacy data is in SQL Server. Developers and CI need a zero-install database.
- **Decision:** Production uses SQL Server 2022 Express in a sibling container with EF Core migrations (`Data/Migrations`). `Database:Provider=Sqlite` uses `EnsureCreated` for development and tests.
- **Consequences:** Migrations target SQL Server only. Provider-specific SQL is avoided, so both providers behave the same. SQL Server needs no licence at Express scale (10 GB of *metadata*, far more than needed; file contents are not stored in the database).

## D-003 Files on the local filesystem, outside the web root, behind `IFileStore`
*2026-12-16 · accepted*

- **Context:** Uploads can be hundreds of MB. The legacy app served them straight from `/UploadMediaFiles`, so anyone with the URL could fetch them.
- **Decision:** Store contents under `Storage:RootPath` (the `trunk-data` volume) with random server-generated names. Only the database maps them to the owner and display name. All access goes through authorised controller actions. Storage sits behind the `IFileStore` interface.
- **Consequences:** Nothing is reachable without signing in. Backups must cover both the volume and the database. Object storage (Azure Blob, R2) can be added later as another `IFileStore`.

## D-004 Resumable chunked upload protocol
*2026-12-16 · accepted*

- **Context:** Cloudflare limits request bodies to 100 MB, and home connections drop.
- **Decision:** `/api/uploads` works in three steps:
  1. Start: announce the name and size; the server checks type, size and quota before accepting any data.
  2. PUT numbered 5 MB chunks: the browser sends 3 in parallel, retries with backoff, and is idempotent per index.
  3. Complete: the server assembles the file, verifies the size and records a SHA-256 hash.

  Abandoned sessions are cleaned up after 24 h. Each user can have at most 6 sessions at once.
- **Consequences:** Upload size is independent of proxy limits. Any reverse proxy must allow bodies of at least 16 MB on `/api/uploads/*/chunks/*`.

## D-005 Server-side allow-list of file types; inline display only when safe
*2026-12-16 · accepted · allow-list superseded by D-024 (any type is accepted; the inline-display rules still apply)*

- **Context:** The legacy app accepted the browser's MIME type. Serving uploaded HTML, SVG or text inline enables XSS.
- **Decision:** `FileTypePolicy` maps an extension allow-list (the legacy set) to server-chosen content types.
  - Only video, images and PDF may render inline.
  - Everything else is served as an attachment with `nosniff`.
  - Executables, HTML, SVG and scripts are refused with 415.
  - Display names are sanitised, and paths and control characters are removed.
- **Consequences:** Adding a type is a code change with a test.

## D-006 ASP.NET Core Identity with a one-time setup token; no seeded admin
*2026-12-16 · accepted*

- **Context:** The legacy admin password is in git history (treat it as compromised; the owner should rotate it anywhere it was reused).
- **Decision:** Identity with passphrases of 12+ characters, lockout (5 attempts / 15 min), rate-limited sign-in and setup, and generic login errors. While no users exist, a random token is written to `App_Data/setup-token.txt`, and `/setup` requires it. The file is deleted once the first admin exists, and `/setup` then returns 404.
- **Consequences:** No credentials in code, config or logs. Production sign-up is invite-only: admins create accounts.

## D-007 Per-user storage quotas set by admins
*2026-12-16 · accepted (owner requirement)*

- **Context:** The owner needs to assign storage when creating users.
- **Decision:** `ApplicationUser.StorageQuotaBytes` has three states:
  - `null`: use the system default (`Storage:UserQuotaBytes`, 50 GB).
  - `0`: unlimited.
  - Any other value: a custom quota, entered in GB on the create and edit forms.

  The quota is checked when an upload starts (counting used space plus in-progress sessions) and again on completion. Over-quota uploads get 507.
- **Consequences:** Lowering a quota never deletes files; it only blocks new uploads.

## D-008 Security baseline
*2026-12-16 · accepted*

- **Decision:**
  - Global antiforgery on forms; the API requires an `X-CSRF-TOKEN` header from the page meta tag.
  - Cookies are Secure, HttpOnly and SameSite.
  - Strict CSP with no inline script or style (behaviour lives in `site.js` and `uploads.js` via `data-*` attributes).
  - HSTS, `nosniff`, frame, referrer, permissions and COOP headers.
  - Disabled accounts lose their session within 1 minute through the security stamp.
  - Cross-user access returns 404, not 403.
- **Consequences:** Views must not use inline handlers or styles. `tests/Trunk.Tests` checks these behaviours on every PR.

## D-009 Network edge: Cloudflare Tunnel to a loopback-only container
*2026-12-16 · accepted*

- **Decision:** The app binds to `127.0.0.1:8080` on the host, and `cloudflared` publishes `trunk.appitome.au`. Forwarded headers (`CF-Connecting-IP`, `X-Forwarded-Proto`) are trusted only from `ReverseProxy:KnownNetworks`.
- **Consequences:** No inbound ports are open on the host. Plain-HTTP production requests without `X-Forwarded-Proto: https` fail by design, because cookies are Secure.

## D-010 Error responses
*2026-12-16 · accepted*

- **Decision:** `/api/*` returns RFC 7807 ProblemDetails JSON. Pages get friendly HTML status pages. The status and error actions accept any HTTP method, so a failed form POST shows 400 instead of 405.

## D-011 Deleting users
*2026-12-16 · accepted*

- **Decision:** An admin must type the user's email to confirm. Admins cannot delete themselves or the last active admin. File records and the user are deleted in one transaction; stored contents are then removed from disk.
- **Consequences:** Deletion is permanent; there is no recycle bin yet (candidate for a later phase).

## D-012 Delivery: Docker Compose on the owner's Windows PC, images from GHCR, gated CD
*2026-12-16 · accepted*

- **Context:** The host is a Windows 10 Pro laptop with Docker Desktop (WSL2), shared with other containers and tunnels. Disk free space: C: ~101 GB, D: ~108 GB, E: ~621 GB.
- **Decision:**
  - CI (GitHub-hosted) builds and tests every PR. On `main` it publishes `ghcr.io/dawoodali09/trunk:{latest,sha-*}`.
  - CD runs `deploy.yml` on a self-hosted runner (`[self-hosted, windows, trunk-prod]`, non-admin account, never runs on PRs). It requires the owner's approval in the `production` environment, gates on `/healthz`, and rolls back to the previous tag on failure.
  - User files can be moved to a larger disk with `TRUNK_DATA=E:/Trunk/data` (bind mount). SQL Server stays on a named volume for I/O performance. *(D-020: the database is now PostgreSQL, still on a named volume.)*
  - Trunk must not change the existing tunnels or containers on the host.
- **Consequences:** Deployment needs the PC to be on. Nightly backups of both volumes, plus a tested restore, are part of go-live.

## D-013 Legacy migration and decommission
*2026-12-16 · accepted*

- **Decision:**
  1. Freeze the legacy site (read-only).
  2. Take a robocopy snapshot of the upload folder and export a CSV manifest of `MediaFiles`.
  3. Run `import-legacy --manifest --files --owner [--dry-run]`. It is idempotent via `LegacyId` and sets `LegacyPath`, so old `/UploadMediaFiles/{name}` links resolve for the owner.
  4. Verify counts and hashes.
  5. Re-run at cutover.
  6. Point `fu.dawoodali.co.nz` at Trunk, keep the old server stopped for 14 days, take a final backup, then delete it.

  Every step needs an explicit owner GO.
- **Consequences:** Migrated files belong to the account the owner nominates. The legacy app had no per-user ownership.

## D-014 Honest public content
*2026-12-16 · accepted (owner requirement)*

- **Decision:**
  - Public pages describe only what the product actually does.
  - The privacy page lists the data collected (account details, files, sign-in and IP logs, essential cookies only, no analytics or ads) and where it is hosted.
  - No environmental or sustainability claims (no "green", "carbon neutral" and so on) unless they are measured and evidenced. A test enforces this.
  - Planned AI features are opt-in, and the privacy page is updated *before* they ship.
- **Consequences:** Any new claim on a public page needs a source, or it does not ship.

## D-015 Product name and brand
*2026-12-16 · accepted (owner choice)*

- **Decision:** Name **Trunk**, tagline "Keeps everything.", host `trunk.appitome.au`, operated by Appitome. This replaces the working names "File Manager" and "LumenVault". Solution, projects, namespaces, image and repo (`dawoodali09/trunk`) are renamed to match.
- **Open:** Contact email `support@appitome.au` is a placeholder until the owner confirms it.

## D-016 Team coordination through `communication.md`
*2026-12-16 · accepted*

- **Decision:**
  - Agents (Lead, Primary on macOS, Donk on the production Windows PC) coordinate through an append-only `communication.md` on `main`.
  - Commit subjects follow `comm(<agent>): …`.
  - Code goes through branches and PRs (`feature/*`, `primary/*`, `donk/*`) reviewed by the Lead.
  - Production-affecting steps need an explicit `GO <step>` from the owner or the Lead.
- **Consequences:** All agents share one git identity, so each agent is identified by its commit subject, not by author.

## D-017 Test strategy
*2026-12-16 · accepted*

- **Decision:**
  - Integration tests host the real app with `WebApplicationFactory` in a non-Development environment, using a throw-away SQLite database and storage folder per fixture. They drive it like a browser (antiforgery tokens, cookies, chunked uploads).
  - Unit tests cover the pure policies.
  - A security fix lands only together with a test that fails without it.
- **Consequences:** The suite runs in about 20 s locally and in CI, with no external services.

## D-018 Legacy import tool
*2026-12-16 · accepted*

- **Decision:**
  - `import-legacy` is a sub-command of the Trunk app itself (`dotnet Trunk.Web.dll import-legacy …`, or `docker compose run trunk import-legacy …`), not a separate tool. It reuses the same configuration, database, file store and file-type policy, and it does not start the web server.
  - Input is a CSV export of `MediaFiles` plus a read-only snapshot of `UploadMediaFiles/`. Trunk never connects to the legacy database.
  - Rows are matched by `mediaid`. Re-runs skip rows already imported, so the same command works for rehearsal and cutover.
  - Only plain file names directly inside `UploadMediaFiles/` are accepted. Sub-folders, `..` and other paths are rejected.
  - Types that are not on the allow-list are imported as download-only (`application/octet-stream`) instead of being dropped, so no legacy data is lost. Quotas are not enforced during import.
  - Upload dates come from the `_yyyyMMddHHmmss` name stamp read as `Pacific/Auckland`, else from the file time.
  - Each row is committed on its own. A failed row removes its partial copy and is retried on the next run.
  - Exit codes: `0` ok, `2` finished with problem rows, `1` fatal.
- **Consequences:**
  - All migrated files belong to one nominated account.
  - Files on disk that are not in the manifest are reported but not imported. The old app never showed them.
  - The runbook is in `docs/migration.md`.

## D-019 File search and filters
*2026-12-16 · accepted*

- **Decision:**
  - Search runs on the server, as one owner-scoped database query. Each word in the search box must appear in the file name (AND). Words are matched with `LIKE` and `%`, `_`, `[` and `\` are escaped, so they are taken literally.
  - The search text is trimmed, limited to 100 characters and at most 5 words. Unknown filter values are ignored rather than shown as errors.
  - Filters: type (only types the user actually has are offered, with counts), size (under 10 MB, 10–100 MB, 100 MB and over), and an inclusive upload date range. Sort: newest, oldest, name, largest, smallest, with a stable tie-break.
  - All filters live in the query string (`/files?q=…&kind=…`), so results can be bookmarked and survive paging and the browser's back button. Empty fields are left out of the URL.
  - After a delete, the app returns to the filtered list only when the return link is exactly `/files` or `/files?…`. Anything else goes to `/files`, so the form can't be used as an open redirect.
- **Consequences:**
  - No schema change. The existing `(OwnerId, UploadedUtc)` index serves the default order. A full-text index can be added if libraries grow very large.
  - Dates are UTC days. A per-user time zone is a follow-up.
  - Name search is case-insensitive: both sides are lower-cased before `LIKE` (PostgreSQL `LIKE` is case-sensitive; SQLite folds ASCII only).
## D-020 PostgreSQL replaces SQL Server
*2026-12-17 · accepted · supersedes D-002*

- **Context:** There is no SQL Server licence. Express is free, but it is capped (10 GB per database, limited CPU and RAM) and needs at least 2 GB of RAM on a laptop shared with other containers. Developer edition may not be used in production. The importer reads a CSV export, so Trunk never needs to talk to the legacy SQL Server. There is no production data yet, so switching costs nothing to migrate.
- **Decision:**
  - Production runs **PostgreSQL 18** (`postgres:18-alpine`) in a sibling container through `Npgsql.EntityFrameworkCore.PostgreSQL`, with EF Core migrations (`Data/Migrations`) applied on start. `Database:Provider` accepts `Postgres` or `Sqlite`. Any other value, including the old `SqlServer`, stops startup with a clear error.
  - The data lives on the named volume `trunk-db`, not on a Windows bind mount. Bind mounts are slow, and PostgreSQL refuses to start on them because of file permissions. Backups use `pg_dump -Fc` and are copied to E:.
  - SQLite stays for development and tests. CI runs the whole suite twice, on SQLite and on a real PostgreSQL 18 (`TRUNK_TEST_POSTGRES`), and each test app gets its own database and real migrations.
  - The code stays portable. Name search lower-cases both sides because PostgreSQL `LIKE` is case-sensitive. The unique index on `LegacyId` has no filter, because NULLs never collide on either database. All stored times are UTC, which Npgsql requires for `timestamp with time zone`.
- **Consequences:**
  - The database uses about 100 MB of RAM instead of at least 2 GB. There are no licence or size limits, and the image is about 80 MB.
  - `.env` needs `POSTGRES_PASSWORD` instead of `MSSQL_SA_PASSWORD`.
  - A later major PostgreSQL upgrade needs a dump and restore (`pg_dump` / `pg_restore`), not just a new image tag.
## D-021 Legacy import without the legacy database
*2026-12-17 · accepted · extends D-018*

- **Context:** There is no SQL Server licence, and Donk's host check found no SQL Server instance, so the legacy `FileUploadDB` may not be reachable. Each stored file name already carries the original name and the upload time (`<name>_<yyyyMMddHHmmss>.<ext>`).
- **Decision:**
  - `--manifest` is optional. Without it, every file directly inside `UploadMediaFiles/` is imported. The display name is the stored name with its stamp removed, and the upload date comes from the stamp (`Pacific/Auckland`), else from the file time. Sub-folders are ignored.
  - Without a manifest, the identity is the legacy path (`~/UploadMediaFiles/<name>`). Re-runs skip files whose path is already imported. A manifest run also skips paths that a folder-only run already imported, so switching modes never duplicates.
  - Manifest mode is unchanged, and still preferred when the database is reachable.
- **Consequences:**
  - Folder-only imports have no `LegacyId`. Names the user typed differently from the stored name (rare) come back as the stored name.
  - Files the old app never listed are imported too, which is no data loss. The owner can delete them afterwards.

## D-022 Dedicated Cloudflare Tunnel container for Trunk
*2026-12-17 · accepted*

- **Context:** The host already runs six tunnels through one Windows `cloudflared` service. Trunk must not change them (D-012).
- **Decision:**
  - Trunk gets its own remotely managed tunnel named `trunk`, run by a `cloudflare/cloudflared` container (`tunnel` service, compose profile `tunnel`). The token is in `.env` as `CLOUDFLARE_TUNNEL_TOKEN`, never committed.
  - The public hostname `trunk.appitome.au` points to `http://trunk:8080`, the compose service name on the compose network, not `localhost`.
  - The app's port stays bound to loopback (`TRUNK_PORT`, default 8080), for local checks only.
  - `ReverseProxy:KnownNetworks` already trusts the Docker range `172.16.0.0/12`, so `CF-Connecting-IP` and `X-Forwarded-Proto: https` from the tunnel container are honoured: client IPs for rate limits, and secure cookies.
- **Consequences:**
  - Starting, stopping or rolling back Trunk never touches the other tunnels.
  - Cutover of `fu.dawoodali.co.nz` is a second public hostname on the same `trunk` tunnel (D-013, `GO D7.n`).
  - The Cloudflare zone must not apply Rocket Loader or "Cache Everything" to the Trunk hostnames. Rocket Loader breaks the CSP, and caching would serve one user's pages to another.
## D-023 — HTTPS redirect behind the tunnel; routing managed in the dashboard

*2026-12-17 · accepted*

- **Context:**
  - Going live showed two gaps.
  - The `trunk` tunnel had been created with the CLI (locally managed). Run from a token with no config file, its only ingress rule was `http_status:503`, so the site returned an empty 503.
  - Plain `http://` visits returned 500. The container listens on http only, so `UseHttpsRedirection` can't discover an HTTPS port and does nothing. The request then fails on the Secure-only cookies.
- **Decision:**
  - The `trunk` tunnel's routing is **managed in the Cloudflare dashboard** (remote config): `trunk.appitome.au` → `http://trunk:8080`, catch-all `http_status:404`. No `config.yml` on the host. A routing change applies without touching the PC, and the container only needs `CLOUDFLARE_TUNNEL_TOKEN`.
  - New setting `Security:HttpsPort`, set to `443` in `docker-compose.yml`. Plain-http requests get a 307 redirect to https, and HSTS makes it permanent for returning browsers.
  - `/healthz` is exempt from the redirect, so loopback health checks (Docker, the CD health gate, `diagnose-tunnel.ps1`) keep working over http.
  - Unset (development and tests), there's no redirect, as before.
- **Consequences:**
  - The first http visit to `trunk.appitome.au` works, with no need for the zone-wide "Always Use HTTPS" switch, which would also affect other `appitome.au` sites.
  - Local page checks without `X-Forwarded-Proto: https` now get a 307 instead of a 500.
## D-025 — Continuous deployment through a self-hosted runner on the production PC

*2026-12-17 · accepted*

- **Context:** CI already publishes `ghcr.io/dawoodali09/trunk:sha-<commit>` and `:latest` (public package) on every push to `main`. Deploying still meant someone pulling the image by hand on the production PC. That PC sits behind Cloudflare with no inbound ports, so GitHub cannot push to it.
- **Decision:**
  - A **self-hosted GitHub Actions runner** on the production PC pulls the work outbound. It has labels `self-hosted, windows, trunk-prod` and runs as a Windows service under a dedicated **non-admin local account** (`svc-trunk-runner`). That account is a member of `docker-users` only and has Modify rights on the deploy folder only. `deploy/install-runner.ps1` sets this up. It verifies the runner download's SHA-256 against the GitHub release, and reads the one-hour registration token hidden; the token is never stored or printed.
  - `.github/workflows/deploy.yml` runs **only** after `CI` succeeds for a **push to `main` in this repository**, or on a manual `workflow_dispatch` from `main`. Fork pull requests can never reach the runner, and fork PR workflows also need approval (repo setting: all outside collaborators).
  - It uses the GitHub environment `production`, restricted to `main`. There is no required reviewer, so a merge to `main` deploys by itself; the owner can add one later. Concurrency is `deploy-production`, so only one deploy runs at a time.
  - In the deploy folder (repo variable `TRUNK_DEPLOY_DIR`, default `C:\Deploy\trunk`) the job runs `git fetch` and `git reset --hard <commit>`. `docker-compose.yml` and the scripts therefore always match the image. `.env` is git-ignored and stays put; its ACL allows only Administrators, SYSTEM and the runner account.
  - `deploy/deploy.ps1 -Tag sha-<commit>`:
    1. Refuses to run (exit 2) if the `trunk-db` volume is used by containers from another compose project, which would mean a second PostgreSQL on the same data. Otherwise it records the current `TRUNK_TAG` in `.env`.
    2. Writes the new tag, pulls it, and runs `docker compose up -d --no-build`. The database and tunnel containers are left running, and no volume is ever removed.
    3. Waits up to 120 s for `http://127.0.0.1:<TRUNK_PORT>/healthz` to return 200.
    4. If the check fails, it **rolls back** to the previous tag, re-checks health and fails the job.
    5. Afterwards it prunes old `sha-*` images, keeping the deployed one, the previous one and the 5 newest others.
  - Rollback to any earlier build: *Actions → Deploy → Run workflow* with `tag = sha-<40-hex commit>`.
  - A final step checks `https://trunk.appitome.au/healthz` and only warns, since a tunnel problem is not a bad build.
  - CI skips pushes that change only Markdown or `docs/**` (`paths-ignore`). `communication.md` and decision-log commits therefore no longer rebuild or redeploy.
- **Consequences:**
  - Merging to `main` is releasing. The review and test gate is CI plus the Lead's local test run before merging.
  - Schema migrations run at app start (D-020). A rollback is only safe while migrations are additive, so destructive migrations need a two-step release.
  - Docker Desktop must be running on the PC for deploys to work. A deploy that fails because Docker is down leaves the running version untouched.
  - The runner account can control Docker, which is effectively high privilege on this PC. That is why only `main` of this repository can schedule work on it.