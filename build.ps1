<#
    ForegroundBooster build helper (no Visual Studio required, no admin required).

    The .NET 8 SDK lives in the per-user directory (%LOCALAPPDATA%\Microsoft\dotnet).
    This script NEVER persists anything into PATH: it only prepends that directory to
    the *process* PATH for the duration of the call.

    Usage:
        .\build.ps1                  # same as -Target Build
        .\build.ps1 -Target Build    # dotnet build -c Release   (0 error required)
        .\build.ps1 -Target Publish  # self-contained single-file win-x64 into .\dist
        .\build.ps1 -Target Test     # xUnit via 'dotnet test', or the console test runner
        .\build.ps1 -Target Clean    # dotnet clean only (never deletes .\dist)
#>
[CmdletBinding()]
param(
    [ValidateSet('Build', 'Publish', 'Test', 'Clean')]
    [string]$Target = 'Build'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$solution = Join-Path $root 'ForegroundBooster.sln'
$appProject = Join-Path $root 'src\Fb.App\Fb.App.csproj'
$testsProject = Join-Path $root 'tests\Fb.Tests\Fb.Tests.csproj'
$distDir = Join-Path $root 'dist'

$dotnetDir = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
$dotnet = Join-Path $dotnetDir 'dotnet.exe'

if (-not (Test-Path $dotnet)) {
    throw "dotnet SDK not found at '$dotnet'. Install it with: dotnet-install.ps1 -Channel 8.0 -InstallDir `"$dotnetDir`" -NoPath"
}

# Process-local only (never written to User/Machine PATH).
$env:DOTNET_ROOT = $dotnetDir
$env:PATH = "$dotnetDir;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

Push-Location $root
try {
    Write-Host "[build.ps1] target=$Target dotnet=$(& $dotnet --version)" -ForegroundColor Cyan

    switch ($Target) {
        'Build' {
            & $dotnet build $solution -c Release --nologo
            if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }
        }

        'Publish' {
            # WPF does NOT support PublishTrimmed - trimming must stay off.
            & $dotnet publish $appProject -c Release -r win-x64 --self-contained true `
                -p:PublishSingleFile=true `
                -p:IncludeNativeLibrariesForSelfExtract=true `
                -p:PublishReadyToRun=true `
                -o $distDir --nologo
            if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
            Write-Host "[build.ps1] published to $distDir" -ForegroundColor Green
        }

        'Test' {
            if (-not (Test-Path $testsProject)) { throw "test project not found: $testsProject" }
            # Deliberately NOT 'dotnet test'. On this machine VSTest's testhost calls
            # OpenProcess on its PARENT process (ProcessHelper.SetExitCallback ->
            # Process.EnableRaisingEvents) to watch for parent exit; that call is denied here
            # (Win32Exception 5 "Access is denied") so the host dies before running a single
            # test and pops a modal crash dialog on the user's desktop. Do NOT "fix" this by
            # switching back to dotnet test / xUnit. Fb.Tests is a self-executing console
            # assert runner: PASS/FAIL is carried by the process exit code.
            & $dotnet run --project $testsProject -c Release --nologo
            if ($LASTEXITCODE -ne 0) { throw "tests failed with exit code $LASTEXITCODE" }
            Write-Host "[build.ps1] tests passed" -ForegroundColor Green
        }

        'Clean' {
            & $dotnet clean $solution -c Release --nologo
            if ($LASTEXITCODE -ne 0) { throw "dotnet clean failed with exit code $LASTEXITCODE" }
            Write-Host "[build.ps1] cleaned bin/obj (dist left untouched on purpose)" -ForegroundColor Yellow
        }
    }

    Write-Host "[build.ps1] $Target completed OK" -ForegroundColor Green
    exit 0
}
catch {
    Write-Host "[build.ps1] FAILED: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally {
    Pop-Location
}