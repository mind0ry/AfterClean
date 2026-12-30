---
name: release-check
description: Check release candidate criteria and publish without installing or changing the host.
disable-model-invocation: true
---
Read docs/RELEASE.md, state/TASKS.md, PROGRESS and REVIEW. Run scripts/verify.ps1; check all acceptance test mappings, independent review and unresolved findings. Run scripts/publish.ps1 only after automated criteria pass. Verify binary exists, hash output, user guide and support limits. If manual Windows tests pending, call it release candidate / manual pending; no installation or live destructive test. Record actual results.
