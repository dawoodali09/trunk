<#
.SYNOPSIS
	Read-only diagnosis for the Trunk Cloudflare tunnel (Cloudflare error 1033 / HTTP 530).

.DESCRIPTION
	Run from the folder that holds docker-compose.yml and .env:
		powershell -ExecutionPolicy Bypass -File .\deploy\diagnose-tunnel.ps1
	Changes nothing. Never prints the tunnel token or any password; for the token it prints only
	its length and the tunnel ID encoded inside it, so the ID can be compared with the dashboard.
	Works on Windows PowerShell 5.1 and PowerShell 7.
#>
[CmdletBinding()]
param(
	[string]$Path = (Get-Location).Path
)

$ErrorActionPreference = 'Continue'
$problems = New-Object System.Collections.Generic.List[string]

function Section([string]$title) { Write-Host ''; Write-Host "== $title ==" -ForegroundColor Cyan }
function Redact([string]$text) {
	if ($null -eq $text) { return $text }
	$text = $text -replace 'eyJ[A-Za-z0-9+/=_-]{20,}', '<redacted-token>'
	return $text -replace '(?i)(password=)[^;\s"]+', '$1<redacted>'
}

function Read-EnvFile([string]$file) {
	$map = @{}
	if (-not (Test-Path -LiteralPath $file)) { return $null }
	foreach ($line in [IO.File]::ReadAllLines($file)) {
		$t = $line.Trim()
		if ($t -eq '' -or $t.StartsWith('#')) { continue }
		$i = $t.IndexOf('=')
		if ($i -lt 1) { continue }
		$value = $t.Substring($i + 1).Trim()
		if ($value.Length -ge 2 -and (($value.StartsWith('"') -and $value.EndsWith('"')) -or ($value.StartsWith("'") -and $value.EndsWith("'")))) {
			$value = $value.Substring(1, $value.Length - 2)
		}
		$map[$t.Substring(0, $i).Trim()] = $value
	}
	return $map
}

function Get-TunnelIdFromToken([string]$token) {
	# A dashboard tunnel token is base64 JSON: {"a": account tag, "t": tunnel ID, "s": secret}.
	try {
		$b64 = $token.Trim().Replace('-', '+').Replace('_', '/')
		switch ($b64.Length % 4) { 2 { $b64 += '==' } 3 { $b64 += '=' } }
		$json = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($b64)) | ConvertFrom-Json
		if ($json.t) { return [string]$json.t }
	} catch { }
	return $null
}

Section 'Folder'
Write-Host "Path: $Path"
$composeFile = Join-Path $Path 'docker-compose.yml'
$envFile = Join-Path $Path '.env'
if (-not (Test-Path -LiteralPath $composeFile)) { $problems.Add("docker-compose.yml not found in $Path - run this from the Trunk deploy folder.") }

Section '.env (values hidden)'
$envMap = Read-EnvFile $envFile
if ($null -eq $envMap) {
	$problems.Add('.env is missing. Copy .env.example to .env and fill it in.')
	$envMap = @{}
} else {
	foreach ($k in 'POSTGRES_PASSWORD', 'CLOUDFLARE_TUNNEL_TOKEN') {
		$set = $envMap.ContainsKey($k) -and $envMap[$k] -ne ''
		Write-Host ("{0,-24} {1}" -f $k, $(if ($set) { "set (length $($envMap[$k].Length))" } else { 'NOT SET' }))
	}
	foreach ($k in 'COMPOSE_PROFILES', 'TRUNK_PORT', 'TRUNK_TAG', 'TRUNK_DATA') {
		Write-Host ("{0,-24} {1}" -f $k, $(if ($envMap.ContainsKey($k)) { $envMap[$k] } else { '(default)' }))
	}
}

