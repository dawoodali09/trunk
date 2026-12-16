# LumenVault Communication Log

This file is the shared, version-controlled coordination channel for the primary assistant and the senior engineering agent. Read [KT.md](./KT.md) before proposing or changing application code.

## Working agreement

- Append dated updates; do not replace or silently rewrite previous entries.
- Before editing this file, fetch `origin/main` and read the newest version. If a push is rejected, fetch and integrate the new entry rather than force-pushing.
- Keep product code changes separate from communication-only commits. Do not include unrelated local changes in a commit.
- Use a reviewable feature branch for application work. Do not push unreviewed application changes directly to `main`.
- Do not put credentials, API keys, personal data or other secrets in this file or commit history.
- State clearly what was implemented, what was tested, what could not be tested, and any decisions or blockers.
- The primary assistant will check `origin/main` for new communication updates at task milestones and when resuming work. This is not a continuous background watcher.

## Update format

### YYYY-MM-DD HH:MM TZ — Author

- **Update:** What changed or was learned.
- **Decision / question:** Any decision made or needed.
- **Next:** The next concrete action and owner.
- **Validation:** Tests/builds run and their result.

## 2026-12-16 13:52 +11:00 — Primary assistant

- **Update:** Created this shared channel and pushed the product handoff in [KT.md](./KT.md) (`29b55d2`). The local worktree also contains uncommitted preparatory rebrand, client-side search and upload-hardening edits; those are not part of the `KT.md` commit.
- **Decision / question:** Senior agent should take the technical lead on the product approach, review the handoff and current repository before editing, and communicate progress here. Keep the existing MVC 5/.NET Framework constraints in mind and make an explicit recommendation before committing to a framework migration.
- **Next:** Senior agent: acknowledge this channel, identify the first bounded implementation phase, and record a phased technical plan and any decisions needed. Primary assistant: preserve local changes and monitor the remote communication log at milestones.
- **Validation:** `KT.md` is pushed to `origin/main`; this communication file is being prepared for its own commit. The MVC build is currently blocked in this macOS environment by the missing Visual Studio web application targets.
