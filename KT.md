# LumenVault — Knowledge Transfer

## Project goal

Transform this repository into a professional, secure file-management product. The requested scope includes a complete rebrand, administrator-managed users, per-user AI model configuration, AI-assisted file organization, search, private/public access, and expiring share links.

The scope is broad. Review the current repository and local worktree first, then agree on a phased implementation and validate each phase. Do not present an uncompiled, incomplete slice as a finished product.

## Repository and current state

- Repository: `dawoodali09/fileUpload`
- Workspace: `/Volumes/Big Storage/Repos/FileUploads`
- Current branch: `main`
- The worktree contains local, uncommitted, unpushed changes. Preserve and review these before editing.
- The working title/brand selected in the local UI changes is **LumenVault**; treat it as provisional until availability is checked.
- No existing automated test suite was found.
- An MVC build was attempted on macOS, but the environment lacks Visual Studio's `Microsoft.WebApplication.targets`. The application has not been compiled or run in this environment.

## Existing architecture

- ASP.NET MVC 5, .NET Framework 4.7.2
- Entity Framework 6, database-first EDMX model
- SQL Server
- Bootstrap 3 and jQuery
- Main application project: `UploadPlayVideoFile/`
- Main controller: `UploadPlayVideoFile/Controllers/HomeController.cs`
- File manager view and client-side upload/search logic: `UploadPlayVideoFile/Views/Home/MediaFiles.cshtml`
- SQL setup script: `UploadPlayVideoFile/App_Data/SetupDatabase.sql`
- Database connection configuration: `UploadPlayVideoFile/Web.config` (currently contains placeholders)

The current database model is small: a `MediaFiles` table with ID, filename, size in KB and file path, plus stored procedures for listing files. Uploads are stored on disk. Existing authentication does not provide per-user ownership or file isolation.

## Security findings to address

- An administrator credential remains hardcoded in `HomeController.cs`. Remove hardcoded authentication, replace it with secure account provisioning, and rotate the credential if it has been used outside local development. Do not copy the secret into documentation, logs or commits.
- Existing static upload paths do not implement per-user authorization. Do not treat them as private files or safe share links.
- Confirm every state-changing endpoint uses CSRF protection and authorization.
- Ensure chunk IDs cannot traverse paths, enforce total file/chunk limits, bind upload sessions to users, validate assembled size, and clean abandoned temporary data.
- AI keys must never be returned to the browser or written to logs. Encrypt them at rest and restrict access to the owning user.
- Public shares should use unguessable tokens, support expiry and revocation, and stop granting access immediately when expired or revoked.

## Requested product requirements

1. **Branding**
   - Complete the LumenVault identity consistently across pages, navigation, login, responsive layout and assets.
   - Check the proposed name for availability before a public release.

2. **User management**
   - Admins can create, edit, disable and manage users.
   - Define and enforce roles; protect administrator-only operations.
   - Replace hardcoded authentication with secure password storage and a safe initial-admin setup.

3. **Per-user AI configuration**
   - Users can configure their own provider, model and API key.
   - Encrypt keys at rest, mask them in the UI, never expose them to client-side code and never log them.
   - Define supported providers and validate configuration without leaking credentials.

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

## Current local changes

The local, uncommitted slice currently includes:

- LumenVault naming, a new SVG mark, and refreshed styling in `UploadPlayVideoFile/Content/Site.css` and the existing views.
- Client-side filename/type filtering in `UploadPlayVideoFile/Views/Home/MediaFiles.cshtml`.
- CSRF validation for chunked upload and delete actions, upload-ID validation, chunk count/size checks, assembled-size verification and GUID-based stored filenames in `UploadPlayVideoFile/Controllers/HomeController.cs`.

These are preparatory changes only. They do **not** implement user management, per-user AI configuration, AI classification, database-backed search, private/public file permissions or expiring share links.

Static checks passed for the page JavaScript syntax, project/config XML, SVG XML, CSRF-token wiring and `git diff --check`. The MVC application build remains unverified because of the missing Visual Studio web-build targets.

## Quality and delivery expectations

- Decide explicitly whether to retain MVC 5 or migrate frameworks. Avoid mixing a framework migration into feature work without an agreed plan.
- Add focused unit and integration tests for authentication/roles, ownership boundaries, AI-key secrecy, classification failures, share expiry/revocation and chunk-upload edge cases.
- Measure and report coverage. Treat 100% as a measurable target, not proof of correctness; do not promise a bug-free product.
- Build and test using a supported Windows/Visual Studio and SQL Server environment, or establish equivalent CI.
- Do not commit or push the current incomplete, uncompiled slice as the finished product. Push the reviewed and verified implementation to the requested remote when ready.
