# Builds dist\LeonidaLauncher.exe: the whole program in one file (.NET included), with nothing beside it.
# Needs the .NET 9 SDK, and Leonida Save Editor's sources beside this folder (..\LeonidaSaveEditor\Format: the save
# reader is compiled in from there).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
# The intermediate build (an exe surrounded by DLLs) is kept out of the project: the only exe here is dist's.
$work = Join-Path $env:TEMP 'LeonidaLauncher-build'
dotnet publish (Join-Path $root 'app\LeonidaLauncher.csproj') -c Release -o $dist --artifacts-path $work --nologo -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Get-ChildItem $dist -File | Where-Object Name -ne 'LeonidaLauncher.exe' | Remove-Item
# What an older build left in the project, unless a launcher is still running from there.
$old = Join-Path $root 'app\bin'
if (-not (Get-Process LeonidaLauncher -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$old\*" })) {
    Remove-Item $old, (Join-Path $root 'app\obj') -Recurse -Force -ErrorAction SilentlyContinue
}
Get-Item (Join-Path $dist 'LeonidaLauncher.exe') | Select-Object Name, Length, LastWriteTime
