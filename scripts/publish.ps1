$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $shell = (Get-Process -Id $PID).Path
    & $shell -NoProfile -File (Join-Path $PSScriptRoot 'verify.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'Verification failed; publish blocked.' }
    $project = Join-Path $root 'src/AfterClean.App/AfterClean.App.csproj'
    if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { throw 'App project missing.' }
    $stamp = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
    $out = Join-Path $root "artifacts/publish/win-x64/$stamp"
    & dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $out
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    $exe = Join-Path $out 'AfterClean.App.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Expected executable missing.' }
    $files = @(Get-ChildItem -LiteralPath $out -File -Recurse)
    if ($files.Count -ne 1) { throw "Expected one file, found: $($files.Name -join ', ')" }
    # The runtime configuration is stored uncompressed inside the exe.
    $content = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($exe))
    if ($content -notmatch '"System.GC.HeapHardLimit": 536870912') { throw 'Heap limit missing.' }
    $content = $null
    $dotnetRoot = Split-Path -Parent (Get-Command dotnet).Source
    Copy-Item -LiteralPath (Join-Path $dotnetRoot 'LICENSE.txt') -Destination (Join-Path $out 'dotnet-LICENSE.txt')
    Copy-Item -LiteralPath (Join-Path $dotnetRoot 'ThirdPartyNotices.txt') -Destination (Join-Path $out 'dotnet-ThirdPartyNotices.txt')
    Copy-Item -LiteralPath (Join-Path $root 'THIRD_PARTY_NOTICES.txt') -Destination $out
    Copy-Item -LiteralPath (Join-Path $root 'docs/USER_GUIDE.md') -Destination $out
    Copy-Item -LiteralPath (Join-Path $root 'docs/USER_GUIDE.en.md') -Destination $out
    # The wizard is built here but never started.
    $iscc = @("$env:LOCALAPPDATA/Programs/Inno Setup 6/ISCC.exe", "${env:ProgramFiles(x86)}/Inno Setup 6/ISCC.exe") |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $iscc) { throw 'Inno Setup 6 is needed to build the setup wizard.' }
    [xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
    $version = ([string]$props.SelectSingleNode('//Version').InnerText).Trim()
    & $iscc /Qp "/DVersion=$version" "/DSource=$out" "/O$out" (Join-Path $root 'scripts/setup/AfterClean.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Building the setup wizard failed.' }
    if (-not (Test-Path -LiteralPath (Join-Path $out 'AfterClean-Setup.exe') -PathType Leaf)) { throw 'Setup wizard missing.' }
    Get-ChildItem -LiteralPath $out -File -Recurse | Sort-Object FullName | ForEach-Object {
        (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash + '  ' + $_.FullName.Substring($out.Length + 1)
    } | Set-Content -LiteralPath "$out.sha256.txt" -Encoding UTF8
    Get-FileHash -LiteralPath $exe -Algorithm SHA256 | Format-List
    Write-Host "Release candidate: $out (manual validation not established by this script)"
} catch { Write-Error -Message $_.Exception.Message -ErrorAction Continue; exit 1 } finally { Pop-Location }
exit 0
