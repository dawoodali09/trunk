# Trunk — Manual deployment guide (Docker on Windows)

This guide installs, updates, rolls back, backs up and troubleshoots Trunk by hand on the production PC. Every PowerShell block is meant to be pasted into **Windows PowerShell 5.1 or PowerShell 7**, run from the **deploy folder** (default `C:\Deploy\trunk`) unless the block says otherwise.

Automatic deployment (CD, D-025) uses the same folder and the same `deploy\deploy.ps1`, so manual and automatic deploys can be mixed. Just don't start a manual deploy while a *Deploy* run is in progress in GitHub Actions: both write `TRUNK_TAG` in `.env`.

| What | Where |
|---|---|
| Public site | `https://trunk.appitome.au` (Cloudflare tunnel `trunk`, D-022/D-023) |
| App on the PC | `http://127.0.0.1:8080` (loopback only; port = `TRUNK_PORT`) |
| Image | `ghcr.io/dawoodali09/trunk:sha-<40-hex commit>` and `:latest` (public, no login needed) |
| Containers | `trunk` (app), `db` (PostgreSQL 18), `tunnel` (cloudflared, profile `tunnel`) |
| Data | Volume `trunk-data` (or the folder in `TRUNK_DATA`): files, encryption keys, setup token. Volume `trunk-db`: the database |
| Scripts | `deploy\deploy.ps1` (deploy + health gate + rollback), `deploy\diagnose-tunnel.ps1` (read-only tunnel check), `deploy\install-runner.ps1` (CD runner, optional) |

> **Never** run `docker compose down -v` or `docker volume rm trunk-db` / `trunk-data`: that deletes every user's files and the database.
> **Never** paste the contents of `.env`, the setup token or the tunnel token into chat, git or `communication.md`.

---

## 1. Prerequisites (once)

1. **Docker Desktop** for Windows with the WSL 2 backend. In *Settings → General*, turn on **Start Docker Desktop when you sign in**: deploys and the site need the engine running.
2. **Git for Windows** (`git`) and **curl** (`curl.exe` ships with Windows 10/11).
3. Free disk space: at least the total size of the files you'll store, **plus about twice the size of the largest single upload** (chunks are reassembled before the temporary parts are deleted).

Check them:

```powershell
docker version --format '{{.Server.Version}}'   # prints a version; an error means Docker Desktop isn't running
docker compose version
git --version
curl.exe --version | Select-Object -First 1
Get-PSDrive -PSProvider FileSystem | Select-Object Name, @{n='FreeGB';e={[math]::Round($_.Free/1GB,1)}}
```

---

## 2. First installation

### 2.1 Get the code

```powershell
New-Item -ItemType Directory -Force -Path C:\Deploy | Out-Null
git clone https://github.com/dawoodali09/trunk.git C:\Deploy\trunk
Set-Location C:\Deploy\trunk
```

Only `docker-compose.yml`, `.env` and the `deploy\` scripts are used at run time; the app itself comes from the published image. Don't edit tracked files in this folder: CD resets them to the deployed commit. Put all settings in `.env`.

### 2.2 Create `.env`

```powershell
Copy-Item .env.example .env
# Generate a strong database password (letters and digits only: it goes into a connection string).
$chars = [char[]]'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
$bytes = New-Object byte[] 32
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$pw = -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })
(Get-Content .env) -replace '^POSTGRES_PASSWORD=.*', "POSTGRES_PASSWORD=$pw" | Set-Content .env -Encoding ascii
Remove-Variable pw
notepad .env
```

Settings in `.env`:

| Key | Required | Meaning |
|---|---|---|
| `POSTGRES_PASSWORD` | yes | Database password. Set **before** the first start: PostgreSQL stores it in `trunk-db` on first boot, and changing it later in `.env` alone breaks the connection (see 9.4) |
| `TRUNK_TAG` | yes | Image tag to run: `latest` or `sha-<40-hex commit>`. `deploy.ps1` maintains it |
| `TRUNK_PORT` | no | Loopback port, default `8080`. Change it if 8080 is taken |
| `TRUNK_DATA` | no | Host folder for files instead of the `trunk-data` volume, e.g. `E:/Trunk/data` (forward slashes). Decide before the first start (moving later: section 8) |
| `CLOUDFLARE_TUNNEL_TOKEN` | for public access | Token of the `trunk` tunnel (section 4) |
| `COMPOSE_PROFILES` | for public access | `tunnel`, so plain `docker compose up -d` also starts the tunnel container |

### 2.3 Start the stack

```powershell
docker compose pull
docker compose up -d
docker compose ps                        # db: healthy, trunk: running (within ~60 s)
curl.exe -s http://127.0.0.1:8080/healthz   # Healthy
```

If `trunk` keeps restarting: `docker compose logs trunk --tail 80`.

### 2.4 Create the administrator (first run only)

```powershell
docker compose exec trunk cat /app/App_Data/setup-token.txt
```

Open `https://trunk.appitome.au/setup` (or `http://127.0.0.1:8080/setup` on the PC), paste the token and create the admin account. The token works once; after setup the page is closed. The **owner** should read the token himself; never post it.