$token = $envMap['CLOUDFLARE_TUNNEL_TOKEN']
if ([string]::IsNullOrWhiteSpace($token)) {
	$problems.Add('CLOUDFLARE_TUNNEL_TOKEN is empty: the tunnel container cannot connect (this alone causes error 1033).')
} else {
	if ($token -match '\s') { $problems.Add('CLOUDFLARE_TUNNEL_TOKEN contains spaces - paste only the token, not the whole "cloudflared ... --token" command.') }
	$tunnelId = Get-TunnelIdFromToken $token
	if ($tunnelId) {
		Write-Host "Tunnel ID inside token:  $tunnelId  <- must match the ID of tunnel 'trunk' in Zero Trust > Networks > Tunnels"
	} else {
		$problems.Add('CLOUDFLARE_TUNNEL_TOKEN does not decode as a Cloudflare tunnel token - copy it again from the tunnel install screen.')
	}
}
$profiles = '' + $envMap['COMPOSE_PROFILES']
if (-not ($profiles -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ -eq 'tunnel' })) {
	$problems.Add('COMPOSE_PROFILES=tunnel is not in .env: a plain "docker compose up -d" will not start the tunnel container.')
}

Section 'Docker'
$docker = Get-Command docker -ErrorAction SilentlyContinue
if (-not $docker) {
	$problems.Add('docker CLI not found on PATH (is Docker Desktop installed for this user?).')
} else {
	$null = & docker info --format '{{.ServerVersion}}' 2>&1
	if ($LASTEXITCODE -ne 0) {
		$problems.Add('Docker engine is not reachable - start Docker Desktop and wait until it says "Engine running".')
	} else {
		Push-Location $Path
		try {
			Write-Host 'docker compose ps (all profiles):'
			& docker compose --profile tunnel ps -a --format 'table {{.Service}}\t{{.State}}\t{{.Status}}\t{{.Image}}' 2>&1 | ForEach-Object { Write-Host (Redact "$_") }

			$tunnelState = (& docker compose --profile tunnel ps -a --format '{{.State}}' tunnel 2>$null | Select-Object -First 1)
			$trunkState = (& docker compose ps -a --format '{{.State}}' trunk 2>$null | Select-Object -First 1)
			if (-not $tunnelState) { $problems.Add('The tunnel container has never been created. Start it: docker compose --profile tunnel up -d') }
			elseif ($tunnelState -ne 'running') { $problems.Add("The tunnel container is '$tunnelState' (not running) - see its log below.") }
			if ($trunkState -ne 'running') { $problems.Add("The trunk container is '$trunkState' - after the tunnel connects, Cloudflare would show 502 until it runs.") }

			Section 'Tunnel log (last 40 lines, secrets redacted)'
			& docker compose --profile tunnel logs --no-color --tail 40 tunnel 2>&1 | ForEach-Object { Write-Host (Redact "$_") }

			$port = if ($envMap['TRUNK_PORT']) { $envMap['TRUNK_PORT'] } else { '8080' }
			Section "Trunk health on this PC (http://127.0.0.1:$port/healthz)"
			$code = & curl.exe -s -o NUL -w '%{http_code}' --max-time 10 "http://127.0.0.1:$port/healthz" 2>$null
			Write-Host "HTTP $code"
			if ($code -ne '200') { $problems.Add("Trunk is not healthy locally (HTTP $code) - check: docker compose logs trunk --tail 60") }
		} finally {
			Pop-Location
		}
	}
}

Section 'Public check (https://trunk.appitome.au/healthz)'
$public = & curl.exe -s --ssl-no-revoke -o NUL -w '%{http_code}' --max-time 15 'https://trunk.appitome.au/healthz' 2>$null
Write-Host "HTTP $public"
if ($public -eq '530') { $problems.Add('Cloudflare returns 530 (error 1033): no connector is online for the tunnel that trunk.appitome.au points to.') }
elseif ($public -eq '502') { $problems.Add('Cloudflare returns 502: tunnel is up but cannot reach the service - public hostname must be HTTP  trunk:8080 (not localhost).') }

Section 'Result'
if ($problems.Count -eq 0) {
	Write-Host 'No problems found.' -ForegroundColor Green
} else {
	$n = 0
	foreach ($p in $problems) { $n++; Write-Host "$n. $p" -ForegroundColor Yellow }
}
