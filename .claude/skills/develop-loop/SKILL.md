---
name: develop-loop
description: Implement the AfterClean backlog in bounded plan-build-test-review iterations with persistent evidence.
disable-model-invocation: true
---
# Development loop
1. Read CLAUDE.md, docs, state, git diff/status if available. Confirm worktree scope and tools. If missing SDK or permission, record blocker and stop; do not install tools without approval.
2. Pick first unchecked dependency-ready task from state/TASKS.md. State intended files/tests and completion criteria. Increment iteration in PROGRESS.
3. Write targeted tests and implement minimal cohesive code. Do not weaken existing tests or requirements. Use pure fakes; no real OS mutations for testing.
4. Invoke scripts/verify.ps1, capture output and exit code. On failure identify cause, fix, rerun. Same failure three times => stop with evidence. If required checks cannot run, stop and mark blocked. T01 bootstraps solution before running gate.
5. When touching evidence, identity, permissions, recycle or startup, delegate independent read-only review to safety-reviewer; if delegation unavailable run explicit self-review and label it as such (independence still pending). Ask qa-reviewer at T07. Fix critical/high findings, rerun tests and request re-review. Reviewers do not edit files.
6. Check off task only when its criteria and gate pass; append progress/review and decisions. Start next task if budget allows.
7. Stop on all automatic MVP criteria satisfied, 20 iterations/turns per invocation (whichever earlier), same failure 3 times, external dependency or approval need, or user stop. Never keep retrying blocked tools or approvals. If remaining manual checks, label candidate only.
8. Report actual commands, counts, changed files, outstanding limitations and next step. State files are the handoff across context compaction and new sessions.
