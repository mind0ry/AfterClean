---
name: safety-review
description: Request independent review of fail-closed install correlation, file identity and recycle behavior.
disable-model-invocation: true
---
Delegate to safety-reviewer, passing changed files and docs/SAFETY.md and DETECTION.md. Require file/line findings and concrete negative test scenarios. If subagent unavailable, label self-review only. Append result to state/REVIEW.md; repair critical/high issues, rerun verify and re-review. Never mark actual Windows tests as done without user-provided evidence.
