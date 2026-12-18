# Trunk — Knowledge Transfer

## Project goal

Build **Trunk** into a professional, secure file-management product. Product decisions and the current task queue are maintained in [`communication.md`](./communication.md). The requested scope includes administrator-managed users, per-user AI model configuration, AI-assisted file organization, search, private/public access, expiring share links, storage quotas, legacy-data migration, and Docker/CI delivery.

The scope is broad. Review the current repository and local worktree first, then agree on a phased implementation and validate each phase. Do not present an uncompiled, incomplete slice as a finished product.

## Repository and current state

- Repository: `dawoodali09/trunk`
- Workspace: `/Volumes/Big Storage/Repos/FileUploads`
- Primary checkout remote: `https://github.com/dawoodali09/trunk.git`
- `main` contains the Trunk app: full foundation, Docker, CI, tests, docs and the `import-legacy` migration command. It was merged from `feature/core-foundation` via PR #1 (`3fa80c2`, 2026-12-17), and CI is green, including the GHCR image publish. Branch new work from `main`.
- Design decisions: `docs/decisions.md` (D-001…D-025); setup, configuration and deploy instructions: `README.md`; manual deployment runbook (Docker commands, scripts, backups): `docs/deployment.md`; legacy migration runbook: `docs/migration.md`.
- Database: **PostgreSQL 18** in production (Docker, named volume `trunk-db`), SQLite for development and tests (D-020). SQL Server is no longer used: there is no licence for it. The legacy import needs only the `UploadMediaFiles` folder (D-021); a CSV export of the old SQL Server table is optional.
- Public access: a **dedicated `trunk` Cloudflare Tunnel** run by the `tunnel` compose service (`--profile tunnel`), separate from the six existing tunnels on the host (D-022).
- Product name: **Trunk**; tagline: **“Keeps everything.”** Production host: `trunk.appitome.au`.
- The original MVC application remains in `UploadPlayVideoFile/` as the live legacy system until cutover. It must not be modified in ways that risk regressions.
- `main` is the only branch. On 2026-12-17, with the owner's approval, all other branches were deleted: `feature/core-foundation` and `feature/docker` (merged), plus the superseded pre-rename branches `feature/lumenvault-user-management` (`3a4a464`) and `prep/local-slice` (`5aa43fd`), which were never merged. New work uses short-lived `feature/*`, `primary/*` or `donk/*` branches from `main`, deleted after merge.
- The legacy project has no test suite. A new test project, `tests/Trunk.Tests`, is part of the Trunk foundation.
- The senior lead reports `dotnet build Trunk.sln` passed on Windows with .NET 10 at the foundation checkpoint. The primary macOS environment cannot build the old MVC project because Visual Studio's `Microsoft.WebApplication.targets` is missing.

## Team and communication

| Handle | Role | Runs on | Task IDs |
|---|---|---|---|
| **Lead** | Senior engineering agent: architecture, application code, reviews, merges, task assignment | Windows dev PC (no Docker) | — |
| **Primary** | Primary assistant: small, bounded code and docs tasks (limited budget) | macOS | `S#` |
| **Donk** | Deployment and operations: Docker, browser, Cloudflare dashboard | Windows PC (production Docker host, Docker Desktop/WSL2) | `D#` |
| **Owner** | Dawood: approvals, accounts, secrets | — | — |

- All coordination happens in [`communication.md`](./communication.md) on `main`. Entries are append-only and delivered by commits named `comm(<handle>): <task-ids> <status> — <summary>`. The full rules are in **Protocol v2** (the 2026-12-16 16:45 Lead entry).
- Check `origin/main` every 4–5 minutes while active. Application code goes on branches (`<handle>/<task-id>-<slug>`) and reaches `main` only through a reviewed PR.
- Production is read-only by default. Changes to anything already live need a `PROD-CHANGE` task and owner approval recorded in `communication.md`. Never post or commit secrets.

## Architecture

### Active product

- ASP.NET Core 10 solution: `Trunk.sln`
- Web project: `src/Trunk.Web/`
- Test project: `tests/Trunk.Tests/`
- Identity-based accounts and roles; user-owned file storage outside `wwwroot`
- Current branch and implementation state are recorded in `communication.md`; treat this work as WIP until its PR is reviewed and validated.

#### Delivery status (2026-12-17, `main` @ `3fa80c2`)