---

## 3. Lock down `.env` (recommended)

`.env` holds the database password and the tunnel token. Limit it to Administrators and SYSTEM (and the CD runner account, if installed — `install-runner.ps1` does this for you). Elevated PowerShell:

```powershell
icacls .\.env /inheritance:r /grant:r '*S-1-5-32-544:F' '*S-1-5-18:F' "$($env:USERDOMAIN)\$($env:USERNAME):M"
```

---

## 4. Public access through the Cloudflare tunnel

Trunk has its own tunnel named `trunk`; the six other tunnels on this PC are never touched (D-022).

1. Cloudflare Zero Trust → *Networks → Tunnels* → tunnel **trunk** → *Public hostname*: `trunk.appitome.au` → `http://trunk:8080` (the compose service name, **not** `localhost`). Catch-all: `http_status:404`. Routing is managed in the dashboard; there is no `config.yml` (D-023).
2. Copy the tunnel token (*Configure → Install connector*; the long `eyJ…` value) into `.env`:

```powershell
notepad .env      # add:  CLOUDFLARE_TUNNEL_TOKEN=eyJ...   and   COMPOSE_PROFILES=tunnel
docker compose up -d
docker compose logs tunnel --tail 20         # expect "Registered tunnel connection" x4
curl.exe -s https://trunk.appitome.au/healthz   # Healthy
```

If the site shows Cloudflare **1033 / HTTP 530**, run the read-only diagnosis (prints no secrets) and fix what it lists:

```powershell
powershell -ExecutionPolicy Bypass -File .\deploy\diagnose-tunnel.ps1
```

---

## 5. Deploy a new version

CI publishes an image for every push to `main` that changes code (pushes touching only `*.md` / `docs/**` build nothing). An image exists about 3–6 minutes after the push, once the CI run is green.

### 5.1 Recommended: `deploy.ps1` (health gate + automatic rollback)

```powershell
Set-Location C:\Deploy\trunk
git status --short            # must be empty
git pull
# Latest commit that changed code (= has an image):
$sha = git log -1 --format=%H -- . ':(exclude,glob)**/*.md' ':(exclude)docs'
docker manifest inspect "ghcr.io/dawoodali09/trunk:sha-$sha" > $null; if ($LASTEXITCODE -ne 0) { Write-Warning "image sha-$sha not published yet - wait for CI" }
powershell -ExecutionPolicy Bypass -File .\deploy\deploy.ps1 -Tag "sha-$sha"
```

What `deploy.ps1` does:

1. Refuses (exit 2, nothing changed) if `trunk-db` belongs to a compose stack in another folder, if `.env`/`docker-compose.yml` are missing, or if Docker isn't running.
2. Remembers the current `TRUNK_TAG`, writes the new one, `docker compose pull trunk`, `docker compose up -d --no-build` (the database keeps running; volumes are never removed).
3. Waits up to 120 s (`-TimeoutSeconds`) for `http://127.0.0.1:<TRUNK_PORT>/healthz` → 200.
4. On failure prints the last 60 log lines, restores the previous tag, checks health again and exits 1.
5. On success removes older `sha-*` images of Trunk only, keeping the new, the previous and the 5 newest others (`-KeepImages`).

Exit codes: `0` deployed and healthy · `1` failed (rolled back, or rollback also failed — read the output) · `2` refused before changing anything.

Then check from outside:

