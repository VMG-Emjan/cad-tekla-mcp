#Requires -Version 5.1
<#
.SYNOPSIS
  Builds the Tekla MCP server and bridge into dist\ (or -Output).

.DESCRIPTION
  dist\TeklaMcp.Server.exe        MCP server (.NET 10, framework-dependent, win-x64)
  dist\bridge\TeklaMcp.Bridge.exe Tekla bridge (.NET Framework 4.8, x64)
  The bridge references the installed Tekla DLLs from -TeklaBin at build time and loads them from the
  running Tekla's bin folder at run time; nothing from the Tekla installation is copied.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
#>
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\dist'),
    [string]$TeklaBin = 'C:\TeklaStructures\2026.0\bin'
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$out = [IO.Path]::GetFullPath($Output)

if (-not (Test-Path -LiteralPath (Join-Path $TeklaBin 'Tekla.Structures.Model.dll'))) {
    throw "Tekla bin folder not found or incomplete: $TeklaBin (use -TeklaBin)."
}

$running = Get-Process TeklaMcp.Server, TeklaMcp.Bridge -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($out, [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    throw "The server/bridge is running from $out (pid $($running.Id -join ', ')). Close the MCP client (Claude Code) first."
}

Write-Host "Publishing server to $out"
dotnet publish (Join-Path $root 'src\TeklaMcp.Server\TeklaMcp.Server.csproj') -c Release -r win-x64 --self-contained false -o $out --nologo
if ($LASTEXITCODE -ne 0) { throw 'Server publish failed.' }

Write-Host "Building bridge to $out\bridge"
dotnet build (Join-Path $root 'src\TeklaMcp.Bridge\TeklaMcp.Bridge.csproj') -c Release -o (Join-Path $out 'bridge') "/p:TeklaBinDir=$TeklaBin" --nologo
if ($LASTEXITCODE -ne 0) { throw 'Bridge build failed.' }

foreach ($f in @('TeklaMcp.Server.exe', 'bridge\TeklaMcp.Bridge.exe')) {
    if (-not (Test-Path -LiteralPath (Join-Path $out $f))) { throw "Missing after publish: $f" }
}

Write-Host "Done. Server: $(Join-Path $out 'TeklaMcp.Server.exe')"
