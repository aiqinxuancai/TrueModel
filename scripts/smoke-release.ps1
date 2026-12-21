param(
    [Parameter(Mandatory)][ValidateSet('win-x64', 'osx-x64', 'osx-arm64')][string]$Rid,
    [string]$WindowsProjectBuildDirectory
)
$ErrorActionPreference = 'Stop'

function Assert-WindowsGuiExecutable([string]$Path) {
    $resolvedPath = (Resolve-Path -LiteralPath $Path).Path
    $reader = [System.IO.BinaryReader]::new([System.IO.File]::OpenRead($resolvedPath))
    try {
        $reader.BaseStream.Position = 0x3c
        $peOffset = $reader.ReadInt32()
        $reader.BaseStream.Position = $peOffset + 24 + 68
        if ($reader.ReadUInt16() -ne 2) { throw "Expected a Windows GUI executable that launches without a console window ($resolvedPath)" }
    } finally { $reader.Dispose() }
}

if ($WindowsProjectBuildDirectory) {
    Assert-WindowsGuiExecutable (Join-Path $WindowsProjectBuildDirectory 'TrueModel.exe')
    $runtimeConfigPath = Join-Path $WindowsProjectBuildDirectory 'TrueModel.runtimeconfig.json'
    $runtimeConfig = Get-Content -LiteralPath $runtimeConfigPath -Raw | ConvertFrom-Json
    $desktopDefault = $runtimeConfig.runtimeOptions.configProperties.'TrueModel.Desktop'
    if ($desktopDefault -isnot [bool] -or !$desktopDefault) { throw "Expected desktop mode enabled by default ($runtimeConfigPath)" }
    Write-Output 'Verified default Windows project build uses the GUI subsystem and enables desktop mode.'
}