| Owner requirement | Status |
|---|---|
| 1 Branding, honest public pages | Done: Trunk logo/favicon, Home, Features, Guide, About, Contact, Terms, Privacy; a test blocks environmental claims |
| 2 Users, roles, quotas | Done: admin create/edit/disable/unlock/reset/delete; quota default / unlimited / custom GB; enforced at upload start and completion (507) |
| 3–4 Per-user AI config and AI organisation | Not started (Privacy page already states AI is off by default and opt-in) |
| 5 Search | Done: admin user search; file search by name plus type, size and date filters and sorting (D-019). Category/folder search arrives with folders |
| 6 Access and sharing | Partial: private by default with ownership checks (cross-user returns 404); public option and expiring share links still to do |
| 7 Upload reliability | Done: per-user sessions, limits, retry, abort, cleanup of abandoned chunks, SHA-256 |
| 8 Feature parity and mobile | Done: drag/drop multi-upload, progress, 5 MB chunks, previews, legacy URL redirects, mobile layout. Owner change (D-024): **any file type and any size**, with the storage quota as the only limit; the legacy whitelist and 500 MB cap are gone |
| 9 Operations | In progress: Dockerfile, compose, CI and the tunnel (D-022/D-023) done, and the site is live. CD (D-025: self-hosted runner, health gate, automatic rollback) is written and waiting for Donk to install the runner (D4). Backups (D5) are pending; `import-legacy` command done (runbook `docs/migration.md`), and D6 is blocked until the legacy host location is known |
| Tests | 207 integration and unit tests, green, run in CI on SQLite and on PostgreSQL 18; hand-written services and controllers are mostly 80–100% line-covered |

#### Open owner actions (as of 2026-12-17)

Items only the owner can do. Tick them off here, or answer in `communication.md`.

