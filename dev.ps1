param(
    [switch]$Hmr,
    [int]$Port = 5127,
    [switch]$NoWatchWeb
)

$ErrorActionPreference = 'Stop'

$repoRoot = $PSScriptRoot
$apiProject = Join-Path $repoRoot 'MementoMori.Api'
$webDir = Join-Path $repoRoot 'web'
$viteBin = Join-Path $webDir 'node_modules\vite\bin\vite.js'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error 'dotnet was not found on PATH. Install the .NET SDK and try again.'
    exit 1
}

if (-not $NoWatchWeb) {
    if (-not (Get-Command node -ErrorAction SilentlyContinue)) {
        Write-Error 'node was not found on PATH. Install Node.js or pass -NoWatchWeb.'
        exit 1
    }
    if (-not (Test-Path -LiteralPath $viteBin)) {
        Write-Error "Vite was not found at '$viteBin'. Run 'npm install' in '$webDir' first."
        exit 1
    }
}

$existingConn = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
if ($existingConn) {
    Write-Error "Port $Port is already in use by PID $($existingConn.OwningProcess). Stop that process or pass -Port <port>."
    exit 1
}

$env:DOTNET_WATCH_RESTART_ON_RUDE_EDIT = 'true'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = "http://localhost:$Port"

$viteProc = $null
try {
    if (-not $NoWatchWeb) {
        if ($Hmr) {
            if ($Port -ne 5127) {
                $env:VITE_API_URL = "http://localhost:$Port"
            }
            $viteArgs = @($viteBin, '--port', '5173')
        } else {
            $viteArgs = @($viteBin, 'build', '--watch', '--outDir', '../MementoMori.Api/wwwroot', '--emptyOutDir')
        }

        $viteProc = Start-Process -FilePath 'node' -ArgumentList $viteArgs -WorkingDirectory $webDir -NoNewWindow -PassThru
    }

    Write-Host "API/Web URL: http://localhost:$Port"
    if ($Hmr -and -not $NoWatchWeb) {
        Write-Host 'Vite HMR URL: http://localhost:5173'
    }

    & dotnet watch run --project $apiProject --non-interactive --no-launch-profile
    exit $LASTEXITCODE
} finally {
    if ($viteProc -and -not $viteProc.HasExited) {
        Stop-Process -Id $viteProc.Id -Force -ErrorAction SilentlyContinue
    }
}
