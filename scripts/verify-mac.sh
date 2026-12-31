#!/bin/zsh
# Automated gate for the macOS app. Uses temporary folders and a pretended Trash only.
# scripts/verify.ps1 on Windows stays the gate for the Windows app; here it is only compiled.
set -euo pipefail
cd "${0:A:h}/.."
out="artifacts/verification-mac/$(date +%Y%m%d-%H%M%S)-$$"
mkdir -p "$out"
trap '[[ -f $out/summary.json ]] || echo "{\"status\":\"FAIL\"}" > "$out/summary.json"' EXIT

hash_sources() {
    find src tests scripts AfterClean.sln Directory.Build.props -type f -not -path '*/bin/*' -not -path '*/obj/*' -not -name .DS_Store \
        | LC_ALL=C sort | tr '\n' '\0' | xargs -0 shasum -a 256 | shasum -a 256 | cut -d' ' -f1
}

before=$(hash_sources)
# One after the other: they share the output folders of AfterClean.Core.
dotnet build AfterClean.sln -c Release --nologo -p:EnableWindowsTargeting=true
dotnet build tests/AfterClean.Mac.Tests -c Release --nologo

swiftc -swift-version 5 -target arm64-apple-macos14.0 -warnings-as-errors -typecheck -parse-as-library \
    src/AfterClean.Mac/Ui/AfterCleanUi.swift & ui=$!
dotnet test tests/AfterClean.Mac.Tests -c Release --no-build --nologo --logger 'trx;LogFileName=tests.trx' --results-directory "$out" & tests=$!
failed=0
wait $ui || failed=1
wait $tests || failed=1
(( failed == 0 )) || { echo "FAIL" >&2; exit 1; }

counters=$(grep -o '<Counters [^>]*>' "$out/tests.trx")
count() { sed -E "s/.* $1=\"([0-9]+)\".*/\1/" <<< "$counters"; }
total=$(count total); passed=$(count passed)
(( total > 0 && passed == total )) || { echo "Incomplete tests: $counters" >&2; exit 1; }
[[ $(hash_sources) == "$before" ]] || { echo "Sources changed during the run." >&2; exit 1; }
echo "{\"status\":\"PASS\",\"total\":$total,\"passed\":$passed,\"sourceSha256\":\"$before\",\"windowsTests\":\"COMPILED_NOT_RUN\",\"manualMac\":\"NOT_VERIFIED_BY_THIS_SCRIPT\"}" > "$out/summary.json"
echo "PASS: $passed tests. Evidence: $out"