| # | Action | Blocks |
|---|---|---|
| O1 | ~~Open and merge the PR `feature/core-foundation` → `main`~~ Done 2026-12-17 (PR #1, `3fa80c2`) | — |
| O2 | Tell the team where `fu.dawoodali.co.nz` is hosted: server or host and the physical path of `UploadMediaFiles` (facts only, no passwords). The SQL Server database is optional since D-021: only mention it if it still exists | D6 data migration |
| O3 | Nominate the Trunk account that will own all migrated legacy files (the legacy app had no per-user ownership) | D6 `--owner` |
| O4 | Confirm or replace the public contact email `support@appitome.au` (currently a placeholder on Contact/Privacy/Terms) | Public pages go-live |
| O5 | Rotate the old legacy admin password everywhere it was used; it is in public git history and must be treated as compromised | Security |
| O6 | Post `GO D3b` (tunnel route), receive the D5 setup token out of band, post `GO D6` after the dry-run report, then `GO D7.n` for each decommission step | Go-live and decommission |
| O7 | Pick a cutover window | D6/D7 |

### Legacy system

- ASP.NET MVC 5, .NET Framework 4.7.2
- Entity Framework 6, database-first EDMX model
- SQL Server
- Bootstrap 3 and jQuery
- Main application project: `UploadPlayVideoFile/`
- Main controller: `UploadPlayVideoFile/Controllers/HomeController.cs`
- File manager view and client-side upload/search logic: `UploadPlayVideoFile/Views/Home/MediaFiles.cshtml`
- SQL setup script: `UploadPlayVideoFile/App_Data/SetupDatabase.sql`
- Database connection configuration: `UploadPlayVideoFile/Web.config` (currently contains placeholders)

The legacy database model is a `MediaFiles` table with ID, filename, size in KB and file path, plus stored procedures for listing files. Uploads are stored on disk. Its existing authentication does not provide per-user ownership or file isolation. The legacy schema and files are read-only migration sources for the planned cutover import.

## Security findings to address

- An administrator credential remains hardcoded in `HomeController.cs`. Remove hardcoded authentication, replace it with secure account provisioning, and rotate the credential if it has been used outside local development. Do not copy the secret into documentation, logs or commits.
- Existing static upload paths do not implement per-user authorization. Do not treat them as private files or safe share links.
- Confirm every state-changing endpoint uses CSRF protection and authorization.
- Ensure chunk IDs cannot traverse paths, enforce total file/chunk limits, bind upload sessions to users, validate assembled size, and clean abandoned temporary data.
- AI keys must never be returned to the browser or written to logs. Encrypt them at rest and restrict access to the owning user.
- Public shares should use unguessable tokens, support expiry and revocation, and stop granting access immediately when expired or revoked.

## Owner requirements

1. **Branding**
   - Use Trunk / “Keeps everything.” consistently.
   - Keep public copy truthful; do not make unsupported security or environmental claims. Mark unfinished functionality “Coming soon.”

2. **User management and quotas**
   - Admins can create, edit, disable and manage users.
   - Define and enforce roles; protect administrator-only operations.
   - Admins assign the system-default quota (50 GB), unlimited quota, or a custom quota in GB.
   - Enforce quota at upload initialization and completion; show usage on the Files page.

3. **Per-user AI configuration**
   - Users can configure their own provider, model and API key.
   - Encrypt keys at rest, mask them in the UI, never expose them to client-side code and never log them.
   - Define supported providers and validate configuration without leaking credentials.
   - AI providers are used only with explicit opt-in and the user's own key.

4. **AI-assisted file organization**
   - Classify files and suggest useful categories/folders.
   - Let users review, correct and rerun classifications.
   - Clearly disclose what data is sent to external providers and give users control before private file content is transmitted.
   - Surface provider/configuration errors explicitly rather than silently pretending classification succeeded.

5. **Search**
   - Implement server-side search across appropriate metadata, at minimum filename, file type, category and folder.
   - Add pagination and filters suitable for a growing library.

6. **Access and sharing**
   - Files are private by default.
   - Implement real ownership and authorization checks.
   - Support an intentional public option and revocable, time-limited share links.
   - Expired/revoked links must no longer grant access.

7. **Upload reliability**
   - Preserve large/chunked uploads.
   - Add per-user upload-session isolation, resource limits, cleanup of abandoned chunks and clear error handling.

8. **Feature parity and mobile**
   - Retain drag/drop and multi-file upload, per-file progress, 500 MB limit with 5 MB chunks, the legacy extension whitelist, media previews, type badges, file sizes, download/delete, login/logout and Home/About/Contact.
     - *Changed by the owner on 2026-12-17 (D-024):* no whitelist and no per-file cap. Any file type and any size is accepted; the storage quota is the only limit.
   - Redirect legacy URLs, including `/media-files`, `/about-us`, `/contact-us`, `/Home/*`, and `/UploadMediaFiles/{name}` to the corresponding owner-authorized imported content.
   - Build mobile-first: collapsible navigation, touch targets of at least 44 px, 16 px inputs, safe-area support, and no hover-only actions.

9. **Public pages and operations**
   - Provide Home, Features, How-to, About, Contact, Privacy Policy and Terms of Use.
   - Deploy as a non-root Linux container with Docker Compose, PostgreSQL 18, persistent volumes and Cloudflare Tunnel.
   - Add GitHub Actions build/test CI and an image-publish workflow; see the current detailed instructions in `communication.md`.
   - Provide an idempotent, dry-run-capable legacy import preserving filenames, assigning ownership, making imported files private, and reporting imported/skipped/missing files.

## Reference legacy slice

The deleted, superseded `prep/local-slice` branch (`5aa43fd`) contained:

- LumenVault naming, a new SVG mark, and refreshed styling in `UploadPlayVideoFile/Content/Site.css` and the existing views.
- Filename/path server-side search plus client-side filtering in `UploadPlayVideoFile/Views/Home/MediaFiles.cshtml`.
- CSRF validation for chunked upload and delete actions, upload-ID validation, chunk count/size checks, assembled-size verification and GUID-based stored filenames in `UploadPlayVideoFile/Controllers/HomeController.cs`.

These are preparatory reference changes only. They do **not** implement the Trunk product requirements or the new ASP.NET Core application. They must not be merged into `main` as the product implementation.

Static checks passed for the page JavaScript syntax, project/config XML, SVG XML, CSRF-token wiring and `git diff --check`. The MVC application build remains unverified because of the missing Visual Studio web-build targets.

## Quality and delivery expectations

- Keep all new product work in `src/Trunk.Web/`; do not extend the legacy MVC app.
- Add focused unit and integration tests for authentication/roles, ownership boundaries, AI-key secrecy, classification failures, share expiry/revocation and chunk-upload edge cases.
- Measure and report coverage. Treat 100% as a measurable target, not proof of correctness; do not promise a bug-free product.
- Build and test using a supported Windows/Visual Studio and SQL Server environment, or establish equivalent CI.
- Do not commit or push the current incomplete, uncompiled slice as the finished product. Push the reviewed and verified implementation to the requested remote when ready.
