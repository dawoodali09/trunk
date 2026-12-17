<#
.SYNOPSIS
	Installs the GitHub Actions self-hosted runner that deploys Trunk on this PC (D-025).

.DESCRIPTION
	Run ONCE in an elevated PowerShell (Run as administrator):
		powershell -ExecutionPolicy Bypass -File .\deploy\install-runner.ps1

	It will:
	  1. Create a local non-admin account (default svc-trunk-runner) with a random password nobody sees,
		 and add it to "docker-users" so it can use Docker Desktop.
	  2. Clone the repo into the deploy folder (default C:\Deploy\trunk) if it isn't there, trust it for git,
		 and grant the account Modify on that folder only. .env gets Administrators/SYSTEM/account access only.
	  3. Download the latest official runner, verify its SHA-256 against the GitHub release, and register it
		 for this repository with label "trunk-prod" as a Windows service running under that account.

	It asks for the runner registration token (GitHub > repo Settings > Actions > Runners >
	New self-hosted runner > Windows; the value after "--token"). The token is read hidden, used once,
	expires after one hour, and is never written to disk or printed.
	Re-running is safe: existing account, folder and runner registration are reused or replaced.
#>
[CmdletBinding()]
param(
	[string]$Repository = 'dawoodali09/trunk',
	[string]$DeployDir = 'C:\Deploy\trunk',
	[string]$RunnerDir = 'C:\actions-runner\trunk',
	[string]$Account = 'svc-trunk-runner',
	[string]$Label = 'trunk-prod'
)

$ErrorActionPreference = 'Stop'
function Step([string]$message) { Write-Host ''; Write-Host "== $message" -ForegroundColor Cyan }

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
	throw 'Run this script in an elevated PowerShell (Run as administrator).'
}
foreach ($tool in 'git', 'docker', 'curl.exe') {
	if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool is not on PATH." }
}
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

Step "Service account .\$Account"
$bytes = New-Object byte[] 30
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$password = [Convert]::ToBase64String($bytes) + 'a1!A'
$secure = ConvertTo-SecureString $password -AsPlainText -Force
if (Get-LocalUser -Name $Account -ErrorAction SilentlyContinue) {
	Set-LocalUser -Name $Account -Password $secure -PasswordNeverExpires $true
	Write-Host 'exists - password rotated'
} else {
	New-LocalUser -Name $Account -Password $secure -PasswordNeverExpires -UserMayNotChangePassword -AccountNeverExpires `
		-Description 'GitHub Actions runner for Trunk deploys' | Out-Null
	Write-Host 'created'
}
if (-not (Get-LocalGroup -Name 'docker-users' -ErrorAction SilentlyContinue)) { throw 'Local group docker-users not found - is Docker Desktop installed?' }
if (-not (Get-LocalGroupMember -Group 'docker-users' -ErrorAction SilentlyContinue | Where-Object { $_.Name -like "*\$Account" })) {
	Add-LocalGroupMember -Group 'docker-users' -Member $Account
}
Write-Host 'member of docker-users (not Administrators)'

Step "Deploy folder $DeployDir"
if (-not (Test-Path -LiteralPath (Join-Path $DeployDir '.git'))) {
	New-Item -ItemType Directory -Force -Path (Split-Path -Parent $DeployDir) | Out-Null
	& git clone --quiet "https://github.com/$Repository.git" $DeployDir
	if ($LASTEXITCODE -ne 0) { throw 'git clone failed.' }
}
& git config --system --add safe.directory ($DeployDir -replace '\\', '/')
& icacls $DeployDir /grant "${env:COMPUTERNAME}\${Account}:(OI)(CI)M" /T /Q | Out-Null
$envFile = Join-Path $DeployDir '.env'
if (Test-Path -LiteralPath $envFile) {
	& icacls $envFile /inheritance:r /grant:r '*S-1-5-32-544:F' '*S-1-5-18:F' "${env:COMPUTERNAME}\${Account}:M" /Q | Out-Null
	Write-Host '.env present - access limited to Administrators, SYSTEM and the runner account'
} else {
	Write-Warning ".env is missing in $DeployDir - copy your working .env there before the first deploy."
}

Step 'Download runner'
$release = Invoke-RestMethod -UseBasicParsing -Uri 'https://api.github.com/repos/actions/runner/releases/latest' -Headers @{ 'User-Agent' = 'trunk-install-runner' }
$version = $release.tag_name.TrimStart('v')
if ($release.body -notmatch '<!-- BEGIN SHA win-x64 -->([0-9a-f]{64})<!-- END SHA win-x64 -->') { throw 'Could not find the published SHA-256 for win-x64.' }
$expected = $Matches[1]
$zip = Join-Path $env:TEMP "actions-runner-win-x64-$version.zip"
& curl.exe -sSL -o $zip "https://github.com/actions/runner/releases/download/v$version/actions-runner-win-x64-$version.zip"
$actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
if ($actual -ne $expected) { Remove-Item -LiteralPath $zip -Force; throw "Runner download hash mismatch ($actual)." }
Write-Host "runner $version, SHA-256 verified"

$existing = Get-Service -Name 'actions.runner.*' -ErrorAction SilentlyContinue | Where-Object { $_.Name -like "*$($Repository.Replace('/', '-'))*" }
if ($existing -and (Test-Path -LiteralPath (Join-Path $RunnerDir 'config.cmd'))) {
	Step 'Removing the previous runner service (it will be re-registered)'
	Push-Location $RunnerDir
	try { & .\config.cmd remove --unattended --token (Read-Host -Prompt 'Paste a runner REMOVAL token (Settings > Actions > Runners > the runner > Remove)') } finally { Pop-Location }
}
New-Item -ItemType Directory -Force -Path $RunnerDir | Out-Null
Expand-Archive -LiteralPath $zip -DestinationPath $RunnerDir -Force
Remove-Item -LiteralPath $zip -Force

Step 'Register runner'
$tokenSecure = Read-Host -Prompt 'Paste the runner registration token (input hidden)' -AsSecureString
$token = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($tokenSecure))
if ([string]::IsNullOrWhiteSpace($token)) { throw 'No token entered.' }
Push-Location $RunnerDir
try {
	& .\config.cmd --unattended --replace `
		--url "https://github.com/$Repository" --token $token `
		--name "$env:COMPUTERNAME-trunk" --labels $Label --work '_work' `
		--runasservice --windowslogonaccount ".\$Account" --windowslogonpassword $password
	if ($LASTEXITCODE -ne 0) { throw "config.cmd failed with exit code $LASTEXITCODE." }
} finally {
	Pop-Location
	$token = $null; $password = $null
}

Step 'Result'
Get-Service -Name 'actions.runner.*' | Format-Table Name, Status, StartType -AutoSize
Write-Host "Runner registered with labels self-hosted, Windows, X64, $Label."
Write-Host "Deploy folder: $DeployDir (set repo variable TRUNK_DEPLOY_DIR if you used a different path)."
