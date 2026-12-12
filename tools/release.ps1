<#
.SYNOPSIS
Publishes and packs a release of Raccacodey with Velopack, and with -Upload puts it on GitHub.

.DESCRIPTION
Run from the repository's root. It isn't part of the build.

1. Checks the version against SemVer 2, and runs `dotnet tool restore` for vpk.
2. Publishes win-x64 and linux-x64, self-contained and in Release, to artifacts/publish/<rid>.
3. With -Upload, downloads the latest release of each channel from GitHub into Releases, for the deltas.
4. Packs Windows (channel win) and Linux (channel linux) into Releases.
5. With -Upload, uploads each channel to the release of the tag v<version>.

Without -Upload it stops after packing, and Releases holds what would be released.

.EXAMPLE
./tools/release.ps1 -Version 0.1.0
./tools/release.ps1 -Version 0.2.0-beta.1 -Upload -Token $env:GITHUB_TOKEN
#>
param(
    [Parameter(Mandatory)] [string] $Version,
    [switch] $Upload,
    [string] $Token
)

$ErrorActionPreference = 'Stop'

$repoUrl = 'https://github.com/keithwill/raccacodey'
$packId = 'Raccacodey.App'
$title = 'Raccacodey'
$authors = 'Keith Williams'
$releases = 'Releases'

# SemVer 2, from semver.org, without a leading v.
$semver = '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)' +
    '(?:-((?:0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*)(?:\.(?:0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*))*))?' +
    '(?:\+([0-9a-zA-Z-]+(?:\.[0-9a-zA-Z-]+)*))?$'
if ($Version -cnotmatch $semver) {
    throw "'$Version' isn't a SemVer 2 version, such as 0.1.0 or 0.2.0-beta.1."
}
$prerelease = $Version.Contains('-')

if ($Upload -and -not $Token) {
    throw '-Upload needs -Token.'
}
if (-not (Test-Path 'Raccacodey.slnx')) {
    throw 'Run this from the repository''s root.'
}

function Invoke-Native {
    param([string] $What, [scriptblock] $Command)
    Write-Host "== $What"
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "$What failed with exit code $LASTEXITCODE."
    }
}

Invoke-Native 'Restoring vpk' { dotnet tool restore }

$platforms = @(
    @{ Rid = 'win-x64';   Channel = 'win';   Os = $null;     MainExe = 'Raccacodey.exe'; Icon = 'Raccacodey.App/Icon/raccacodey.ico' },
    @{ Rid = 'linux-x64'; Channel = 'linux'; Os = '[linux]'; MainExe = 'Raccacodey';     Icon = 'Raccacodey.App/Icon/raccacodey.png' }
)

foreach ($p in $platforms) {
    $dir = "artifacts/publish/$($p.Rid)"
    if (Test-Path $dir) {
        Remove-Item -Recurse -Force $dir
    }
    Invoke-Native "Publishing $($p.Rid)" {
        dotnet publish Raccacodey.App -c Release -r $p.Rid --self-contained -p:Version=$Version -o $dir
    }
}

if ($Upload) {
    foreach ($p in $platforms) {
        Invoke-Native "Downloading the latest $($p.Channel) release" {
            dotnet vpk --skip-updates download github --repoUrl $repoUrl --token $Token --channel $p.Channel --outputDir $releases
        }
    }
}

foreach ($p in $platforms) {
    # A directive such as [linux] must come before any option, or vpk ignores it.
    $vpkArgs = @()
    if ($p.Os) { $vpkArgs += $p.Os }
    $vpkArgs += @(
        '--skip-updates',
        'pack',
        '--packId', $packId,
        '--packVersion', $Version,
        '--packDir', "artifacts/publish/$($p.Rid)",
        '--mainExe', $p.MainExe,
        '--packTitle', $title,
        '--packAuthors', $authors,
        '--icon', $p.Icon,
        '--channel', $p.Channel,
        '--outputDir', $releases
    )
    Invoke-Native "Packing $($p.Channel)" { dotnet vpk @vpkArgs }
}

if ($Upload) {
    foreach ($p in $platforms) {
        $uploadArgs = @(
            '--skip-updates', 'upload', 'github',
            '--repoUrl', $repoUrl,
            '--token', $Token,
            '--channel', $p.Channel,
            '--outputDir', $releases,
            '--tag', "v$Version",
            '--releaseName', "$title $Version",
            '--publish',
            '--merge'
        )
        if ($prerelease) { $uploadArgs += '--pre' }
        Invoke-Native "Uploading $($p.Channel)" { dotnet vpk @uploadArgs }
    }
}

Write-Host "== Done. $releases holds:"
Get-ChildItem $releases | Format-Table Name, Length -AutoSize
