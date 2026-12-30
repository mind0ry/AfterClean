---
name: verify-project
description: Run the real Release build and xUnit test gate and report measured results.
disable-model-invocation: true
---
Run from root `powershell -NoProfile -File ./scripts/verify.ps1` (or pwsh if installed). Inspect exit status and fresh TRX in artifacts/verification. Do not claim pass if scripts/SDK/solution missing, tests zero, skipped, or error. Map tests to docs/TEST_PLAN.md, report gaps separately; script cannot prove coverage by counts. Update state/PROGRESS.md with exact command and result. On failure identify first causal error. Do not mutate the machine or weaken gate.
