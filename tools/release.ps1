# Publishes the version written in app\LeonidaLauncher.csproj (<Version>) as a GitHub release carrying
# dist\LeonidaLauncher.exe: every launcher already installed then updates itself at its next start.
#   powershell -ExecutionPolicy Bypass -File tools\release.ps1 -Notes "What changed"
# Raise <Version> first. Whatever is not committed yet goes into a "Release vX.Y.Z" commit.
param([Parameter(Mandatory)][string]$Notes)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'
$root = Split-Path -Parent $PSScriptRoot
$repo = 'Stenda-Group/LeonidaLauncher'
$exe = Join-Path $root 'dist\LeonidaLauncher.exe'
if ((Get-Content (Join-Path $root 'app\LeonidaLauncher.csproj') -Raw) -notmatch '<Version>(\d+\.\d+\.\d+)</Version>') { throw 'No <Version> in the csproj.' }
$tag = 'v' + $Matches[1]
Set-Location $root
if (git tag --list $tag) { throw "$tag is already published: raise <Version> in app\LeonidaLauncher.csproj." }

& (Join-Path $PSScriptRoot 'build.ps1') | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
$report = Join-Path $env:TEMP 'leonida-release-selftest.txt'
$test = Start-Process $exe -ArgumentList '--self-test', "`"$report`"" -Wait -PassThru
if ($test.ExitCode -ne 0) { throw "The self-test failed: $report" }

git add -A
if (git status --porcelain) { git commit -q -m "Release $tag" }
git tag $tag
git push -q origin main $tag
if ($LASTEXITCODE -ne 0) { throw 'The push failed.' }

# GitHub's API, with the token git already holds for github.com: it is never shown nor written anywhere.
$token = ("protocol=https`nhost=github.com`n`n" | git credential fill | Where-Object { $_ -like 'password=*' }) -replace '^password=', ''
if (-not $token) { throw 'No GitHub credential in git.' }
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/vnd.github+json'; 'User-Agent' = 'LeonidaLauncher-release' }
$body = @{ tag_name = $tag; name = "Leonida Launcher $tag"; body = $Notes } | ConvertTo-Json
$release = Invoke-RestMethod "https://api.github.com/repos/$repo/releases" -Method Post -Headers $headers -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
$asset = Invoke-RestMethod "https://uploads.github.com/repos/$repo/releases/$($release.id)/assets?name=LeonidaLauncher.exe" -Method Post -Headers $headers -ContentType 'application/octet-stream' -InFile $exe
# The launchers only take an exe whose SHA-256 GitHub publishes: make sure it is this file's.
$local = 'sha256:' + (Get-FileHash $exe -Algorithm SHA256).Hash.ToLower()
if ($asset.digest -ne $local) { throw "GitHub's digest ($($asset.digest)) is not the exe's ($local)." }
"$tag published: $($release.html_url)"
