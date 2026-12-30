# Actual automated gate. Compatible with Windows PowerShell 5.1 / PowerShell 7.
$ErrorActionPreference = 'Stop'
$result = $null
# Ties a result to the exact sources, since there is no commit to refer to.
function Get-SourceHash([string]$folder) {
    $files = Get-ChildItem -LiteralPath @('src', 'tests', 'scripts', 'AfterClean.sln', 'Directory.Build.props').ForEach({ Join-Path $folder $_ }) -File -Recurse |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } | Sort-Object FullName
    $lines = $files | ForEach-Object { $_.FullName.Substring($folder.Length) + ' ' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    $sha = [Security.Cryptography.SHA256]::Create()
    return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($lines -join "`n"))).Replace('-', '')
}
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $solution = Join-Path $root 'AfterClean.sln'
    $testProject = Join-Path $root 'tests/AfterClean.Core.Tests/AfterClean.Core.Tests.csproj'
    $stamp = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
    $result = Join-Path $root "artifacts/verification/$stamp"
    New-Item -ItemType Directory -Path $result -Force | Out-Null
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Missing .NET SDK.' }
    if (-not (Test-Path -LiteralPath $solution -PathType Leaf)) { throw 'Solution missing. Complete T01.' }
    if (-not (Test-Path -LiteralPath $testProject -PathType Leaf)) { throw 'Test project missing.' }
    $sdks = & dotnet --list-sdks
    if ($LASTEXITCODE -ne 0 -or -not ($sdks -match '^10\.')) { throw '.NET 10 SDK required.' }
    $sourceHash = Get-SourceHash $root
    & dotnet build $solution -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $LASTEXITCODE" }
    & dotnet test $testProject -c Release --no-build --logger 'trx' --results-directory $result --nologo
    if ($LASTEXITCODE -ne 0) { throw "Tests failed: $LASTEXITCODE" }
    $trx = @(Get-ChildItem -LiteralPath $result -Filter '*.trx' -File)
    if ($trx.Count -eq 0) { throw 'No fresh TRX results.' }
    $names = @(); $total = 0; $passed = 0; $failed = 0; $executed = 0
    foreach ($file in $trx) {
        [xml]$xml = Get-Content -LiteralPath $file.FullName -Raw
        $c = $xml.SelectSingleNode("//*[local-name()='ResultSummary']/*[local-name()='Counters']")
        if ($null -eq $c) { throw 'Invalid TRX counters.' }
        $names += $xml.SelectNodes("//*[local-name()='UnitTestResult']") | ForEach-Object { $_.testName }
        $total += [int]$c.total; $passed += [int]$c.passed; $failed += [int]$c.failed; $executed += [int]$c.executed
    }
    if ($total -le 0 -or $executed -ne $total -or $passed -ne $total -or $failed -ne 0) { throw "Incomplete/failing tests: total=$total executed=$executed passed=$passed failed=$failed" }
    # Fewer tests must not go unnoticed: every scenario in docs/TEST_PLAN.md needs one by name.
    $ids = @(1..15 | ForEach-Object { 'A{0:00}' -f $_ }) + @(1..8 | ForEach-Object { 'Z{0:00}' -f $_ })
    $missing = @($ids | Where-Object { $id = $_; -not ($names | Where-Object { $_ -match "[._]${id}_" }) })
    if ($missing.Count -gt 0) { throw "No test for: $($missing -join ', ')" }
    if ((Get-SourceHash $root) -ne $sourceHash) { throw 'Sources changed during the run.' }
    # A gate pass demonstrates actual test execution, not complete requirements coverage.
    [ordered]@{ status='PASS'; timestamp=(Get-Date).ToString('o'); total=$total; passed=$passed; failed=$failed; executed=$executed; sourceSha256=$sourceHash; manualWindows='NOT_VERIFIED_BY_THIS_SCRIPT' } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $result 'summary.json') -Encoding UTF8
    Write-Host "PASS: $passed tests. Evidence: $result"
} catch {
    if ($result) { [ordered]@{ status='FAIL'; timestamp=(Get-Date).ToString('o'); reason=$_.Exception.Message } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $result 'summary.json') -Encoding UTF8 }
    Write-Error -Message $_.Exception.Message -ErrorAction Continue; exit 1 } finally { Pop-Location }
exit 0
