# SPDX-License-Identifier: AGPL-3.0-or-later
[CmdletBinding()]
param(
    [ValidateRange(0, 60)]
    [int] $WaitMinutes = 40,
    [switch] $ResolveOnly,
    [string] $ConfigFile,
    [string] $DataDirectory
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$repository = 'deanwean/Trauma-Station'
$api = "https://api.github.com/repos/$repository"
$headers = @{
    'Accept' = 'application/vnd.github+json'
    'X-GitHub-Api-Version' = '2022-11-28'
}
$buildInputs = @(':(glob)Content.*/**', 'Resources', 'RobustToolbox', 'MSBuild',
    'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props', 'global.json')

function Get-ClientRelease([string] $revision) {
    for ($page = 1; ; $page++) {
        $response = Invoke-RestMethod -Uri "$api/releases?per_page=100&page=$page" -Headers $headers -TimeoutSec 20
        $releases = @($response)
        foreach ($release in $releases) {
            if ($release.draft -or $release.prerelease -or $release.target_commitish -ne $revision -or
                $release.tag_name -notmatch '^rob-dev-client-[0-9a-f]{12}$') {
                continue
            }

            $description = '^Steam-compatible client for rob-dev commit ' + $revision +
                ', built for RobustToolbox (?<version>[0-9]+\.[0-9]+\.[0-9]+)\.'
            if ($release.body -notmatch $description) { continue }
            $engine = $Matches.version
            $expectedUrl = "https://github.com/$repository/releases/download/$($release.tag_name)/Content.Client.zip"
            foreach ($asset in $release.assets) {
                if ($asset.name -ne 'Content.Client.zip' -or $asset.state -ne 'uploaded' -or $asset.size -le 0 -or
                    $asset.browser_download_url -ne $expectedUrl -or $asset.digest -notmatch '^sha256:([0-9a-f]{64})$') {
                    continue
                }

                $checksum = $Matches[1]
                if ($release.tag_name -ne "rob-dev-client-$($checksum.Substring(0, 12))") { continue }
                return [pscustomobject]@{
                    Version = $release.tag_name
                    EngineVersion = $engine
                    Hash = $checksum.ToUpperInvariant()
                    DownloadUrl = $expectedUrl
                    Revision = $revision
                }
            }
        }

        if ($releases.Count -lt 100) { return }
    }
}

function Wait-ClientRelease([string] $revision) {
    $published = Get-ClientRelease $revision
    if ($published) { return $published }

    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $runsUrl = "$api/actions/workflows/publish-steam-client.yml/runs?event=push&branch=rob-dev&head_sha=$revision&per_page=1"
        $runs = Invoke-RestMethod -Uri $runsUrl -Headers $headers -TimeoutSec 20
        $run = $runs.workflow_runs | Select-Object -First 1
        if ($null -eq $run) {
            if ($WaitMinutes -eq 0 -or $timer.Elapsed.TotalSeconds -ge 60) {
                throw "No client publication run for $revision. Push this commit to rob-dev and try again."
            }
            Write-Host "Waiting for GitHub to queue the client build for $revision."
        }
        elseif ($run.status -eq 'completed') {
            if ($run.conclusion -ne 'success') {
                throw "Client publication ended with $($run.conclusion). See $($run.html_url)"
            }

            $published = Get-ClientRelease $revision
            if ($published) { return $published }
            throw "The workflow succeeded, but no matching verified client release was found. See $($run.html_url)"
        }
        else {
            Write-Host "Steam client build is $($run.status). $($run.html_url)"
        }

        $remaining = [TimeSpan]::FromMinutes($WaitMinutes) - $timer.Elapsed
        if ($remaining.TotalSeconds -le 0) { break }
        # Keep unauthenticated GitHub requests below the hourly quota during a long build.
        Start-Sleep -Seconds ([int] [Math]::Min(60, [Math]::Ceiling($remaining.TotalSeconds)))
    } while ($timer.Elapsed.TotalMinutes -lt $WaitMinutes)

    throw "The Steam client for $revision has not published yet. Try starting again when the GitHub run finishes."
}

function Assert-Checkout([string] $revision) {
    $current = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $current -ne $revision) {
        throw 'The checked-out commit changed. Start the launcher again for the current commit.'
    }
    $changes = git status --porcelain --untracked-files=normal --ignore-submodules=untracked -- @buildInputs
    if ($LASTEXITCODE -ne 0) { throw 'Could not check for local game changes.' }
    if ($changes) {
        throw "Commit and push these local game changes before using the matching Steam build:`n$($changes -join "`n")"
    }
}

if ($ConfigFile) { $ConfigFile = (Resolve-Path -LiteralPath $ConfigFile).Path }
if ($DataDirectory) { $DataDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($DataDirectory) }

Push-Location -LiteralPath $repoRoot
try {
    $revision = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $revision -notmatch '^[0-9a-f]{40}$') { throw 'Could not read the checked-out Git commit.' }
    Assert-Checkout $revision
    $client = Wait-ClientRelease $revision
    Write-Host "Using Steam client $($client.Version) for $($client.Revision)."
    if ($ResolveOnly) { return $client }

    Assert-Checkout $revision
    dotnet build Content.Trauma.Server/Content.Trauma.Server.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw 'The Trauma server build failed.' }
    Assert-Checkout $revision

    $serverArgs = @(
        '--cvar', 'build.fork_id=trauma-rob-dev',
        '--cvar', "build.version=$($client.Version)",
        '--cvar', "build.engine_version=$($client.EngineVersion)",
        '--cvar', "build.download_url=$($client.DownloadUrl)",
        '--cvar', "build.hash=$($client.Hash)"
    )
    if ($ConfigFile) { $serverArgs += '--config-file', $ConfigFile }
    if ($DataDirectory) { $serverArgs += '--data-dir', $DataDirectory }
    dotnet bin/Content.Server/Content.Trauma.Server.dll @serverArgs
    if ($LASTEXITCODE -ne 0) { throw "The Trauma server exited with code $LASTEXITCODE." }
}
finally {
    Pop-Location
}
