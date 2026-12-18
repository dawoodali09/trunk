# Trunk

**Keeps everything.** A private, self-hosted file vault for videos, photos, documents and archives — with large resumable uploads, per-user storage quotas and an admin console. Public site: `trunk.appitome.au`.

Trunk replaces the legacy ASP.NET MVC 5 "File Manager" in [`UploadPlayVideoFile/`](UploadPlayVideoFile/) (see [Legacy app](#legacy-app)). Design decisions are recorded in [`docs/decisions.md`](docs/decisions.md); project context is in `KT.md` and team coordination in `communication.md` on `main`.

## Features

- **Large uploads that survive Cloudflare** — files are sent in 5 MB chunks (2 files and 3 chunks in parallel, automatic retry with backoff), up to 500 MB per file by default.
- **Private by default** — every file belongs to one account; other users (including by guessing IDs) get 404.
- **Preview and stream** — in-browser video/image playback with HTTP range requests; PDFs open in a tab; everything else downloads.
- **Search and filters** — find files by name (every word must match), filter by type, size and upload date, and sort by date, name or size. Filters survive paging and deleting, and the URL can be bookmarked.
- **Storage quotas** — admins choose *system default*, *unlimited* or a *custom GB* quota per user when creating or editing them; uploads over quota are refused before any data is sent.
- **Admin console** — create, search, edit, disable, unlock, reset password and delete users (deleting requires typing the user's email and removes their files).
- **Mobile-friendly** UI and honest public pages: features, guide, about, contact, terms and privacy.
- **Any file type, any size** (D-024). Video (MP4, WebM, MOV, AVI, WMV, MKV, FLV), images (JPG, PNG, GIF, BMP, WebP), documents (PDF, Office, OpenDocument, TXT, CSV, MD, RTF) and archives (ZIP, RAR, 7Z, TAR, GZ) get badges and, where safe, previews. Everything else is stored as-is and always downloaded, never rendered. MIME types are decided by the server, never the browser. Your storage quota is the only size limit.

### Security

- ASP.NET Core Identity: 12+ character passphrases, lockout after 5 failures (15 min), rate-limited sign-in and setup, generic login errors.
- No default or hard-coded admin: the first administrator is created at `/setup` with a one-time token written to `App_Data/setup-token.txt` on the server (deleted once used; `/setup` then returns 404).
- Antiforgery on every form and API call (`X-CSRF-TOKEN` header), Secure/HttpOnly/SameSite cookies, strict CSP with no inline script or style, HSTS, `nosniff`, frame and referrer policies.
- Disabled users lose their session within a minute (security-stamp validation).
- Uploads stored outside the web root under random names; client file names are sanitised and only used for display/download.

## Tech stack

ASP.NET Core 10 MVC · EF Core 10 · ASP.NET Core Identity · PostgreSQL 18 (production) / SQLite (development and tests) · vanilla JS + CSS (no framework) · xUnit + `WebApplicationFactory` · Docker Compose · GitHub Actions + GHCR · Cloudflare Tunnel.

## Repository layout

```
src/Trunk.Web/            The application
  Controllers/            Pages (Home, Account, Files, Setup, admin Users, legacy redirects) and /api/uploads
  Services/               Upload sessions, file library, file store, quotas, file-type policy, setup, user admin
  Data/                   DbContext, initializer, PostgreSQL migrations
  LegacyImport/           import-legacy command (legacy MediaFiles + UploadMediaFiles -> Trunk)
  Views/, wwwroot/        Razor views, site.css, site.js, uploads.js, brand assets
tests/Trunk.Tests/        Integration tests (in-memory host, temp SQLite) and unit tests
docs/decisions.md         Architecture decision log
docs/migration.md         Legacy data migration runbook
Dockerfile, docker-compose.yml, .env.example
.github/workflows/ci.yml  Build, test, publish image to GHCR on main
UploadPlayVideoFile/      Legacy MVC 5 app (to be retired after migration)
```

## Run locally

Requires the .NET 10 SDK (any newer SDK works; `global.json` rolls forward).

```powershell
dotnet run --project src/Trunk.Web          # Development: SQLite at src/Trunk.Web/App_Data/trunk-dev.db
```

On first start the console prints the path of the setup token. Open `/setup`, paste the token and create the administrator. Everything the app writes lives in `src/Trunk.Web/App_Data/` (git-ignored).

To run against PostgreSQL instead, set `ConnectionStrings__Default=Host=localhost;Database=trunk;Username=trunk;Password=...` and use `--environment Production` with `Security__RequireSecureCookies=false` for plain HTTP; migrations are applied on start. Production cookies are Secure-only and expect `X-Forwarded-Proto: https` from the proxy.

## Tests

```powershell
dotnet test Trunk.sln
dotnet test Trunk.sln --collect "XPlat Code Coverage"
$env:TRUNK_TEST_POSTGRES = "Host=localhost;Port=5432;Username=postgres;Password=..."; dotnet test Trunk.sln   # same suite on PostgreSQL
```

196 tests cover first-run setup, sign-in, lockout, rate limiting, disabled users, CSRF on forms and the API, chunked upload round trips and range requests, type/size/quota limits, cross-user isolation, admin quotas, reset/unlock/delete, file search, filters and sorting (including wildcard characters and safe return links), legacy redirects, the legacy importer (CSV parsing, folder-only mode, dry run, idempotent re-runs, path traversal, bad rows), security headers and public-page wording. CI runs them on every pull request, once on SQLite and once on PostgreSQL 18 (each test app gets its own throw-away database and real migrations).

## Configuration

Settings live in `appsettings.json` and can be overridden with environment variables (`Section__Key`).

| Setting | Default | Meaning |
|---|---|---|
| `ConnectionStrings:Default` | `Host=localhost;Database=trunk;Username=trunk` | Database connection |
| `Database:Provider` | `Postgres` | `Postgres` (migrations) or `Sqlite` (created on start; development and tests only) |
| `Storage:RootPath` / `TempPath` | `App_Data/files`, `App_Data/uploads-tmp` | Stored files and in-progress chunks |
| `Storage:MaxFileSizeBytes` | 0 (no limit) | Optional per-file limit; the user's storage quota always applies |
| `Storage:ChunkSizeBytes` | 5242880 (5 MB) | Chunk size (≤ 16 MB; keep under Cloudflare's 100 MB body limit) |
| `Storage:UserQuotaBytes` | 53687091200 (50 GB) | System default quota; `0` = unlimited |
| `Storage:MaxConcurrentSessionsPerUser` | 6 | Parallel upload sessions per user |
| `Setup:TokenPath` | `App_Data/setup-token.txt` | One-time setup token location |
| `Security:RequireSecureCookies` | `true` | Secure-only cookies |
| `Security:HttpsPort` | — (compose: `443`) | Redirect plain-http requests to https on this port; `/healthz` is exempt (D-023) |
| `Security:AuthRequestsPerMinute` | 10 | Sign-in/setup attempts per IP per minute |
| `ReverseProxy:ForwardedForHeader`, `ReverseProxy:KnownNetworks` | — | Trusted proxy (e.g. `CF-Connecting-IP`) |
| `Brand:*` | Trunk / Appitome | Name, tagline, host, contact details shown on public pages |

## Deploy (Docker)

Step-by-step manual for the production PC (install, update, rollback, backups and restore, troubleshooting): **[`docs/deployment.md`](docs/deployment.md)**. Quick start:

```powershell
copy .env.example .env      # set POSTGRES_PASSWORD; optionally TRUNK_DATA=E:/Trunk/data
docker compose up -d        # app on 127.0.0.1:8080, PostgreSQL 18 in a sibling container
docker compose exec trunk cat /app/App_Data/setup-token.txt
```

The app only listens on loopback (`TRUNK_PORT`, default 8080). Publish it with the dedicated tunnel container: create a tunnel named `trunk` in Cloudflare Zero Trust, put its token in `.env` as `CLOUDFLARE_TUNNEL_TOKEN`, add the public hostname `trunk.appitome.au → http://trunk:8080` in the tunnel's dashboard settings (routing is managed in Cloudflare, not in a local `config.yml`, D-023), then run `docker compose --profile tunnel up -d` (D-022). If the site shows Cloudflare **error 1033** (HTTP 530), no connector is online for the tunnel. Run the read-only check `powershell -ExecutionPolicy Bypass -File .\deploy\diagnose-tunnel.ps1` from the deploy folder: it reports a missing or wrong token, a missing `COMPOSE_PROFILES=tunnel`, or a stopped container, without printing secrets. Data lives in the `trunk-data` (files, keys, setup token) and `trunk-db` (PostgreSQL) volumes — back up both. Database backup: `docker compose exec -T db pg_dump -U trunk -Fc -f /tmp/trunk.dump trunk` then `docker compose cp db:/tmp/trunk.dump <backup folder>`. Production deployment, backups and the legacy data migration are run by the operations agent per `communication.md`.

### Continuous deployment (D-025)

Every push to `main` that passes CI is deployed automatically by a self-hosted runner on the production PC:

1. **One-time setup on the PC** (elevated PowerShell): first make sure the deploy folder (default `C:\Deploy\trunk`; set the repo variable `TRUNK_DEPLOY_DIR` for another path) is the folder the stack already runs from, and that it contains the working `.env`. Then run `powershell -ExecutionPolicy Bypass -File .\deploy\install-runner.ps1 -DeployDir <folder>` and paste the registration token from *Settings → Actions → Runners → New self-hosted runner* when asked; the input is hidden. The deploy refuses to run if `trunk-db` is in use by a stack from another folder, because that would start a second PostgreSQL on the same data. Local edits to tracked files in the deploy folder are overwritten on every deploy, so keep settings in `.env`.
2. **Each deploy** (`.github/workflows/deploy.yml`): sync the deploy folder to the commit, then `deploy\deploy.ps1 -Tag sha-<commit>`. This pulls the image, recreates only containers whose configuration changed (normally just the app; the database keeps running), waits for `/healthz` and rolls back automatically if it fails.
3. **Manual deploy or rollback:** *Actions → Deploy → Run workflow*, optionally with `tag = sha-<40-hex commit>`. On the PC itself: `powershell -ExecutionPolicy Bypass -File .\deploy\deploy.ps1 -Tag sha-<commit>`.

Docs-only pushes (`*.md`, `docs/**`) skip CI and therefore don't deploy.

## Legacy app

`UploadPlayVideoFile/` is the original ASP.NET MVC 5 / .NET Framework 4.7.2 app (`fu.dawoodali.co.nz`). It is kept only until its files and records are imported into Trunk with the `import-legacy` command; see [`docs/migration.md`](docs/migration.md). Old URLs (`/media-files`, `/Home/*`, `/about-us`, `/contact-us`, `/UploadMediaFiles/{name}`) redirect to their Trunk equivalents. Do not deploy it: it contains known security issues listed in `KT.md`, and any credentials in its history must be treated as compromised and rotated.

## Licence

No licence has been chosen yet; all rights reserved by the owner until one is added.
