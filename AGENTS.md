# AGENTS.md — DiskChecker development contract

Applies to the entire repository. Read this file, [IMPLEMENTATION_PLAN.md](IMPLEMENTATION_PLAN.md) (active section first), [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md) and any relevant project-level IMPLEMENTATION_STATUS.md. Check live git/PR/CI state before work. These instructions are tool-independent (Codex, Copilot, Goose, other agents or human contributors).

## Working agreement

- **Test First:** understand the existing implementation and reproduce the problem; write a focused regression/acceptance test first (xUnit + NSubstitute where appropriate). Run RED when possible, make the smallest implementation GREEN, refactor only when justified, then run targeted and full tests. For UI work test actual binding/command behavior and persistence, not just static markup; include visual/manual acceptance where needed. Never weaken or remove a failing test merely to get green. No fake functionality.
- Work in bounded, coherent slices. Reuse existing services/models; avoid duplicate systems, unrelated refactors, new dependencies or broad feature creep. Keep dependencies permissively licensed. Preserve backwards compatibility and existing data. Explain unavoidable choices and limitations. Document public APIs with XML comments.
- Use English for code, plans, documentation and commit messages; maintainer conversation may be Czech. UI/report localization remains separate, maintain CS/EN and graceful fallbacks. Keep accessibility and predictable UX, user-configurable appearance rather than forced colors.
- Before changes inspect working tree, branch, open PRs, tests and scoped status. Do not overwrite another agent's uncommitted changes or stale PR over current master. Use a focused branch and PR; no force pushes, history rewrites, or release/tag without authorization. Review CI and comments for the exact current SHA, fix actual findings, verify mergeability; only merge after gates and authorized workflow. Check post-merge CI. Documentation-only handoffs may be committed as explicitly requested by maintainer.

## Measurement exclusivity (maintainer decision 2026-12-01)

- DiskChecker 1.x is single-run per machine, across Avalonia and TUI, users and login sessions. Acquire the same OS-backed lock before normal startup, database initialization, device enumeration or measurement. Refuse a second instance with a clear message; never activate a second measurement engine. Keep the lock for the entire application lifetime, release on shutdown/crash. Help/version-only TUI commands are exempt. Future front ends must coordinate with the same guard; remote/web architecture must not introduce concurrent local measurement engines without explicit maintainer approval.
- While exclusive startup is held, recovery files are disposable test artifacts, not original user data. Do not invent importable records; allow explicitly confirmed deletion of damaged/incomplete leftovers or save them outside scanned storage, retaining originals if export fails. Ignore/close leaves files untouched. Never touch committed telemetry, DB/WAL, backups, certificates or physical disks during this cleanup.

## Disk safety (non-negotiable)

- Never perform destructive I/O, formatting, partition changes, restore, or raw-disk experiments on real hardware autonomously. Use synthetic data, mocks, isolated temporary files/DBs. Physical tests require maintainer authorization, confirmed disposable target and independent safety checks.
- Do not bypass identity, system-disk, disk-lock, capacity, backup/restore or confirmation guards. Fail closed on missing, stale or mismatched identity. Compare like-for-like fresh SMART/OS data; preserve cancellation and safe recovery semantics. Never treat a device path as a stable physical identity.
- Preserve user data and recovery artifacts; no automatic deletion/cleanup, destructive retry/resume or production DB writes in tests. Bound sample loading, chart downsampling, memory and temp space; no fabricated data, graphs, grades, success or missing-value zeros. Keep each certificate tied to the exact measurement, including correct SMART baseline/deltas. A clean current test is not a guarantee of lifetime.
- Never commit actual serial numbers, WWNs, credentials, personal information or production data to public repo, logs, screenshots or test fixtures. Use synthetic identifiers; any later online export must exclude identifying information. Respect project licensing and privacy.

## Verification and handoff

- Use repository-supported .NET SDK and current CI commands; start with `dotnet build DiskChecker.slnx` and targeted/full `dotnet test` according to current projects/workflows. Check actual logs and exit codes; if runner differs, document exact fallback (older environment notes in plan are historical). Do not use production settings/db; isolated temp HOME if needed. Run Windows/Linux CI, installer checks and manual acceptance as applicable. No claim that a build, CI, or a mocked test proves real-disk operation.
- Keep root IMPLEMENTATION_PLAN.md current with ordered tasks and acceptance criteria; root IMPLEMENTATION_STATUS.md records implemented vs verified vs pending, exact commits/PRs/CI, test results/skips, blockers, decisions, remaining next steps. Update relevant scoped status. Preserve historical notes. Do not check off unverified work. At each stopping point leave a concrete next action so a new agent needs no prior chat context.
- Current priority: first final Avalonia 1.0, test-first release hardening and approved chart accessibility. Then TUI 1.0, then web 2.0. Do not publish without maintainer approval.

A sufficient handoff prompt is: **Follow AGENTS.md, IMPLEMENTATION_PLAN.md and IMPLEMENTATION_STATUS.md. Continue from the first unfinished task and update the status with evidence.**

## Cross-project continuation (owner direction 2026-12-14)

- Read [DevelopmentHandoff.md](DevelopmentHandoff.md) as well as root plan/status; a generic instruction to continue authorizes the next dependency-ready approved slice, not new scope, privileged hardware tests or release. Commit and push completed verified slices; update handoff with exact evidence, blockers and next action. GitHub is the durable source of truth. Communicate respectfully with colleagues and agents; acknowledge actual contributions and well-supported blockers, challenge with evidence, never fabricate praise or success.
- [CopyMe](https://github.com/afrowaveltd/CopyMe) is the independent upstream migration/rescue engine; DiskChecker is downstream only. Read its plan/status/handoff before touching the integration contract. Pin accepted versions; no circular dependency or duplicate engines. Coordinate ownership and shared fixtures. Give integrated third-party tools visible attribution with verified author/project link and preserve licenses.
- The current release amendment in IMPLEMENTATION_PLAN.md adds DC-B and DC-CM gates before Avalonia 1.0. It does not erase existing A0–A4 obligations. Never mark partial rescue as a lossless backup or use it to authorize destructive tests.

- Rescue extension: CopyMe owns boot media, driver discovery/import and Windows PE fallback. Finish verified upstream before integration; independent backup safety fixes remain actionable. No new RC/MCP or runtime AI dependency.
