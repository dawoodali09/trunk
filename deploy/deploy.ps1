<#
.SYNOPSIS
	Deploys one Trunk image tag on this host, with a health gate and automatic rollback (D-025).

.DESCRIPTION
	Run from (or point -Path at) the deploy folder that holds docker-compose.yml and .env:
		powershell -ExecutionPolicy Bypass -File .\deploy\deploy.ps1 -Tag sha-<40 hex>
		powershell -ExecutionPolicy Bypass -File .\deploy\deploy.ps1 -Tag latest

	1. Records the current TRUNK_TAG from .env (default "latest").
	2. Writes the new TRUNK_TAG, pulls it and runs "docker compose up -d --no-build" (db and tunnel stay up).
	3. Polls http://127.0.0.1:<TRUNK_PORT>/healthz until it answers 200, for up to -TimeoutSeconds.
	4. On failure restores the previous tag, brings it back up, checks health again and exits 1.
	Never removes volumes, never prints .env values. Works on Windows PowerShell 5.1 and PowerShell 7.
#>
[CmdletBinding()]
param(
	[Parameter(Mandatory = $true)]
	[ValidatePattern('^(latest|sha-[0-9a-f]{40})$')]
	[string]$Tag,

	[string]$Path = '',

	[ValidateRange(10, 900)]
	[int]$TimeoutSeconds = 120,

	[ValidateRange(1, 50)]
	[int]$KeepImages = 5
)

# Native tools write progress to stderr; under Windows PowerShell with "Stop" that would abort the script.
$ErrorActionPreference = 'Continue'
$image = 'ghcr.io/dawoodali09/trunk'

function Log([string]$message) { Write-Host "[deploy $(Get-Date -Format HH:mm:ss)] $message" }

# Takes one explicit array: with ValueFromRemainingArguments, PowerShell would bind "-d" to its own -Debug switch.
function Invoke-Docker([string[]]$Arguments) {
	& docker @Arguments 2>&1 | ForEach-Object { Write-Host "  $_" }
	return $LASTEXITCODE
}

function Get-EnvValue([string]$file, [string]$key) {
	foreach ($line in [IO.File]::ReadAllLines($file)) {
		if ($line -match "^\s*$([regex]::Escape($key))\s*=(.*)$") { return $Matches[1].Trim().Trim('"').Trim("'") }
	}
	return $null
}

function Set-EnvValue([string]$file, [string]$key, [string]$value) {
	$lines = New-Object System.Collections.Generic.List[string]
	$found = $false
	foreach ($line in [IO.File]::ReadAllLines($file)) {
		if ($line -match "^\s*$([regex]::Escape($key))\s*=") {
			if (-not $found) { $lines.Add("$key=$value") }
			$found = $true
		} else {
			$lines.Add($line)
		}
	}
	if (-not $found) { $lines.Add("$key=$value") }
	$temp = "$file.tmp"
	[IO.File]::WriteAllText($temp, (($lines -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding $false))
	Move-Item -LiteralPath $temp -Destination $file -Force
}

function Wait-Healthy([string]$url, [int]$seconds) {
	$deadline = (Get-Date).AddSeconds($seconds)
	$code = ''
	while ((Get-Date) -lt $deadline) {
		$code = & curl.exe -s -o NUL -w '%{http_code}' --max-time 5 $url 2>$null
		if ($code -eq '200') { return $true }
		Start-Sleep -Seconds 5
	}
	Log "health check $url last answered HTTP $code"
	return $false
}

function Start-Tag([string]$tag) {
	Set-EnvValue $envFile 'TRUNK_TAG' $tag
	if ((Invoke-Docker @('compose', 'pull', '--quiet', 'trunk')) -ne 0) { return $false }
	return ((Invoke-Docker @('compose', 'up', '-d', '--no-build')) -eq 0)
}

function Remove-OldImages([string[]]$keep) {
	# Only this app's images; other projects on the host are never touched.
	$tags = @(& docker image ls $image --format '{{.Tag}}' 2>$null | Where-Object { $_ -match '^sha-[0-9a-f]{40}$' })
	$kept = 0
	foreach ($t in $tags) {
		if ($keep -contains $t) { continue }
		$kept++
		if ($kept -le $KeepImages) { continue }
		Log "removing old image ${image}:$t"
		& docker image rm "${image}:$t" 2>&1 | Out-Null
	}
}

# Windows PowerShell 5.1 leaves $PSScriptRoot empty in param defaults, so the default is resolved here.
if ([string]::IsNullOrWhiteSpace($Path)) { $Path = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path) }
$envFile = Join-Path $Path '.env'
if (-not (Test-Path -LiteralPath (Join-Path $Path 'docker-compose.yml'))) { Log "docker-compose.yml not found in $Path"; exit 2 }
if (-not (Test-Path -LiteralPath $envFile)) { Log ".env not found in $Path"; exit 2 }
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { Log 'docker CLI not found on PATH'; exit 2 }
$null = & docker info --format '{{.ServerVersion}}' 2>&1
if ($LASTEXITCODE -ne 0) { Log 'Docker engine is not reachable - is Docker Desktop running?'; exit 2 }

Set-Location -LiteralPath $Path
# The volumes have fixed names (trunk-db, trunk-data). Containers from another compose project (another folder name or
# COMPOSE_PROJECT_NAME) would mean a second PostgreSQL on the same data, so refuse instead.
$ours = @(& docker compose ps -a -q 2>$null)
$foreign = @(& docker ps -a -q --filter 'volume=trunk-db' 2>$null | Where-Object { $_ -and ($ours -notcontains $_) })
if ($foreign.Count -gt 0) {
	Log "volume trunk-db is used by container(s) $($foreign -join ', ') from another compose project. Stop that stack first (docker compose down in its folder, never -v), or deploy from that folder."
	exit 2
}
$previous = Get-EnvValue $envFile 'TRUNK_TAG'
if ([string]::IsNullOrWhiteSpace($previous)) { $previous = 'latest' }
$port = Get-EnvValue $envFile 'TRUNK_PORT'
if ([string]::IsNullOrWhiteSpace($port)) { $port = '8080' }
$health = "http://127.0.0.1:$port/healthz"

Log "deploying ${image}:$Tag (previous: $previous) in $Path"
if ((Start-Tag $Tag) -and (Wait-Healthy $health $TimeoutSeconds)) {
	Log "healthy on $Tag"
	Remove-OldImages @($Tag, $previous)
	exit 0
}

Log "DEPLOY FAILED for $Tag - last log lines of the trunk container:"
& docker compose logs --no-color --tail 60 trunk 2>&1 | ForEach-Object { Write-Host "  $_" }

if ($previous -eq $Tag) { Log 'previous tag equals the failed tag; nothing to roll back to'; exit 1 }
Log "rolling back to $previous"
if ((Start-Tag $previous) -and (Wait-Healthy $health $TimeoutSeconds)) {
	Log "ROLLED BACK: healthy again on $previous"
} else {
	Log "ROLLBACK FAILED: $previous is not healthy either - manual action needed"
}
exit 1
