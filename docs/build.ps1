#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Builds the site, or serves it.

.DESCRIPTION
    Runs Lunet, which must be installed: dotnet tool install -g lunet.
    The site is written to .lunet/build/www. The API reference builds src/Moq,
    src/Moq.Sdk, and src/Moq.Extensions, so the .NET SDK of the repository must be installed too.

.EXAMPLE
    pwsh build.ps1
    pwsh build.ps1 -Serve
#>
[CmdletBinding()]
param(
    # Serve the site at http://localhost:4000 and rebuild when a file of this folder changes.
    [switch] $Serve
)

$ErrorActionPreference = 'Stop'

Push-Location $PSScriptRoot
try {
    if ($Serve) { lunet --stacktrace serve } else { lunet --stacktrace build }
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
    Pop-Location
}
