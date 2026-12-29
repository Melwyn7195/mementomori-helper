param(
    [ValidateSet('dev', 'release')]
    [string]$Channel = 'dev',
    [string]$Repository = 'Melwyn7195/mementomori-helper',
    [string]$InstallDir = $PSScriptRoot,
    [int]$Port = 5290,
    [switch]$Force,
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$apiUrl = if ($Channel -eq 'dev') {
    "https://api.github.com/repos/$Repository/releases/tags/dev"
} else {
    "https://api.github.com/repos/$Repository/releases/latest"
}

$headers = @{ 'User-Agent' = 'mementomori-helper-updater' }
Write-Host "Checking $Channel release for $Repository..."
$release = Invoke-RestMethod -Uri $apiUrl -Headers $headers

$asset = $release.assets | Where-Object { $_.name -eq 'MementoMori-win-x64.zip' } | Select-Object -First 1
if (-not $asset) {
    Write-Error "Asset 'MementoMori-win-x64.zip' was not found in release '$($release.tag_name)'."
    exit 1
}

$statePath = Join-Path $InstallDir '.updater-state.json'
$exePath = Join-Path $InstallDir 'MementoMori.Api.exe'
$tagName = [string]$release.tag_name
$assetId = [string]$asset.id
$assetUpdatedAt = [string]$asset.updated_at

if (-not $Force -and (Test-Path -LiteralPath $statePath) -and (Test-Path -LiteralPath $exePath)) {
    try {
        $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
        if ($state.channel -eq $Channel -and
            $state.tag -eq $tagName -and
            [string]$state.assetId -eq $assetId -and
            [string]$state.assetUpdatedAt -eq $assetUpdatedAt) {
            Write-Host "Already up to date ($Channel / $tagName)."
            exit 0
        }
    } catch {
        Write-Warning 'Failed to read .updater-state.json; proceeding with update.'
    }
}

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('mementomori-updater-' + [System.Guid]::NewGuid().ToString('N'))
$zipPath = Join-Path $tempRoot 'MementoMori-win-x64.zip'
$extractDir = Join-Path $tempRoot 'extracted'

try {
    New-Item -ItemType Directory -Path $extractDir -Force | Out-Null
    Write-Host "Downloading $($asset.browser_download_url)..."
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $zipPath -Headers $headers -UseBasicParsing
    Expand-Archive -LiteralPath $zipPath -DestinationPath $extractDir -Force

    $nestedDir = Join-Path $extractDir 'MementoMori-win-x64'
    $sourceDir = $null
    if (Test-Path -LiteralPath (Join-Path $nestedDir 'MementoMori.Api.exe')) {
        $sourceDir = $nestedDir
    } elseif (Test-Path -LiteralPath (Join-Path $extractDir 'MementoMori.Api.exe')) {
        $sourceDir = $extractDir
    } else {
        throw 'MementoMori.Api.exe was not found in the downloaded archive.'
    }

    $normalizedExe = [System.IO.Path]::GetFullPath($exePath)
    $running = @(Get-Process -Name 'MementoMori.Api' -ErrorAction SilentlyContinue | Where-Object {
        try {
            $_.Path -and ([System.IO.Path]::GetFullPath($_.Path) -ieq $normalizedExe)
        } catch {
            $false
        }
    })
    foreach ($proc in $running) {
        Write-Host "Stopping MementoMori.Api.exe (PID $($proc.Id))..."
        Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
        try {
            $proc.WaitForExit(5000) | Out-Null
        } catch {
        }
    }
    if ($running.Count -gt 0) {
        Start-Sleep -Milliseconds 500
    }

    $wwwrootDir = Join-Path $InstallDir 'wwwroot'
    if (Test-Path -LiteralPath $wwwrootDir) {
        Remove-Item -LiteralPath $wwwrootDir -Recurse -Force
    }

    $skipNames = @('appsettings.user.json', 'updater.ps1', '.updater-state.json')
    Get-ChildItem -LiteralPath $sourceDir -Force | ForEach-Object {
        $item = $_
        if ($skipNames -contains $item.Name) {
            return
        }
        if ($item.Name -like '*.db' -or $item.Name -like '*.db-wal' -or $item.Name -like '*.db-shm') {
            return
        }
        $destPath = Join-Path $InstallDir $item.Name
        if ($item.PSIsContainer) {
            Copy-Item -LiteralPath $item.FullName -Destination $InstallDir -Recurse -Force
        } else {
            Copy-Item -LiteralPath $item.FullName -Destination $destPath -Force
        }
    }

    $newState = [ordered]@{
        channel = $Channel
        tag = $tagName
        assetId = $assetId
        assetUpdatedAt = $assetUpdatedAt
        updatedAt = (Get-Date).ToString('o')
    }
    $newState | ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding ASCII
    Write-Host "Updated successfully to $Channel ($tagName)."
} finally {
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (-not $NoStart) {
    $env:ASPNETCORE_URLS = "http://localhost:$Port"
    $env:Game__AutoRequestDelay = '500'
    Write-Host "Starting MementoMori.Api.exe on http://localhost:$Port..."
    Start-Process -FilePath $exePath -WorkingDirectory $InstallDir | Out-Null
}
