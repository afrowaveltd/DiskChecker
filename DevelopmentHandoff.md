# Upstream rescue coordination — 2026-12-14

Owner prefers finishing CopyMe before integration. Read upstream [rescue design](https://github.com/afrowaveltd/CopyMe/blob/main/docs/RESCUE_ENVIRONMENT.md) and CM-09–19. Do not start downstream implementation against an unverified API; independent DC-B01–03 remain actionable. Preserve optional future external research interfaces without adding RC/MCP dependencies. No physical operations or release authorized.

---

# Development handoff — 2026-12-14

Read AGENTS.md, IMPLEMENTATION_PLAN.md (new cross-project amendment first), IMPLEMENTATION_STATUS.md and relevant scoped status. The owner wants RC-style agents continuing approved tasks without repeated prompts.

Baseline master 6429e2c7c0a8d017e55d263c6b4158342e19cbe5: PR #53 merged, exact PR-head four workflows green; owner testing USB recovery, physical acceptance pending. First DiskChecker agent: DC-B01 reproduce native Windows VHDX attach defect with synthetic image, record error and RED, fix smallest confirmed defect; then DC-B02/03. If no Windows runner, use independent QEMU/synthetic tests and record native gate pending. Never write to real devices autonomously. Existing A0–A4 obligations remain; independent non-overlapping work may continue.

Parallel CopyMe agent: https://github.com/afrowaveltd/CopyMe/blob/main/DevelopmentHandoff.md ; start CM-01 baseline/audit, then CM-02. Coordinate DC-CM01/CM-05 shared API and fixture contract before implementing common engine. CopyMe never depends on DiskChecker. No integration until upstream capability is verified and pinned; no claims of bootability or lossless partial rescue.

At each slice, commit/push and record exact SHA, PR, commands/results, skips, CI, blockers and next dependency-ready step; preserve previous history. No final release without owner approval. Planning only: no tests rerun, no code or hardware changed.

## TUI icon handoff (2026-12-17)

The isolated code and asset change is `b4399794` on `feat/tui-green-app-icon`. Keep the parallel TUI changes when integrating. Verify the green icon on the published Windows `dcheck.exe` next to the yellow desktop executable. Terminal hosts can supply their own tab icons.
