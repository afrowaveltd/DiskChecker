# CopyMe rescue dependency clarification — 2026-12-14

Owner direction: finish CopyMe first, including its supported offline system-disk rescue workflows, then integrate its verified pinned library into DiskChecker. Independent DC-B01–03 VHDX and restoration safety corrections may proceed now. Upstream [plan](https://github.com/afrowaveltd/CopyMe/blob/main/IMPLEMENTATION_PLAN.md) and [rescue design](https://github.com/afrowaveltd/CopyMe/blob/main/docs/RESCUE_ENVIRONMENT.md) add CM-09–19: Linux-first bootable USB, UEFI/BIOS, broad hardware drivers/import, portable image/journal, Windows PE acquisition fallback and end-to-end acceptance. CM-17 firmware access is exploratory, not a mandatory capability. Do not duplicate the rescue environment or driver engine inside DiskChecker. DC-CM01 contract coordination can proceed; DC-CM02 integration waits for relevant verified upstream gates including CM-19. No runtime AI/MCP or RCommander dependency is introduced; future external driver research may use optional versioned inventory/catalog contracts only. Existing A0–A4 and DC-B/DC-CM gates remain in force.

---

# Active cross-project release amendment — 2026-12-14 (owner direction)

The owner expands Avalonia 1.0 acceptance to include safe backup/restore and intelligent disk migration/rescue using [CopyMe](https://github.com/afrowaveltd/CopyMe). This narrow scope amendment supersedes the older feature freeze only for this work; existing A0–A4 gates and Avalonia → TUI → web 2.0 release order remain. No release authorization. CopyMe remains independently usable and does not depend on DiskChecker; DiskChecker consumes a pinned, verified upstream capability, with no circular dependency. See [CopyMe plan](https://github.com/afrowaveltd/CopyMe/blob/main/IMPLEMENTATION_PLAN.md) and [handoff](https://github.com/afrowaveltd/CopyMe/blob/main/DevelopmentHandoff.md).

## Dependency-ready safety and integration queue
- [ ] DC-B01 VHDX audit/regressions (start now): reproduce Windows native attach failure on synthetic fixtures, capture exact error; verify MS-VHDX metadata, CRC, both headers/region tables, BAT boundaries, virtual length and source logical/physical sectors. Test native read-only Windows attach and independent QEMU decoding, exact payload hashes, GPT/MBR, 512n/512e/4Kn and non-MiB-aligned sizes; reject unsupported geometry. Remove obsolete writer only after usage audit.
- [ ] DC-B02 Backup gate: ordinary backup and safe destructive workflow must distinguish incomplete, structural, hash-verified and OS-attach-verified images. Durable flush and manifest with exact SHA-256, full length and unreadable ranges; retain incomplete artifacts; strict safe test blocks on any unreadable bytes, unavailable independent verification, failed attach/detach or identity mismatch. Read-only virtual disk size and payload must match source; avoid duplicate disk identifier automount conflicts. Require consistent source snapshot/quiescence or refuse. No destructive operation before verified backup on independent storage. Synthetic tests first.
- [ ] DC-B03 Restore gate: revalidate immutable backup identity, geometry, full hash and availability immediately before restore, including emergency restoration; pin validated source/target handles and prevent self-overwrite or restoring to backing storage/system disk. Exact EOF/length and durable flush, readback hash; fail closed on unknown capacity. Partial/truncated recovery is explicitly partial, never fully verified. Preserve backup and recovery journal on any failure. Safe-test completion only after verified restoration. Test replacement, corruption, interruption, disconnect, cancellation and target reassignment. Legacy image diagnostics/reconstruction only into new files, never guess offsets or modify original.
- [ ] DC-CM01 Agree upstream API/image contract with CopyMe CM-01/05/07: ownership, versioning, geometry, capabilities, progress, cancellation, journals, error and verification semantics. Existing VHDX fixes can proceed independently; converge one shared engine, no duplicate forks. Pin known accepted package/revision; no dependency on moving branch.
- [ ] DC-CM02 Avalonia integration after upstream gates: expose read-only rescue, dry-run intelligent migration and transfer to smaller compatible disks; explicit plan, target confirmation, capacity and identity checks, independent verification, resume and truthful partial outcomes. Preserve original, never shrink/repair failing media; prefer working image before filesystem reconstruction. Support only demonstrated Windows/Linux features; hide or clearly disable unavailable capabilities. CS/EN, accessibility, single-operation guard shared with CopyMe where concurrent access is possible. TUI parity follows Avalonia release, no separate business engine.
- [ ] DC-CM03 Acceptance: synthetic and VM tests, independent native VHDX mount/restore, actual boot and file/metadata checks for migration, owner-authorized disposable physical disks, interrupted USB recovery and safe-test restoration. Record exact upstream and downstream SHAs, CI, skips and physical evidence. All previous A0–A4 release gates still apply.

Agents may tackle DC-B01–03 and CopyMe CM-01/02 in parallel with disjoint ownership; coordinate shared contract before changing APIs. Existing chart/accessibility work is not discarded. No autonomous physical destructive tests or release.

---

# Active implementation plan — Avalonia 1.0.0 (2026-12-01)

This section supersedes older plans below where they conflict. Read [AGENTS.md](AGENTS.md) and [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md) before touching code. The older sections are historical evidence, not a backlog to replay.

## Audit remediation queue (2026-12-15)

An independent whole-codebase audit is recorded in [docs/AUDIT_2026-12-15_CS.md](docs/AUDIT_2026-12-15_CS.md). P0 safety/identity items below take precedence over feature slices (A1) until verified and fixed. Every item follows RED → GREEN → REFACTOR with synthetic tests/fixtures; no destructive tests on real physical disks. Decisions: PostgreSQL and SQL Server support remains planned (AUD-P1-03 — document gaps and complete with migrations, provider-neutral SQL and CI integration tests, do not hide/remove the feature); a grade reduced by `ApplyGradeCeilings` is explained transparently rather than by changing the measured score (AUD-P2-01).

- [x] **AUD-P0-01 — Linux system-disk resolution (fail-closed).** Resolve the root mount source through the inverse `lsblk -J -s` stack (partitions, LVM, mdraid, dm-crypt, btrfs) to whole physical disks; mark all backing disks; when unknown/ambiguous protect all detected physical disks and log, never guess by name/index. Acceptance: regression tests for partition, LVM, mdraid and unresolved stacks; no path/index heuristic. (Implemented; `LinuxSystemDiskProtectionTests` green.)
- [x] **AUD-P0-02 — Windows system-disk detection without `C:` hardcode.** Resolve `%SystemDrive%` via OS/partition mapping, use one source of truth (`CoreDriveInfo.IsSystemDisk`), remove SmartCheckViewModel's digit heuristic; ambiguous result fails closed. Acceptance: parser/mapping tests and SmartCheck uses detection flag. (Implemented; `WindowsSystemDiskDetectionTests` green.)
- [x] **AUD-P0-03 — Windows `FindNewVolumeAsync` cross-disk format guard.** Remove or strictly scope the diskpart fallback to `diskNumber`; refuse ambiguous volume; revalidate before `format.com`. Acceptance: regression test that an unrelated RAW volume is never returned/formatted. (Implemented; `WindowsVolumeFormatGuardTests` green.)
- [x] **AUD-P0-04 — Linux sanitization unmount, path and exclusive-open safety.** Parse `findmnt` in C# and unmount via `ArgumentList`; `NormalizeDevicePath` only accepts `/dev/...` and fails closed otherwise; open exclusively (`O_EXCL`/mount check) and verify fresh identity before writing. Acceptance: tests for pipe-free unmount parsing, rejected guessed paths, mounted/exclusive refusal; no shell pipes. (Implemented: procfs unmount/swapoff, strict path validation, `O_EXCL`/mount refusal, and `VerifyExpectedTargetAsync` fresh OS/SMART identity vs confirmed `SanitizationTargetIdentity` before/after unmount and before partition; `LinuxSanitizationSafetyTests` + `LinuxTargetIdentityTests` + `SafeSanitizationPassTests` green. Callers Avalonia/TUI forward confirmed identity.)
- [x] **AUD-P0-05 — `SeekTestExecutor` timeout must not free buffer/handle under running native I/O.** Never free `alignedBuffer`/dispose handle while a timed-out native read may still run; do not start next seek until previous I/O finishes; cancellation semantics preserved. Acceptance: regression test of timeout/drain ordering (synthetic/fake I/O), no orphaned task touching freed memory. (Implemented; `SeekIoDrainTests` + seek tests green.)
- [x] **AUD-P0-06 — Unified disk lock/identity matching.** Replace digit-extraction matching in `SettingsService`, `DiskSelectionViewModel`, `SurfaceTestViewModel` with shared identity resolver (`SERIAL:` normalized or exact normalized path); locks use stable identity when available; no `PhysicalDrive0` default lock on Linux. Acceptance: tests for serials containing digits, cross-family paths, path renumbering. (Implemented; `DiskLockIdentityTests`, guard/settings/TUI lock tests green; TUI helper also unified.)
- [x] **AUD-P0-07 — Windows initial handle identity fail-closed.** When native media serial/descriptor and fresh SMART are available, verify match before first write; mismatch refuses operation; unavailable identity refuses or requires explicit recorded confirmation. Acceptance: regression tests for match/mismatch/unavailable before `WriteZerosAsync`. (Implemented; `WindowsInitialIdentityTests` + existing USB identity tests green. Linux side tracked in AUD-P0-04.)
- [ ] **AUD-P0-08 — Linux privilege separation and credential protection.** Do not interpolate `SUDO_USER` into `/bin/bash -c`; use `getent` with `ArgumentList` and timeout. Encrypt SMTP password at rest (DPAPI/keyring) and keep credentials out of backups/exports. Document and incrementally implement unprivileged GUI + narrow privileged helper for raw I/O. Acceptance: tests for shell-safe sudo lookup, credential storage/backup exclusion; architecture plan recorded. (Progress: shell-safe `/etc/passwd` resolver; backups scrub SMTP password + settings credentials; secrets at-rest via Windows DPAPI / Linux Secret Service with legacy migration and fail-closed unavailable errors (`SecretProtectorTests`, `EmailSettingsSecretStorageTests`, `SettingsSecretStorageTests`); privilege-separation plan in `docs/PRIVILEGE_SEPARATION_PLAN_CS.md`. Remaining: privilege separation stages 1–3 — new `DiskChecker.Platform.Linux` assembly, D-Bus/polkit helper + IPC client, unprivileged GUI/read-only fallback; Linux GUI still requires euid 0 until verified on a real Linux D-Bus/polkit environment.)
- [x] **AUD-P1-01 — Shared scoring/grading.** (Progress: shared Core scoring implemented for seek, safe destructive, surface, absolute; TUI delegates; golden/parity tests green. Remaining: TUI SafeDestructive persistence through shared Application service.) Move seek, safe-destructive, surface and absolute scoring/grading into shared Core/Application services used by Avalonia and TUI; golden tests for identical inputs; TUI SafeDestructive persistence through shared Application service. (Progress 2026-12-17: `SafeDestructiveResultPersistenceService` now owns the card→session→base certificate→configured certificate→save pipeline; classic TUI `SafeDestructiveScreen` resolves it from DI instead of calling repository/generator directly; `SafeDestructiveResultPersistenceServiceTests` 2/2 verify ordered persistence, linkage and failure injection; Avalonia and TUI hosts register the scoped service.)
- [x] **AUD-P1-02 — Analysis performance.** Repository count/projection queries for summaries; avoid loading full SQLite telemetry when binary archive exists; pass cancellation tokens. Acceptance: repository tests prove bounded/count-only reads. (Implemented for summaries and archive-first telemetry path; service call tests green, EF repositories use `CountAsync`; full UI workspace still loads summaries per card sequentially — projection/grouping can be added later.)
- [ ] **AUD-P1-03 — PostgreSQL/SQL Server completion (keep planned).** Replace `EnsureCreated` + SQLite-only patcher with EF Core migrations; remove SQLite-specific raw SQL (`LIMIT`) from repository paths; add PostgreSQL and SQL Server integration tests in CI; document supported providers/limitations until complete. Progress 2026-12-17: initial provider-neutral EF Core migration (`InitialCreate`, stripped of SQLite types/annotations) added; `DatabaseSchemaInitializer` runs `MigrateAsync` on Avalonia/TUI startup with legacy SQLite baseline; downsampled telemetry SQL uses `DatabaseProviderConfiguration.RowLimitClause` (`LIMIT` vs `OFFSET/FETCH`), legacy PRAGMA probes skipped on non-SQLite; non-SQLite write preflight performs rollback-only create+insert probe; tests cover fresh/legacy SQLite migrations and generated PostgreSQL/SQL Server scripts (`DatabaseSchemaInitializerTests`, `ProviderNeutralSqlTests`, 8/8), docs `docs/DATABASE_PROVIDERS_CS.md`. Remaining: live PostgreSQL/SQL Server integration tests in CI, server-native backup limitation, home validation with LocalDB/PostgreSQL. Progress 2026-12-17 (integration harness): `DatabaseProviderIntegrationTests` added (skip unless `DISKCHECKER_TEST_POSTGRES`/`DISKCHECKER_TEST_SQLSERVER` set; live migration twice idempotently, synthetic DiskCard CRUD + cleanup, `DatabaseWritePreflight.CheckAsync` transactional probe; SQL Server creates the named disposable test DB via `master` if missing). New GitHub Actions workflow `.github/workflows/database-provider-tests.yml` provisions `postgres:16` + `mcr.microsoft.com/mssql/server:2022-latest` service containers and runs only the integration tests; local suite skips 2/2. CI/live execution still pending (not run here).
- [x] **AUD-P1-04 — Localization of shared layers, emails and reports.** (Done in audit scope: `QualityCalculator` warning + `TestAnalysisDataService` SMART notes/summary, `TestCompletionNotificationService` status/subject/HTML body, `ReportGenerationService` terminal reports, legacy `TestReportAnalysisService`, completion e-mails honoring `ReportLanguage` without changing UI locale, and `AnalysisViewModel`/`SafeDestructiveTestViewModel` statuses/details localized with cs/en keys and Czech fallback; tests `SharedLayerLocalizationTests`, `CompletionEmailLocalizationTests`, `ReportLocalizationTests`, `AnalysisReportLocalizationTests`, `EnglishLocaleLeakageTests`, `TuiLocaleServiceTests`. Note: other Avalonia ViewModels outside audit evidence still contain legacy hardcoded Czech status strings — tracked as follow-up UI localization sweep, see AUD-P2.)
- [x] **AUD-P1-05 — Persistence consistency.** (Progress: atomic surface legacy+card save, exception propagation, Phase-based split, summary-only seek JSON; tests green. Remaining: single sample copy migration, TUI SafeDestructive shared persistence service.) Stop swallowing card/session save failures; single authoritative sample copy (no legacy+session double copy; use `Phase` instead of count split); avoid duplicating seek samples in JSON + rows. Acceptance: failure-injection and no-duplication tests. (Progress 2026-12-17: TUI SafeDestructive persistence moved to shared Application service; `SurfaceTestPersistenceService` legacy path now stores samples only in `TestRecord.SurfaceSamples` and `DiskCardTestService.SaveSurfaceTestAsync(..., persistSamplesInSession: false)` keeps card session statistics without duplicating WriteSamples/ReadSamples/TemperatureSamples; modern UI/TUI card path still stores one authoritative copy in the session; existing archive/legacy readers unchanged; `SurfaceScoringConsistencyTests` asserts legacy samples present and session sample collections empty; 16/16 targeted surface/large-scale tests pass. Existing duplicate rows from older runs are preserved, not rewritten.)
- [x] **AUD-P1-06 — Honest derived data.** Mark or remove synthetic temperature line; don't store null temperature as 0; real RAM detection for backup reserve; enum mapping without string `Contains`. Acceptance: tests on missing temperature/RAM. (Done: nullable `SurfaceTestSampleRecord.Temperature` + SQLite table-rebuild migration preserving rows/FKs/indexes, persistence null instead of 0, archive round-trip; `SurfaceTemperaturePersistenceTests`, `SchemaCompatibilityPatcherTests`.)
- [x] **AUD-P1-07 — UI/threading robustness.** Non-blocking progress dispatch (no `GetResult` on worker); sleep prevention only during active test; async DB initialization with visible error; single-flight disk cache refresh; read stderr in helper commands. Acceptance: concurrency/threading tests with fakes. (Done: non-blocking dispatcher, per-test sleep session with non-fatal detailed warning, single-flight caches, parallel stderr, async `DatabaseStartupService` with localized error dialog + shutdown; `UiThreadingRobustnessTests`, `DatabaseStartupServiceTests`.)
- [x] **AUD-P1-08 — Windows volume label consistency and argument safety.** Validate/escape volume label, apply requested label consistently (or report SCCM everywhere), pass arguments via `ArgumentList`; tests for labels and script construction. (Implemented; `WindowsVolumeLabelTests` + `WindowsVolumeFormatGuardTests` green.)
- [x] **AUD-P2-01 — Transparent grade ceiling explanation.** Keep measured score; add explicit reason why grade was capped/lowered by critical attributes in UI/certificate; tests for presence. (Implemented: `QualityRating.GradeCeilingReasons` populated only when a ceiling actually worsens the grade, score unchanged; localized cs/en/ar reasons; SmartCheckView warning panel, text certificate and session findings include reasons; `GradeCeilingExplanationTests` 3/3, 78/D example verified.)
- [x] **AUD-P2-02 — Media category classification.** Improve SMART media detection beyond attribute presence; tests for SATA SSD without wear metrics / HDD with vendor wear attribute. (Implemented: smartctl `rotation_rate` parsed into SmartaData, declared DeviceType hints, rotational attributes override vendor wear attributes, SSD-specific attribute names recognized; `MediaCategoryClassificationTests` 4/4 + parser test.)
- [x] **AUD-P2-03 — Settings/logging cleanup.** Wire `EnableLogging`/`LogLevel` to a real file logger sink or remove dead settings and UI/persistence leftovers; test setting has consumer. (Implemented: `FileLoggerProvider` writes daily logs under `<settings>/logs/`, reads `EnableLogging`/`LogLevel` live, wired into Avalonia and TUI hosts, Avalonia Settings exposes switch+level; `FileLoggerProviderTests` proves on/off/level/fallback; TUI quick settings already toggled logging.)
- [x] **AUD-P2-04 — API/dead-code cleanup.** Merge `SetSmartCacheTtlMinutesAsync` with persistent setter; remove `TestDiskProvider` stub; tests updated. (Implemented: single persisted setter, callers/tests/fakes updated, stub removed, persistence verified across service restart and reset.)
- [x] **AUD-P2-05 — De-flake performance test.** Move `LargeScalePersistenceTests.SavePerformance_ScalesLinearly` to a dedicated non-blocking performance suite or use a robust threshold; record local measurements. (Implemented: robust 50 samples/sec floor + existing 60s timeout bound; previously measured 254–464 samples/sec under parallel load; SettingsServiceTests 45/45 incl. performance tests.)
- [x] **AUD-P2-06 — Certificate generator decomposition.** Remove sync-over-async path lookup and shrink renderer responsibilities without changing PDF output. (Implemented: destination resolved asynchronously on every export; generator split into partial files `CertificateGenerator.cs` (core ~450 lines), `.Rendering.cs` (~885), `.Grading.cs` (~708), `.Images.cs` (~480); 52 certificate tests pass.)
- [x] **AUD-P2-07 — Minor robustness debt.** Remaining catches/duplicate statuses/cancellation tokens as listed in the audit. (Implemented: `MainWindowViewModel` stderr already read concurrently; `AnalysisViewModel` forwards cancellation to `GetDiskAnalysisSummariesAsync`; SafeDestructive result text localized via keys; empty detection/sanitization catches replaced with diagnostic debug output; build 0/0.)
- [x] **AUD-P2-08 — Remaining Avalonia UI localization sweep.** Localize legacy hardcoded Czech status/log strings in Avalonia ViewModels outside AUD-P1-04 evidence (Backup, Restore, SmartCheck, ExportImport, Report, DiskSelection, Settings, Comparison, AbsoluteDestructive, MainWindow, etc.); add cs/en keys and leakage tests; keep Czech fallbacks. (Implemented: all remaining Avalonia ViewModels/converters/controls/services localized via cs/en/ar keys — Backup, Restore, SmartCheck, ExportImport, Report, DiskSelection, SurfaceTest, AbsoluteDestructive, Settings, DiskComparison, DiskCardDetail, CertificateBrowser/ViewModel/ChartProjector/GraphData, EnumConverters, DiskStatusCardItem, History, PostTestPartitionPreparation, ReadOnlyImageMountService, BackupService, DataExportImportService, DocumentLauncher, VhdxImageUtility, PerformanceGauge; `UiText` static fallback helper; **4174 keys** in all three shipped locales; new `AvaloniaLocalizationLeakageTests` guard rejects hardcoded Czech UI literals while exempting internal diagnostic/report markers; full Avalonia suite 1104 passed / 4 skipped, full TUI suite 388/388.)
- [ ] **AUD-P2-09 — Arabic localization and RTL layout (Avalonia + TUI).** Add a complete Arabic `Locales/ar.json` dictionary for both front ends (UI, dialogs, TUI screens; certificate/report language selection if requested after translation), using the shared `Locales/languages.json` metadata (`code`, `name`, `native`, `rtl`) and dynamic dictionary discovery so adding `ar.json` automatically exposes العربية in both language menus. Avalonia must apply `FlowDirection.RightToLeft` to the main window and dialogs for RTL locales; TUI shows native names with an explicit `(RTL)` marker and respects RTL metadata while leaving terminal bidi shaping to the emulator (documented limitation, no forced mirroring). Acceptance: Arabic catalogue covers all shipped keys (Czech fallback only for deliberate gaps), menus list native names discovered from Locales/*.json excluding `languages.json`, RTL flow direction tested on both UIs, visual RTL/Arabic acceptance in Avalonia and terminals (Windows Terminal/SSH/Linux), leakage tests for untranslated keys. Progress: shared `LanguageCatalog`, `languages.json`, dynamic language menus, native names/RTL markers and Avalonia FlowDirection (main window + dialogs) implemented; tests `LanguageCatalogTests`, `TuiLocaleServiceTests`, `TuiSettingsNativeTests`. **Arabic dictionary shipped (2026-12-16):** complete `Locales/ar.json` with all 4174 keys translated to Modern Standard Arabic (placeholders, newlines, technical abbreviations and native language names preserved; Arabic date format `dd/MM/yyyy HH:mm`), automatically discovered in both Avalonia and TUI menus as `العربية (RTL)`; automated tests `ArabicLocaleTests`, `TuiArabicLocaleTests`, updated `LocalizationCoverageTests` (all shipped dictionaries contain every referenced key and identical key sets) and full TUI suite 388/388 pass. Manual visual RTL/terminal acceptance checklist prepared in `docs/LOCALIZATION_RTL_ACCEPTANCE_CS.md`; results still need to be filled in on real OS/terminal environments.

## Release sequence and scope

1. Finish and validate Avalonia 1.0.0, our first final release. Feature freeze except the explicitly approved chart-accessibility work and small fixes needed for release quality.
2. Finish TUI 1.0 separately after Avalonia; retain shared Core/Application behavior and improve terminal usability without duplicating business logic.
3. Web/remote monitoring with SignalR, locally authorized MCP diagnostics and additional removable/optical media are 2.0 work; do not start implementation during the 1.0 release audit. See [DiskChecker 2.0 roadmap](docs/DISKCHECKER_2_0_ROADMAP_EN.md). Named appearance presets, named profiles and configurable PDF palettes are deferred to 1.1 or later.

## Ordered work items (do not skip release gates)

- [ ] **A0 USB read-transition recovery (2026-12-14, PR #53).** Reproduce the first-read cancellation-ignoring USB driver; attempt a device-scoped reset concurrently with draining the original read, never issue a second data I/O before both requests end. Display reset, disconnect, reconnect, resume and cancel states prominently; pause temperature polling in Avalonia during recovery. Observe removal and return, reopen read-only only at the original path with native media serial corroborated by fresh pre-write SMART and exact capacity. Preserve written bytes, original SMART baseline and journal; retry read at byte zero without replaying writes. Cancel must stop further recovery; no success or new test while native requests still hold resources. Refuse mismatched/unknown media, renumbered path or unsafe automatic partitioning. Verify mock gates and real affected USB bridges, including reset refused/hung, unplug/replug, cancellation, wrong disk and subsequent phases. No bus/hub reset or forced thread termination.

- [ ] **A0 — Absolute destructive test acceptance (PR #44 merged).** Code and regression tests merged at `99b181b0f89ddb056979a1c793828d45cd20308d`; final PR head `2c3704a` passed all four workflows and the paired-layout review was resolved. Verify master CI and actual CS/EN PDF rendering (standalone three A4 pages; explicit paired export uses original paired layout), physical counters/phase changes, old DB schema and actual DB/PDF failure/retry. Do not repeat earlier physical measurements merely to reconstruct old results. No public release yet.
- [ ] **A0b — Exclusive startup and explicit recovery (PR #45).** Maintainer requires one running DiskChecker per machine across Avalonia/TUI, users and login sessions for measurement accuracy. Shared machine-wide lock before normal startup/DB/device enumeration; reject second instance with visible message; release after exit/crash. Verify Windows/Linux competing processes, cross-frontend, separate sessions/users and crash recovery. Startup recovery inspection is read-only. Import only verifiable terminal results; damaged, interrupted and metadata-only files never enter DB. Offer Ignore/Delete/Import when importable records exist, otherwise (or after incomplete import) Ignore/Delete/Save. Save copies to chosen folder outside scanned storage, flushes before deleting originals; failed exports retain sources. Explicit deletion confirmed; age/state are not reasons to keep leftovers under exclusive startup. Do not touch committed files or physical disks. Verify archive, cleanup, labels, import identity and final CI; then A1.
- [ ] **A1 — Chart appearance across Avalonia.** Reuse the PR #44 `ChartAppearanceSettings` and existing settings persistence, not a second store. Add tests first. Apply the same semantics in small independent slices: ordinary sanitization, surface read/write, standalone seek, then history/analysis. Audit chart technologies (LiveCharts, custom polylines, etc.) and adapt to each without a sweeping rewrite. Current write/read are brighter, wider and solid by default; completed/reference curves darker, thinner and dashed. Current series must render above reference series; use actual phase, not fixed pass number. Preserve data, axes, zoom, legends, toggles, timings, scores and existing missing-data semantics. Read-only tests must not imply write data. Seek uses its own style. Implement a graphical color picker with HEX entry retained, validated width 1–8, solid/dashed/dotted, live sample preview, reset of appearance only and real persistence. Ensure accessible keyboard navigation, labels, light/dark theme legibility and color-independent distinctions. Do not change PDF palette or TUI for this task. Test default/custom styles, phase transitions, coincident curves, legend consistency, culture, reload/reset and invalid/corrupt settings. Existing testable settings API is a starting point, not evidence that all charts use it. (Progress 2026-12-16: Settings chart appearance now has an accessible graphical colour palette next to HEX entry, live sample preview `<Path>` showing colour/thickness/dash pattern, bounded preview thickness 1–8 with culture/invariant parsing, draft reset independent of persisted settings, and tests covering palette/HEX sync, preview styles, reset and persistence. Progress 2026-12-17: standalone Seek chart now reloads persisted `ChartAppearanceSettings.Seek` on navigation and at test start; live latency line uses `ChartStrokeFactory` colour/width/dash and normal final scatter points use the configured seek colour while semantic outlier/reference colours stay intact; invalid styles fall back to default. Tests `SeekChartAppearanceTests` 2/2 + `SeekTestNavigationTests` + `SurfaceChartAppearanceTests` 9/9. Progress 2026-12-17 (analysis slice): `AnalysisViewModel` reloads persisted appearance with workspace; historical throughput curves use `PreviousWrite`/`PreviousRead` colour/width/dash and seek curves use `Seek` (custom `<Polyline>` bindings in `AnalysisView.axaml`), temperature/SMART trend semantic colours stay; invalid styles fall back to default; `AnalysisChartAppearanceTests` 2/2. Chart technology audit: LiveCharts used by Surface/Seek/Absolute/Safe/Comparison/DiskCardDetail seek charts; custom Avalonia `Polyline` used by Analysis and certificate image projectors (certificate/PDF palette deliberately unchanged). History screen has no chart. Remaining A1 slice: none functional; manual light/dark visual check remains.)
- [x] **A2 — Audit existing functional paths.** Walk navigation, disk selection, SMART, all surface/seek/destructive modes, cancellation, safe backup/restore and post-test partition preparation, history/analysis and certificate export/view/print. Look for fake controls, stale selections, async races, ambiguous device identity, stale SMART, mixed measurement IDs and missing/corrupt telemetry. Specifically inspect safe-destructive backup integrity before destructive work and before restore; fail closed on mismatches and add regressions. Confirm actual stored results, not just UI messages. Review score/grade/recommendation consistency (including stable 1–9 reallocated HDD sectors, threshold 10, and verified growth); do not change scoring policy silently. No historical certificate rewrite without explicit approval. (Progress 2026-12-17: A2 TUI safe-destructive restore integrity: `TuiSafeWorkflowService.RestoreVerifiedAsync` re-verifies the backup image SHA-256/region length immediately before opening target I/O and fails closed with `InvalidDataException`; classic TUI restore and emergency restore pass the verified manifest checksum, require `Verified` backup and localize mismatch via `Tui.SafeDestructive.Error.BackupChanged` cs/en/ar; `TuiSafeWorkflowIntegrityTests` 2/2 prove tampered image never opens target stream and intact image restores/verifies; `SafeDestructiveScreenTests` + localization tests 19/19 green. Avalonia parallel: `RunRestorePhaseAsync` now calls `VerifyBackupImageBeforeRestoreAsync` which requires `_backupVerified`/SHA-256, checks region length and recomputes the image region SHA-256 immediately before opening the target stream (covers normal and emergency restore); TUI `RunTestAsync` now also refuses destructive work without a verified backup checksum; localized `SafeDestructive.RestoreVerify.*` keys cs/en/ar (4185 keys); `SafeDestructiveRestoreIntegrityTests` 2/2 + backup UI/localization/leakage tests 10/10. Post-test partition preparation in TUI now takes a fresh target verification callback (`PhysicalTargetGuard`) invoked after final danger confirmation and before formatting; both TUI `AbsoluteDestructiveScreen` and `SurfaceTestScreen` pass captured `PhysicalTargetIdentity`; `PostTestPartitionPreparation` uses existing localized `PostTest.*` keys instead of hardcoded Czech; `PostTestPartitionSafetyTests` proves a changed target throws before `CreatePartitionWithFileSystemAsync` is called. TUI `AbsoluteDestructiveScreen` now captures `PhysicalTargetIdentity` before confirmation and calls `PhysicalTargetGuard.VerifyAsync` before each sanitization pass and each seek phase (same fail-closed model as desktop/SafeDestructive); `AbsoluteDestructiveScreenTests` adds `ChangedDiskIdentityAbortsBeforeDestructiveSanitization` proving zero sanitize/partition calls on a swapped disk (8/8 tests green). TUI native `SurfaceTestScreen` destructive `WriteVerify` and disk sanitization now refuse system disks and re-verify captured `PhysicalTargetIdentity` via `PhysicalTargetGuard` after confirmation/before any I/O (dialogs show the identity failure); `SurfaceTestScreenTests` adds swapped-disk regression proving zero runner/sanitize calls (8/8 tests green). Certificate view mixed-ID guard: a persisted `DiskCertificate` loaded by `SelectedCertificateId` no longer borrows an unrelated `SelectedTestSessionId`: mismatched session is cleared, explicit certificate loading skips selected-session fallback, initial detail session only comes from the certificate's own `TestSessionId`, and `EnsureCertificateGraphDataAsync` only uses selected-session fallback for unsaved previews (`Id <= 0`); `CertificateSelectionConsistencyTests` verifies legacy certificate keeps its own disk/card and never queries the unrelated session (8/8 certificate view tests green). TUI `CertificateScreen.LoadAsync` applies the same mixed-ID guard: persisted certificate never adopts an unrelated selected session, mismatched linked session is cleared, initial `_sessionId` comes only from the certificate's own session or, for an unsaved preview, the selected session; new test `CertificateScreenTests.LegacyCertificateDoesNotBorrowUnrelatedSelectedSession` verifies card/session/certificate selection (CertificateScreen + browser tests 17/17 green). TUI `SurfaceTestScreen` sanitization now collects bounded, downsampled measured `SpeedSample`s synchronously from sanitizer progress (InlineProgress, max 4096 per phase) and persists them as `WriteSamples`/`ReadSamples` via `SaveSanitizationAsync` instead of `null`; test asserts stored session contains measured write/read samples (8/8 SurfaceTestScreenTests green). A2 completed 2026-12-17: final certificate session/card consistency guard (`LoadCertificateAsync` only loads linked session when `DiskCardId` matches; `HydrateCertificateForOutputAsync` verifies session belongs to certificate disk before PDF/print and localized `CertificateView.Error.SessionMismatch` in cs/en/ar (4186 keys); `CertificateSelectionConsistencyTests` now 3 tests incl. foreign linked session; TUI `CertificateScreen` mirrors guard and `CertificateScreenTests` 9/9 incl. foreign linked session). Verified: build 0/0; full `DiskChecker.Tests` 1119 passed / 4 skipped; full `DiskChecker.Tui.Tests` 400 passed; scoring reallocation policy covered by `ReallocationPolicyRegressionTests`; manual/real-device acceptance remains under A0/A4.)
- [x] **A3 — Settings and persistence audit.** Verify every displayed setting is connected to its real consumer; test SMTP including PDF attachments, import/export, backups, SQLite/storage and recovery, language/report-language separation and CS/EN strings. Other installed locales must fall back safely. Test error paths and preserve recovery artifacts. Keep chart appearance independent of safety locks. No secrets or real device serials in tests/logs/commits. (Progress 2026-12-17: SMART runtime settings audit found persisted cache TTL not applied at provider startup (Windows used appsettings, Linux ignored it) and probe timeout persisted with no consumer; added `IAdvancedSmartaProvider.SetProbeTimeoutSecondsAsync` + `SmartProviderSettings.ApplyPersisted` used by Avalonia/TUI provider factories; Windows/Linux providers clamp TTL/probe timeout and use `_probeTimeout` for smartctl timeouts; Avalonia Settings/Reset and SmartCheck timeout handler plus TUI Settings Save apply runtime values; hidden unimplemented TUI parallelism control removed while persisted key stays backwards-compatible. Tests: `SmartProviderSettingsTests` 2/2, `SettingsRuntimeApplicationTests` 1/1, `SettingsScreenTests` 15/15, build 0/0. Remaining A3: continue displayed-setting/consumer audit, SMTP PDF attachment/import-export/backups/error-path checks. Follow-up 2026-12-17: TUI language choice is applied immediately but was not persisted when leaving Settings without Save (locale changed until restart, then reverted); `ChooseLanguageAsync` now persists the language at choice time (errors show localized failure and keep the old locale), Reset re-applies default language + SMART runtime defaults, and `LanguageChoiceIsPersistedEvenWhenLeavingWithoutSave` covers it; `SettingsScreenTests` 16/16 green. SMTP PDF attachment validation/recipient/language tests (`CertificateEmailNotificationTests`, `CompletionEmailLocalizationTests`, `SmtpSecurityPolicyTests`) reviewed and existing import/export/backup/recovery suites (`DataTransferIntegrityTests`, `BackupCredentialScrubTests`, `BackupWorkflowUiTests`, `LongTestRecoveryJournalTests`) cover the audited paths; no further defects found in this pass. Completion 2026-12-17: TUI `AnalysisScreen` now honours persisted `AnalysisWorkspaceMode` (Compact/Full override terminal width, Auto chooses by width) — previously the TUI Settings workspace control had no consumer; tests `CompactWorkspacePreferenceOverridesWideTerminal` + `FullWorkspacePreferenceForcesFullLayoutOnNarrowTerminal` (`AnalysisScreenTests` 14/14); report-language fallback for unsupported locales (ar/de/fr) locked by `CertificateReportFallsBackSafelyForUnsupportedLocales`; combined targeted settings/backup/email/certificate suite 71/71. A3 complete: all displayed settings verified against real consumers (SMART TTL/timeout, language/report language, workspace mode, export/certificate paths, logging, SMTP/recipient, USB retry, database backend/connection, backup/restore), existing persistence/recovery/secret-scrub tests green, no secrets or real serials in tests. Remaining release gates are A0/A1 manual visual checks and A4.)
- [ ] **A4 — Release candidate gates.** Build and run full automated suites on Windows and Linux; inspect installer workflow artifacts, smartmontools dependency, actual clean-install launch and icon, and runtime certificate/email behavior. Maintainer tests real authorized disposable devices (HDD, SATA SSD, NVMe, adapters, old/new, slow/failed media). Test normal and interrupted scenarios, full write/read verification and seek, all UI paths, long-running memory/temp consumption, and practical print/export. Record exact commit, commands, results, skips and remaining blockers in IMPLEMENTATION_STATUS.md. No claim that CI proves physical hardware behavior. No public final release until maintainer accepts and approves it.

## TUI icon acceptance (2026-12-17)

- [ ] Check the published Windows `dcheck.exe` at small and large Explorer sizes. Its green tile should distinguish it from the yellow Avalonia executable while preserving the original check mark and disk. This independent asset change leaves the release order unchanged.

## Acceptance and handoff for each slice

Follow RED → GREEN → REFACTOR. Start with a regression/acceptance test demonstrating the defect or missing behavior, record the red result when executable, implement the smallest fix, run targeted and full tests, check analyzers/CI and reviews, then update status and check off only proven items. Use branches and PRs; keep code and its tests/documentation together. If blocked by tool access, environment, hardware or missing evidence, record it explicitly; never claim an unexecuted test passed. See AGENTS.md for safety constraints and precise handoff requirements.

---

# Implementation Plan: Historical thermal SMART failure must not force grade F

## Goal
Fix an edge case where a SMART attribute related exclusively to temperature
(e.g. `Airflow_Temperature_Cel` / attribute 190) with `WHEN_FAILED = In_the_past`
alone forces the disk to grade F, even though the current state and full physical
tests are clean.

## Root cause
Three places treat *any* failing SMART attribute (`!IsOk && WhenFailed != ""`) or the
coarse `IsFailing` flag (which the parser also sets for `In_the_past`) as a critical
failure and force grade F / `TestResult.Fail`, without distinguishing a historical
temperature-only threshold crossing from an active media/mechanical failure:

1. `DiskChecker.Core/Services/QualityCalculator.cs`
   - `HasCriticalSmartFailure(...)` returns `true` for
     `smartaData.Attributes.Any(a => !a.IsOk && !string.IsNullOrWhiteSpace(a.WhenFailed))`
     and for `smartaData.IsFailing`.
   - `CalculateQuality(...)` then returns `QualityGrade.F`.

2. `DiskChecker.Application/Services/DiskCardTestService.cs`
   - `HasSmartFailure(...)` uses the same `Attributes.Any(...)` check and, in
     `ApplySmartQuality(...)`, degrades the surface-test grade to `"F"`.

3. `DiskChecker.Application/Services/DiskCardTestService.cs`
   - `DetermineSmartResult(...)` returns `TestResult.Fail` when `IsFailing` is true.

## Fix (minimal, no broad refactor)
Added a narrow helper `QualityCalculator.IsHistoricalTemperatureOnlyFailure(SmartaData)`
(public static) that returns `true` only when:
- overall health is OK (`IsHealthy`),
- there are no active critical media/mechanical indicators (pending, UNC, media
  errors, reallocated > 50, percentage used >= 100, available spare <= 1),
- every failing attribute is a temperature attribute (ID 190 or 194) with
  `WHEN_FAILED = In_the_past` and is not currently below threshold.

Then:
- `HasCriticalSmartFailure` returns `false` for that case (no forced F).
- A new `ApplyHistoricalThermalPenalty` (inline in `CalculateQuality`) subtracts a
  non-negligible 15 points and adds the required explanation text.
- `DiskCardTestService.HasSmartFailure` reuses the helper (no forced F on surface path).
- `DiskCardTestService.DetermineSmartResult` returns `TestResult.Warning` (not `Fail`)
  for the historical thermal case.

Active critical indicators always keep priority (checked before the exemption).

## Progress
- [x] Add helper + penalty to `QualityCalculator`
- [x] Update `DiskCardTestService.HasSmartFailure`
- [x] Update `DiskCardTestService.DetermineSmartResult`
- [x] Add tests (`HistoricalThermalFailureTests.cs`)
- [x] Build & verify

## Verification
- `dotnet build DiskChecker.slnx` → 0 errors.
- `dotnet test` cannot run in this environment (`Exec format error` on test host exe — pre-existing).
- Test project compiles cleanly (0 errors).

---

# Implementation Plan: FullStroke seek test score must match grade bands

## Goal
The numeric percentage score for a FullStroke seek test was decoupled from the
letter grade. `CalculateSeekGrade` used absolute latency thresholds, while
`CalculateSeekScore` used a consistency-based formula that returned ~77 for most
disks regardless of grade. Make the score consistent with the A–F grade bands.

## Requested bands
- A = 80–100
- B = 60–80
- C = 40–60
- D = 20–40
- E = 1–20
- F = 0 (failure: aborted, incomplete, errors, or no samples)

## Fix
In `DiskChecker.UI.Avalonia/ViewModels/SeekTestViewModel.cs`:
- Added `CalculateFullStrokeScore(SeekTestResult)` that maps average latency to a
  score within the grade band using linear interpolation:
  - `<15ms` → A (100 down to 80)
  - `<20ms` → B (80 down to 60)
  - `<25ms` → C (60 down to 40)
  - `<30ms` → D (40 down to 20)
  - `>=30ms` → E (20 down to 1)
  - failure → 0
- `CalculateSeekScore` now delegates to `CalculateFullStrokeScore` for
  `SeekTestType.FullStroke`, keeping the non-FullStroke consistency formula unchanged.

## Progress
- [x] Add `CalculateFullStrokeScore`
- [x] Delegate in `CalculateSeekScore` for FullStroke
- [x] Add tests (`FullStroke_Score_MatchesGradeBands`, `..._Failure_IsZero`, `..._NoSamples_IsZero`)
- [x] Build & verify

## Verification
- `dotnet build DiskChecker.slnx` → 0 errors.
- `dotnet test` cannot run in this environment (`Exec format error` on test host exe — pre-existing).
- Test project compiles cleanly (0 errors).

---

# Implementation Plan: Analysis card — measurement selection wiring

## Goal
The "Analýza" (Analysis) card lists available measurements in a left-hand panel,
but clicking a measurement does nothing. The detail analysis (telemetry charts,
anomalies, stalls, seek, temperature, SMART trends) never loads for the clicked
item because the list buttons do not pass the clicked `TestAnalysisSummary` to the
view model.

## Root cause
In `DiskChecker.UI.Avalonia/Views/AnalysisView.axaml`, the measurement list
`ItemsControl` renders a `Button` per summary whose `Command` is
`LoadSelectedAnalysisCommand` (a parameterless `AsyncRelayCommand`), but:

1. There is no `CommandParameter="{Binding}"`, so the clicked summary is never
   forwarded to the view model.
2. There is no `SelectedItem` binding on the `ItemsControl`, so `SelectedSummary`
   is never set from the UI.
3. `LoadSelectedAnalysisCommand` is parameterless and only re-loads whatever
   `SelectedSummary` already is (which is only ever set programmatically to the
   first item during `LoadWorkspaceAsync`).

As a result, the only measurement that can ever be inspected is the first one,
and clicking any other row has no effect.

## Fix (minimal, backward compatible)
Add a parameterized `SelectSummaryCommand` (`IRelayCommand<TestAnalysisSummary>`)
to `AnalysisViewModel` that sets `SelectedSummary` (whose setter already triggers
`LoadSelectedAnalysisAsync`). Wire it in the XAML with `CommandParameter="{Binding}"`
and add a visual "selected" highlight so the active row is obvious.

No changes to the data service, repository, or models are required — the
`SelectedSummary` setter already performs the load.

## Progress
- [x] Add `SelectSummaryCommand` to `AnalysisViewModel`
- [x] Wire `CommandParameter` + selected highlight in `AnalysisView.axaml`
- [x] Add tests for selection behavior (`AnalysisSelectionTests.cs`)
- [x] Build & verify

## Verification
- `dotnet build DiskChecker.slnx` → 0 errors.
- `dotnet test` cannot run via the standard runner in this environment (`Exec format error` on the Windows test host exe — pre-existing).
- Tests run successfully via `dotnet exec .../DiskChecker.Tests.dll`:
  - `AnalysisSelectionTests` → 5/5 passed.
  - Pre-existing `CertificateGeneratorTests` failures are unrelated (permission denied on `/home/sa-admin/.config/DiskChecker/Certificates`).
- Test project compiles cleanly (0 errors).

---

# Implementation Plan: Analysis card — blank charts (culture-invariant point strings)

## Goal
The "Analýza" card showed four blank white chart windows even though the disk
selection and measurement list worked. The chart polylines were empty because the
point strings were formatted with the **current culture** (cs-CZ uses a comma as the
decimal separator), producing ambiguous strings like `123,4,56,7` that
`PointsStringConverter` (which parses with `InvariantCulture` and splits on comma)
could not parse.

## Root cause
Four places built polyline point strings with interpolated `:F1` format specifiers
that honor the current culture:

1. `AnalysisViewModel.BuildTelemetryPolyline` → `ThroughputProgress*Points` / `ThroughputTime*Points`
2. `AnalysisViewModel.BuildSeekPolyline` → `SeekLatencyPoints`
3. `AnalysisViewModel.BuildTemperaturePolyline` → `TemperaturePoints`
4. `SmartTrendService.BuildChartData` → SMART trend `PolylinePoints`

The `CertificateViewModel` already used `FormattableString.Invariant(...)`, which is
why the certificate charts rendered correctly while the analysis charts were blank.

## Fix (minimal, backward compatible)
Wrapped each point-string interpolation in `FormattableString.Invariant(...)` so the
decimal separator is always `.` regardless of the thread culture. No model, service,
or XAML changes were required.

## Progress
- [x] Fix `BuildTelemetryPolyline` (AnalysisViewModel)
- [x] Fix `BuildSeekPolyline` (AnalysisViewModel)
- [x] Fix `BuildTemperaturePolyline` (AnalysisViewModel)
- [x] Fix `BuildChartData` (SmartTrendService)
- [x] Add regression tests (`AnalysisChartCultureTests.cs`, `SmartTrendChartCultureTests.cs`)
- [x] Build & verify

## Verification
- `dotnet build DiskChecker.slnx` → 0 errors.
- Tests run via `dotnet exec .../DiskChecker.Tests.dll`:
  - `AnalysisChartCultureTests` → 3/3 passed.
  - `SmartTrendChartCultureTests` → 1/1 passed.
  - `AnalysisSelectionTests` → 5/5 passed (unchanged).
- Test project compiles cleanly (0 errors).

---

# Implementation Plan: Analysis card — comprehensive data loading & SMART text

## Goal
The "Analýza" card only rendered the Seek test charts; all other test types
(QuickRead, FullRead, FullWrite, SurfaceScan, Sanitization) showed blank charts.
The user wants the card to comprehensively access stored data, show all available
metrics, and add text fields (e.g. for SMART).

## Root cause
`TestAnalysisDataService.GetAnalysisDataAsync` only loaded:
- `TestTelemetrySamples` (only Sanitization sessions 6/18 have these),
- `SeekSamples` (only Seek sessions),
- `TestSessions_TemperatureSamples` (empty for all sessions),
- anomalies/stalls.

It never loaded the **legacy owned speed samples** (`TestSessions_WriteSamples` /
`TestSessions_ReadSamples`), which hold the throughput data for QuickRead/FullRead/
FullWrite/SurfaceScan sessions (4,5,7,8,12,14,16,20). So those charts were empty.

Temperature samples were also empty because per-sample temperature was never
persisted to `TestSessions_TemperatureSamples`; only the session-level
`StartTemperature`/`MaxTemperature`/`AverageTemperature` columns are populated.

## Fix
1. In `GetAnalysisDataAsync`, also load legacy write/read samples via
   `GetSpeedSampleSeriesAsync` and convert them to `TestTelemetrySample` (fallback
   when telemetry is empty), so the existing ViewModel chart logic works unchanged.
2. Synthesize a temperature line from session-level temperature metrics when no
   per-sample temperature data exists.
3. Add comprehensive SMART text fields to the ViewModel and wire them in XAML.

## Progress
- [x] Load legacy write/read samples in `TestAnalysisDataService`
- [x] Synthesize temperature samples from session metrics
- [x] Add SMART snapshot text fields to `AnalysisViewModel`
- [x] Wire SMART text fields in `AnalysisView.axaml`
- [x] Add tests (`TestAnalysisDataServiceTests.cs`)
- [x] Build & verify

## Verification
- `dotnet build DiskChecker.slnx` → 0 errors.
- Tests run via `dotnet exec .../DiskChecker.Tests.dll`:
  - `TestAnalysisDataServiceTests` → 3/3 passed.
  - `AnalysisSelectionTests` → 5/5 passed (unchanged).
  - `AnalysisChartCultureTests` → 3/3 passed (unchanged).
  - `SmartTrendChartCultureTests` → 1/1 passed (unchanged).
- Test project compiles cleanly (0 errors).


---
# Implementation Plan: Live temperature monitoring during destructive tests

## Goal
Integrate live disk temperature monitoring into the Sanitization (Absolute
Destructive) and Safe Destructive tests, so temperature is sampled continuously
during the write/read phases — without interrupting the test — and add an
automatic over-temperature warning with an offer to stop the test. Keep full
backward compatibility (older sessions without per-sample temperature must still
work via the existing session-level fallback).

## Background / root cause
Today temperature is only captured at discrete checkpoints. During the long
sanitization write/read loops the view models only re-report the baseline
temperature, so the live value never changes while the disk is actually heating up.
The Safe Destructive view model has a `TestCurrentTemperatureText` property that is
never populated, and no temperature UI at all.

Reading the SMART temperature attribute is a low-priority firmware query serviced
between I/O operations; it does not block or distort the sanitization. The correct
approach is a background sampler that polls temperature on a timer.

## Design decisions
1. New reusable service `DiskTemperatureMonitor` (implements `IDiskTemperatureMonitor`).
   - Wraps `ISmartaProvider.GetTemperatureOnlyAsync`.
   - Background loop at a configurable interval (default 5 s).
   - Exposes current/min/max temperature, a safe threshold, and events.
   - Threshold resolution: SMART attribute 194/190 threshold, else device-type
     default (HDD 60 °C, SSD/NVMe 70 °C).
   - Swallows read failures and keeps the last known value.
2. Wire into `AbsoluteDestructiveTestViewModel` (start/stop, live value, warning).
3. Wire into `SafeDestructiveTestViewModel` (start/stop, live value, warning, UI).
4. Backward compatible: no model/DB changes; monitor is additive; session-level
   fallback in `TestAnalysisDataService` still applies when no samples exist.
5. Localization keys added to cs.json and en.json.

## Files changed
- NEW `DiskChecker.Core/Interfaces/IDiskTemperatureMonitor.cs`
- NEW `DiskChecker.Application/Services/DiskTemperatureMonitor.cs`
- `DiskChecker.UI.Avalonia/ViewModels/AbsoluteDestructiveTestViewModel.cs`
- `DiskChecker.UI.Avalonia/ViewModels/SafeDestructiveTestViewModel.cs`
- `DiskChecker.UI.Avalonia/Views/SafeDestructiveTestView.axaml`
- `DiskChecker.UI.Avalonia/Locales/cs.json`, `en.json`
- `DiskChecker.UI.Avalonia/App.axaml.cs`
- NEW `tests/DiskChecker.Tests/DiskTemperatureMonitorTests.cs`

## Progress
- [x] Add `IDiskTemperatureMonitor` interface (Core/Interfaces)
- [x] Add `DiskTemperatureMonitor` service (Application/Services)
- [x] Register `IDiskTemperatureMonitor` in `App.axaml.cs`
- [x] Wire live monitoring into `AbsoluteDestructiveTestViewModel`
- [x] Wire live monitoring into `SafeDestructiveTestViewModel`
- [x] Add temperature readout to `SafeDestructiveTestView.axaml`
- [x] Add localization keys (cs.json, en.json)
- [x] Add tests (`DiskTemperatureMonitorTests.cs`)
- [x] Build & verify

## Verification
- `dotnet build DiskChecker.slnx` → 0 errors.
- Tests run via `dotnet exec .../DiskChecker.Tests.dll`:
  - `DiskTemperatureMonitorTests` → 8/8 passed.
  - Pre-existing `CertificateGeneratorTests` / `CertificateExportServiceTests`
    failures (25) are unrelated (permission denied on
    `/home/sa-admin/.config/DiskChecker/Certificates`).
- Test project compiles cleanly (0 errors).

## Notes
- `Stop()` was renamed to `StopMonitoring()` to satisfy CA1716 (reserved keyword).
- `CA1848` (LoggerMessage delegates) suppressed with a file-level pragma, matching
  the existing pattern in `CertificateExportService.cs`.
- The monitor is fully additive: when SMART is unsupported or the provider returns
  null, no samples are recorded and the existing session-level temperature fallback
  in `TestAnalysisDataService` continues to work unchanged.

---

# Implementation Plan: Non-SMART disks must not show grade A

## Goal
Disks that do not expose SMART data must never be graded. In the disk list the
grade badge must stay empty / show `N/A` instead of a misleading `A`.

## Root cause
`SmartctlJsonParser` parsed `smart_support.enabled` but ignored
`smart_support.available`. For devices without SMART (USB flash drives,
USB-SATA bridges without passthrough, RAID controllers) smartctl returns JSON
like:

```json
{ "model_name": "USB DISK 3.0",
  "smart_support": { "available": false, "enabled": false } }
```

The parser produced a non-null `SmartCheckResult` with `SmartStatusKnown == false`,
no attributes and no metrics. `ToSmartaData` then mapped "health unknown" to
`IsHealthy = true`, so `QualityCalculator` saw a penalty-free dataset and returned
**grade A**. In addition:

- `IsSmartSupportedAsync` returned `true` whenever a `model_name` was present,
  so the unavailable state was never propagated to `CoreDriveInfo.SupportsSmart`.
- `QualityCalculator.CalculateQuality(null)` manufactured a grade A rating
  ("neutral"), which any caller could display as a real grade.

## Fix
1. `SmartCheckResult.SmartAvailable` (`bool?`) + parse
   `smart_support.available`.
2. `SmartaData.IsSmartAvailable` (default `true`) filled from the parser.
3. `LinuxSmartaProvider` / `WindowsSmartaProvider`:
   - `GetSmartaDataAsync` returns `null` when smartctl explicitly reports
     SMART as unavailable (negative result cached via `NoSmartSentinel`, so
     `SupportsSmart` becomes `false` and the device is not queried again).
   - `ProbeSmartSupportLightweightAsync` returns `false` for
     `smart_support.available == false`, even when `model_name` is present.
4. `IQualityCalculator.CalculateQuality` now returns `QualityRating?` and
   returns `null` for missing SMART data or `IsSmartAvailable == false`.
   All call sites handle `null`; the UI renders `N/A`.
5. `DiskSelectionViewModel`:
   - disks with unavailable SMART show `N/A` (never `A`),
   - `SMART` unavailable system disk shows `N/A`,
   - unknown disks are no longer counted as "needs attention" in the dashboard.
6. Tests for parser, calculator, service and the disk list view model.

## Progress
- [x] Parser + models (`SmartAvailable`, `IsSmartAvailable`)
      - `SmartCheckResult.SmartAvailable` (`bool?`), parsed from `smart_support.available`
      - `SmartaData.IsSmartAvailable` (default `true`), filled in `ToSmartaData`
- [x] Providers (Linux/Windows): null for unavailable SMART, probe fix
      - `NoSmartSentinel.IsSmartAvailable = false`
      - `ExecuteSmartctlForSmartDataAsync` returns `null` when `available == false`
        (negative cache → `IsSmartSupportedAsync` returns `false` → `SupportsSmart = false`)
      - `ProbeSmartSupportLightweightAsync` returns `false` when `available == false`
        even if `model_name` is present
- [x] `QualityCalculator` nullable contract + call sites
      - `IQualityCalculator.CalculateQuality` → `QualityRating?`
      - `null` for missing data and for `IsSmartAvailable == false`
      - handled in `CertificationService`, `DiskCardTestService.ApplySmartQuality`,
        `DiskCheckerService`, `SmartCheckService`, `DiskSelectionViewModel`,
        `SmartCheckViewModel`
- [x] UI: disk list shows `N/A`, dashboard counters
      - `DiskStatusCardItem.GradeColor` (gray for `N/A`, F red, A green) used by the view
        instead of an always-green badge
      - system disk quick report shows `N/A` when SMART is unavailable
      - dashboard `HealthSummary` counts only gradeable disks; unknown disks are no longer
        reported as "needs attention"
- [x] Tests — `tests/DiskChecker.Tests/NonSmartGradeTests.cs` (17 tests)
      - parser: `smart_support.available` true/false/missing → `SmartAvailable` / `IsSmartAvailable`
      - calculator: null data → null, unavailable SMART → null, healthy → A, failing → F
      - `SmartCheckService`: unavailable SMART → `null`, nothing persisted
      - `DiskSelectionViewModel.LoadDriveAsync`: non-SMART → `N/A`, unavailable data → `N/A`,
        healthy disk → still `A`
      - `LinuxSmartaProvider` end-to-end against a fake `smartctl` binary:
        unavailable → `null` + `IsSmartSupportedAsync == false`, available → gradable data
- [x] Build & full test run
      - `dotnet build DiskChecker.slnx` → 0 errors (only NuGet security-advisory warnings)
      - full suite: **400 tests, 0 failed** (383 pre-existing + 17 new)

## Verification
- `dotnet build DiskChecker.slnx`
- `dotnet test` (or `dotnet exec` runner if the host binary cannot launch)
- Note: the test host executable fails in this environment (`Exec format error`), so the
  suite is run with
  `HOME=/tmp/dchome-test dotnet exec tests/DiskChecker.Tests/bin/Debug/net10.0/DiskChecker.Tests.dll`.
  A writable `HOME` is required — the certificate tests otherwise fail with
  `UnauthorizedAccessException` on `~/.config/DiskChecker/Certificates` (unrelated to this fix).

## Result
A device whose `smartctl` output contains `"smart_support": { "available": false }` is now
explicitly treated as "no SMART": the provider returns `null` (and caches that fact), the
quality calculator returns `null`, and the disk list shows `N/A` in a neutral gray badge
instead of a misleading `A`. Disks with real SMART data are graded exactly as before.

## Final verification (2026-10-26)
- `dotnet build DiskChecker.slnx` → `Počet chyb: 0` (20 warningů = jen NuGet advisory NU1902/NU1903).
- `HOME=/tmp/dchome-test dotnet exec tests/DiskChecker.Tests/bin/Debug/net10.0/DiskChecker.Tests.dll`
  → `DiskChecker.Tests  Total: 400, Errors: 0, Failed: 0, Skipped: 0`.
- `git status` – beze změn v `DiskChecker.db` (testy nezapisují do produkční DB).
- Ukázka z logu testu (`LinuxSmartaProvider` s fake `smartctl`):
  `smart_support.available=false ... device has no SMART, returning null`.
