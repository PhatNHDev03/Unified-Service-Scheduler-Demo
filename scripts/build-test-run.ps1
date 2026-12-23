<#
.SYNOPSIS
    Builds, tests and runs Keyloop.Scheduler, stopping at the first failure.

.DESCRIPTION
    1. starts PostgreSQL with Docker Compose and waits until it is healthy (skipped with -InMemory)
    2. builds the demo UI with npm, if Node is installed (otherwise the API runs without it)
    3. dotnet build (warnings are errors, matching the "0 warnings" rule)
    4. dotnet test  (reuses the build output; with -InMemory the tests that need Docker are left out)
    5. starts the API in Development, checks GET /v1/dealerships returns 200,
       waits for Enter, then stops the API process it started.

    The PostgreSQL container is left running afterwards, with its data. "docker compose down" stops it,
    "docker compose down -v" also deletes the data.

.PARAMETER Port
    Port for the API. Default 5251 (same as launchSettings.json).

.PARAMETER NoWait
    Skip the "press Enter" wait: start, check, stop. Useful for CI or a quick check.

.PARAMETER InMemory
    Run without Docker: the API keeps everything in memory and forgets it when it stops.

.EXAMPLE
    .\scripts\build-test-run.ps1
    .\scripts\build-test-run.ps1 -NoWait
    .\scripts\build-test-run.ps1 -InMemory
    $env:KEYLOOP_PG_PORT = '5433'; .\scripts\build-test-run.ps1     # port 5432 is taken
#>
[CmdletBinding()]
param(
    [int]$Port = 5251,
    [switch]$NoWait,
    [switch]$InMemory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Invoke-Step {
    param([string]$Name, [scriptblock]$Command)
    Write-Host "==> $Name" -ForegroundColor Cyan
    # Native tools report progress on stderr. When the script's output is redirected, Windows PowerShell 5.1 would turn
    # that into a terminating error, so only the exit code decides here.
    $ErrorActionPreference = 'Continue'
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "$Name failed (exit code $LASTEXITCODE)."
    }
}

$noDocker = 'Start Docker Desktop and run the script again, or run without a database: .\scripts\build-test-run.ps1 -InMemory'

# Whatever already listens on the port would answer the check below, and the script would report success for someone
# else's API.
function Assert-PortFree {
    param([int]$Number)
    $listeners = [System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
    if ($listeners | Where-Object { $_.Port -eq $Number }) {
        throw "Port $Number is already in use, perhaps by another copy of the API. Stop it, or choose another port with -Port."
    }
}

# Put back at the end: the script must not change the shell it was started from.
$previousLocation = Get-Location
$previousEnvironment = $env:ASPNETCORE_ENVIRONMENT
$previousConnection = $env:ConnectionStrings__Scheduler
try {
    Set-Location $root
    # The tests choose their own store; a connection string from this shell must not reach them.
    $env:ConnectionStrings__Scheduler = $null

    Assert-PortFree $Port # before the slow steps, so a busy port is reported at once

    if (-not $InMemory) {
        if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
            throw "Docker is not installed. $noDocker"
        }
        & { $ErrorActionPreference = 'Continue'; docker info --format '{{.ServerVersion}}' | Out-Null }
        if ($LASTEXITCODE -ne 0) {
            throw "Docker is not running. $noDocker"
        }
        Invoke-Step 'PostgreSQL (docker compose)' { docker compose up -d --wait }
    }

    if (Get-Command npm -ErrorAction SilentlyContinue) {
        Invoke-Step 'Demo UI: install' { npm --prefix src/frontend ci --no-fund --no-audit }
        Invoke-Step 'Demo UI: build' { npm --prefix src/frontend run build }
    }
    else {
        Write-Warning 'Node.js is not installed: the API runs without the demo UI. "docker compose --profile app up -d --build --wait" needs no Node.'
    }
    Invoke-Step 'Build' { dotnet build Keyloop.Scheduler.sln --nologo -warnaserror }
    if ($InMemory) {
        Invoke-Step 'Test (without the Docker tests)' { dotnet test Keyloop.Scheduler.sln --no-build --nologo --filter 'Category!=Docker' }
    }
    else {
        Invoke-Step 'Test' { dotnet test Keyloop.Scheduler.sln --no-build --nologo }
    }

    Write-Host '==> Run' -ForegroundColor Cyan
    $url = "http://localhost:$Port"
    $project = Join-Path $root 'src\backend\Keyloop.Scheduler.Api'
    $dll = Join-Path $project 'bin\Debug\net10.0\Keyloop.Scheduler.Api.dll'
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    if (-not $InMemory) {
        $databasePort = if ($env:KEYLOOP_PG_PORT) { $env:KEYLOOP_PG_PORT } else { '5432' }
        $env:ConnectionStrings__Scheduler =
            "Host=127.0.0.1;Port=$databasePort;Database=keyloop_scheduler;Username=keyloop;Password=keyloop_dev_only"
    }

    Assert-PortFree $Port # again: building and testing take a while
    # Start the API host directly (not "dotnet run") so the PID we stop is the real server process.
    # The working directory is the project folder: that is where appsettings.json is read from.
    $api = Start-Process dotnet -ArgumentList "`"$dll`"", '--urls', $url -WorkingDirectory $project -PassThru -WindowStyle Hidden
    try {
        $ready = $false
        for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
            if ($api.HasExited) {
                throw "API exited early (exit code $($api.ExitCode)). Is port $Port already in use?"
            }
            try {
                $response = Invoke-WebRequest "$url/v1/dealerships" -UseBasicParsing -TimeoutSec 2
                $ready = $true
            }
            catch {
                Start-Sleep -Milliseconds 500
            }
        }
        if (-not $ready) {
            throw "API did not respond at $url within 30 seconds."
        }

        $store = if ($InMemory) { 'in memory (gone when the API stops)' } else { "PostgreSQL on localhost:$databasePort" }
        Write-Host "GET /v1/dealerships -> $($response.StatusCode)" -ForegroundColor Green
        Write-Host "API:     $url"
        Write-Host "Swagger: $url/swagger"
        Write-Host "Store:   $store"

        if (-not $NoWait) {
            Read-Host 'Press Enter to stop the API'
        }
    }
    finally {
        if (-not $api.HasExited) {
            Stop-Process -Id $api.Id -Force
        }
        Write-Host 'API stopped.' -ForegroundColor Yellow
    }
}
finally {
    $env:ASPNETCORE_ENVIRONMENT = $previousEnvironment
    $env:ConnectionStrings__Scheduler = $previousConnection
    Set-Location $previousLocation
}