```powershell
curl.exe -s https://trunk.appitome.au/healthz      # Healthy
curl.exe -s -o NUL -w "%{http_code} %{redirect_url}`n" http://trunk.appitome.au/   # 307 https://trunk.appitome.au/
```

### 5.2 Fully manual (without the script)

```powershell
Set-Location C:\Deploy\trunk
git pull
$sha  = git log -1 --format=%H -- . ':(exclude,glob)**/*.md' ':(exclude)docs'
$prev = (Select-String -Path .env -Pattern '^TRUNK_TAG=(.*)$').Matches[0].Groups[1].Value
"previous tag: $prev"                                          # write it down for a rollback
(Get-Content .env) -replace '^TRUNK_TAG=.*', "TRUNK_TAG=sha-$sha" | Set-Content .env -Encoding ascii
docker compose pull trunk
docker compose up -d --no-build
Start-Sleep 20
curl.exe -s http://127.0.0.1:8080/healthz                      # Healthy (retry for up to 2 minutes)
docker compose logs trunk --tail 40
```

If it isn't healthy after 2 minutes, roll back (section 6) with `$prev`.

### 5.3 Build the image on this PC (only if GHCR is unavailable)

```powershell
Set-Location C:\Deploy\trunk
git pull
(Get-Content .env) -replace '^TRUNK_TAG=.*', 'TRUNK_TAG=local' | Set-Content .env -Encoding ascii
docker compose build trunk
docker compose up -d --no-build
curl.exe -s http://127.0.0.1:8080/healthz
```

The build needs ~2 GB of downloads (the .NET SDK image). Switch back to a published `sha-…` tag with `deploy.ps1` as soon as possible: `local` cannot be pulled, so CD can't roll back to it.

---

## 6. Roll back

To the previous version, or any earlier commit that has an image (list them with `git log --oneline`):

```powershell
Set-Location C:\Deploy\trunk
powershell -ExecutionPolicy Bypass -File .\deploy\deploy.ps1 -Tag sha-<40-hex commit>
```

Or in GitHub: *Actions → Deploy → Run workflow* with `tag = sha-<40-hex commit>` (needs the CD runner).

Database schema changes are applied when the app starts. Rolling back is safe as long as those changes only add things, which is the rule for Trunk releases (D-025). A release that needs a destructive migration will say so in `docs/decisions.md` and requires a backup (section 8) before deploying.

---

## 7. Everyday operations

```powershell
docker compose ps                                  # status of trunk, db, tunnel
docker compose logs trunk --tail 100               # app log (add -f to follow, Ctrl+C to stop)
docker compose logs db --tail 50
docker compose logs tunnel --tail 50
docker compose restart trunk                       # restart the app only
docker compose stop                                # stop everything (data is kept)
docker compose up -d                               # start everything again
docker stats --no-stream                           # CPU / RAM per container
docker system df                                   # disk used by images and volumes
docker volume inspect trunk-data trunk-db --format '{{.Name}} {{.Mountpoint}}'
```

Free space on the volume that holds uploads:

```powershell
docker compose exec trunk df -h /app/App_Data
```

---

## 8. Backups and restore

Back up **both** the database and the files volume, at the same time. The files volume also contains the app's encryption keys; without them existing sign-in cookies and protected links stop working.

### 8.1 Backup script

Save this as `C:\Deploy\backup-trunk.ps1` (outside the git folder) and run it, or schedule it daily with Task Scheduler (run as a user in `docker-users`, "Start in" = `C:\Deploy\trunk`):

```powershell
param(
	[string]$Deploy = 'C:\Deploy\trunk',
	[string]$Target = 'E:\Trunk\backups',
	[int]$KeepDays = 14
)
$ErrorActionPreference = 'Continue'
Set-Location -LiteralPath $Deploy
$stamp = Get-Date -Format 'yyyyMMdd-HHmm'
$dir = Join-Path $Target $stamp
New-Item -ItemType Directory -Force -Path $dir | Out-Null

# 1. Database (custom format, consistent snapshot while running)
docker compose exec -T db pg_dump -U trunk -Fc -f /tmp/trunk.dump trunk
if ($LASTEXITCODE -ne 0) { throw 'pg_dump failed' }
docker compose cp db:/tmp/trunk.dump (Join-Path $dir 'trunk.dump')
docker compose exec -T db rm -f /tmp/trunk.dump

# 2. Files, keys and setup token
$dataDir = Select-String -Path .env -Pattern '^\s*TRUNK_DATA\s*=(.+)$' | ForEach-Object { $_.Matches[0].Groups[1].Value.Trim() } | Select-Object -First 1
if ($dataDir) {
	robocopy ($dataDir -replace '/', '\') (Join-Path $dir 'data') /E /COPY:DAT /R:1 /W:1 /NFL /NDL /NP | Out-Null
	if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }
} else {
	docker run --rm -v trunk-data:/data:ro -v "${dir}:/backup" alpine tar czf /backup/trunk-data.tgz -C /data .
	if ($LASTEXITCODE -ne 0) { throw 'files backup failed' }
}

# 3. Retention
Get-ChildItem -LiteralPath $Target -Directory | Where-Object { $_.CreationTime -lt (Get-Date).AddDays(-$KeepDays) } | Remove-Item -Recurse -Force
Write-Host "backup written to $dir"
```

Copy the backup folder to a second disk or off-site storage as well; a backup on the same disk doesn't survive a disk failure.

### 8.2 Restore

Stop the app first so nothing writes while restoring (the database container must keep running):

```powershell
Set-Location C:\Deploy\trunk
$dir = 'E:\Trunk\backups\<yyyyMMdd-HHmm>'
docker compose stop trunk