$archive = (Resolve-Path (Join-Path $PSScriptRoot "../artifacts/TrueModel-$Rid.zip")).Path
$expectedHash = ((Get-Content -LiteralPath "$archive.sha256" -Raw) -split '\s+')[0]
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ine $expectedHash) { throw 'Archive checksum mismatch' }
$tempBase = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$workspace = Join-Path $tempBase ('truemodel-smoke-' + [guid]::NewGuid())
$unpacked = Join-Path $workspace 'unpacked'
$isolated = Join-Path $workspace 'isolated'
$data = Join-Path $workspace 'data'
New-Item -ItemType Directory -Path $unpacked, $isolated, $data | Out-Null
if ($IsWindows) {
    Expand-Archive -LiteralPath $archive -DestinationPath $unpacked
} else {
    & ditto -x -k $archive $unpacked
    if ($LASTEXITCODE -ne 0) { throw 'Archive extraction failed' }
}
$executableName = if ($IsWindows) { 'TrueModel.exe' } else { 'TrueModel' }
$executables = @(Get-ChildItem -LiteralPath $unpacked -Filter $executableName -Recurse -File)
if ($executables.Count -ne 1) { throw 'Expected exactly one application executable in the archive' }
if ($IsWindows) {
    Assert-WindowsGuiExecutable $executables[0].FullName
} else {
    foreach ($file in @($executables[0].FullName, (Join-Path $executables[0].DirectoryName 'Start TrueModel.command'))) {
        & /bin/test -x $file
        if ($LASTEXITCODE -ne 0) { throw "Executable permissions missing: $file" }
    }
}
# Only copy the executable, so missing bundled assets or native libraries fail here.
Copy-Item -LiteralPath $executables[0].FullName -Destination $isolated
$executable = Join-Path $isolated $executableName
$environmentNames = @('DataDirectory', 'Desktop__Enabled', 'Desktop__OpenBrowser', 'Admin__Username', 'Admin__Password', 'Admin__RequirePassword', 'ConnectionStrings__Default', 'DOTNET_BUNDLE_EXTRACT_BASE_DIR', 'Kestrel__Endpoints__Http__Url')
$originalEnvironment = @{}
foreach ($name in $environmentNames) { $originalEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$occupiedListener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$success = $false
try {
    foreach ($name in $environmentNames) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
    $env:DataDirectory = $data
    $env:Desktop__OpenBrowser = 'false'
    $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $workspace 'bundle'
    $occupiedListener.Start()
    $occupiedUrl = "http://127.0.0.1:$($occupiedListener.LocalEndpoint.Port)"
    $env:Kestrel__Endpoints__Http__Url = $occupiedUrl
    for ($iteration = 0; $iteration -lt 2; $iteration++) {
        $log = Join-Path $data "stdout-$iteration.log"
        $err = Join-Path $data "stderr-$iteration.log"
        $parameters = @{ FilePath = $executable; WorkingDirectory = $data; RedirectStandardOutput = $log; RedirectStandardError = $err; PassThru = $true }
        if ($IsWindows) { $parameters['WindowStyle'] = 'Hidden' }
        $process = Start-Process @parameters
        try {
            $url = $null
            for ($attempt = 0; $attempt -lt 100; $attempt++) {
                $process.Refresh()
                if ($process.HasExited) { throw 'Application exited during startup' }
                # Read via a single shared FileStream pass: Get-Content -Raw can yield an array on a growing log,
                # in which case PowerShell -match filters without populating $Matches.
                $text = ''
                if (Test-Path -LiteralPath $log) {
                    try {
                        $stream = [System.IO.File]::Open($log, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
                        try {
                            $reader = [System.IO.StreamReader]::new($stream)
                            try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
                        } finally { $stream.Dispose() }
                    } catch [System.IO.IOException] { }
                }
                $match = [regex]::Match($text, 'Now listening on: (http://127\.0\.0\.1:\d+)')
                if ($match.Success) { $url = $match.Groups[1].Value; break }
                Start-Sleep -Milliseconds 300
            }
            if (!$url) { throw 'No loopback listener found' }
            if ($url -eq $occupiedUrl) { throw "Expected desktop mode to use a different port from the occupied endpoint $occupiedUrl" }
            if ((Invoke-RestMethod "$url/health" -TimeoutSec 10).status -ne 'ok') { throw 'Health check failed' }
            if ((Invoke-WebRequest $url -TimeoutSec 10).Content -notmatch 'https://github.com/aiqinxuancai/TrueModel') { throw 'Homepage GitHub link missing' }
            foreach ($asset in @('/app.css', '/app.js', '/vendor/lucide.min.js', '/favicon.ico')) {
                if ((Invoke-WebRequest "$url$asset" -TimeoutSec 10).RawContentLength -eq 0) { throw "Bundled asset missing: $asset" }
            }
            $session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
            $sessionInfo = Invoke-RestMethod "$url/api/session" -WebSession $session
            if ($sessionInfo.passwordRequired -ne $false -or !$sessionInfo.token) { throw 'Expected a passwordless session with a CSRF token' }
            $headers = @{ 'X-CSRF-TOKEN' = $sessionInfo.token }
            if ($iteration -eq 0) {
                Invoke-RestMethod "$url/api/settings" -Method Put -WebSession $session -Headers $headers -ContentType 'application/json' -Body '{"challengeCount":6,"intervalMinutes":0,"maxConcurrency":2,"timeoutSeconds":240}' | Out-Null
                $site = Invoke-RestMethod "$url/api/sites" -Method Post -WebSession $session -Headers $headers -ContentType 'application/json' -Body '{"name":"Smoke site","baseUrl":"https://example.test/v1"}'
                $key = Invoke-RestMethod "$url/api/sites/$($site.id)/keys" -Method Post -WebSession $session -Headers $headers -ContentType 'application/json' -Body '{"name":"Smoke key","value":"smoke-placeholder"}'
                Invoke-RestMethod "$url/api/keys/$($key.id)/models" -Method Post -WebSession $session -Headers $headers -ContentType 'application/json' -Body '{"name":"smoke-model"}' | Out-Null
            }
            if ((Invoke-RestMethod "$url/api/settings" -WebSession $session).challengeCount -ne 6) { throw 'Challenge count did not persist' }
            $sites = @(Invoke-RestMethod "$url/api/sites" -WebSession $session)
            if ($sites.Count -ne 1 -or $sites[0].keys[0].models[0].name -ne 'smoke-model') { throw 'Site, key or model did not persist' }
            $banks = @(Invoke-RestMethod "$url/api/banks" -WebSession $session)
            if ($banks.Count -ne 1 -or !$banks[0].active) { throw 'Bundled fingerprint bank missing' }
            if (!(Test-Path (Join-Path $data 'truemodel.db'))) { throw 'SQLite missing' }
        } catch {
            Get-Content -LiteralPath $log, $err -ErrorAction SilentlyContinue | Write-Host
            throw
        } finally {
            if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
            $process.Dispose()
        }
    }
    $success = $true
} finally {
    $occupiedListener.Stop()
    foreach ($name in $environmentNames) {
        if ($null -eq $originalEnvironment[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($name, $originalEnvironment[$name], 'Process') }
    }
    if ($success) {
        $resolvedWorkspace = (Resolve-Path -LiteralPath $workspace).Path
        if (!$resolvedWorkspace.StartsWith($tempBase, [StringComparison]::OrdinalIgnoreCase) -or (Split-Path $resolvedWorkspace -Leaf) -notlike 'truemodel-smoke-*') { throw 'Unexpected smoke-test directory' }
        Remove-Item -LiteralPath $resolvedWorkspace -Recurse -Force
    } else {
        Write-Host "Smoke-test files retained at $workspace"
    }
}
Write-Output 'Verified archive checksum, isolated passwordless startup on a free port with an occupied Kestrel endpoint, bundled assets and fingerprint bank, and settings/site/key/model persistence after restart.'