# Database
docker compose cp (Join-Path $dir 'trunk.dump') db:/tmp/trunk.dump
docker compose exec -T db pg_restore -U trunk -d trunk --clean --if-exists --no-owner /tmp/trunk.dump
docker compose exec -T db rm -f /tmp/trunk.dump

# Files (named volume): replaces the volume's contents with the backup
docker run --rm -v trunk-data:/data -v "${dir}:/backup:ro" alpine sh -c "rm -rf /data/* /data/..?* /data/.[!.]* ; tar xzf /backup/trunk-data.tgz -C /data && chown -R 1654:1654 /data"
# Files (TRUNK_DATA folder) instead:  robocopy "$dir\data" E:\Trunk\data /MIR /COPY:DAT

docker compose start trunk
curl.exe -s http://127.0.0.1:8080/healthz
```

(`1654` is the non-root `app` user of the .NET runtime image.)

### 8.3 Move files from the volume to a folder (`TRUNK_DATA`)

```powershell
Set-Location C:\Deploy\trunk
docker compose stop trunk
New-Item -ItemType Directory -Force E:\Trunk\data | Out-Null
docker run --rm -v trunk-data:/from:ro -v E:/Trunk/data:/to alpine sh -c "cp -a /from/. /to/"
Add-Content .env 'TRUNK_DATA=E:/Trunk/data'
docker compose up -d
curl.exe -s http://127.0.0.1:8080/healthz
```

Keep the old `trunk-data` volume until you have checked that files open in Trunk.

---

## 9. Troubleshooting

| Symptom | Cause / fix |
|---|---|
| Cloudflare **1033** / HTTP **530** | No tunnel connector online. `docker compose ps tunnel`; `diagnose-tunnel.ps1`; check `CLOUDFLARE_TUNNEL_TOKEN` and `COMPOSE_PROFILES=tunnel` in `.env` |
| **502** Bad Gateway | Tunnel is up, the app isn't. `docker compose ps`, `docker compose logs trunk --tail 80` |
| **503** with an empty page | Tunnel has no matching public hostname: fix the route in the dashboard (section 4), then `docker compose restart tunnel` |
| **524** on very large uploads | Cloudflare's 100 s limit. Harmless: the browser keeps polling until the file is finalised (D-024) |
| `deploy.ps1` exit 2 "volume trunk-db is used by …" | A stack from another folder owns the database. `docker compose ls` to find it, `docker compose down` **in that folder (never `-v`)**, then deploy from here |
| `deploy.ps1` exit 2 "Docker engine is not reachable" | Start Docker Desktop |
| `pull` fails: *manifest unknown* | That image wasn't published: CI still running or failed, or a docs-only commit. Use the command in 5.1 to pick the latest code commit |
| `bind: address already in use` on 8080 | Set `TRUNK_PORT=8090` (any free port) in `.env`, `docker compose up -d` |
| `db` never becomes healthy | `docker compose logs db --tail 50`. Low disk space or a damaged volume: restore from backup (8.2) |
| App log: *password authentication failed for user "trunk"* | `POSTGRES_PASSWORD` in `.env` differs from the one the database was created with (9.4) |
| Uploads fail with **507** | The user's quota is full (admin → Users), or the disk is full (`df -h` in section 7) |

### 9.4 Change the database password

```powershell
$new = '<new letters-and-digits password>'
docker compose exec -T db psql -U trunk -d trunk -c "ALTER USER trunk WITH PASSWORD '$new';"
(Get-Content .env) -replace '^POSTGRES_PASSWORD=.*', "POSTGRES_PASSWORD=$new" | Set-Content .env -Encoding ascii
docker compose up -d --force-recreate trunk
Remove-Variable new
```

---

## 10. Optional: automatic deployment (CD)

Once the self-hosted runner is installed, every green push to `main` runs section 5.1 for you. One-time setup (elevated PowerShell, in the deploy folder; the owner supplies the one-hour registration token from *GitHub → Settings → Actions → Runners → New self-hosted runner*, never posted anywhere):

```powershell
powershell -ExecutionPolicy Bypass -File .\deploy\install-runner.ps1 -DeployDir (Get-Location).Path
Get-Service actions.runner.*        # Running
```

Details: README → *Continuous deployment*, decision D-025.

## 11. Legacy data import

Importing the files of the old `fu.dawoodali.co.nz` app is a separate runbook: [`docs/migration.md`](migration.md).
