# Active handoff — 2026-12-22 — TUI button/frame/power/dialog fixes + SMART trend history

Branch `fix/p0-disk-identity-safety` (base `31dbf71`, pushed by the maintainer); the commits below (`5276b45`..`bab531b` + docs) are local only — `gh` is still unauthenticated (no push/PR/CI for them). Previous 2026-12-21 handoff follows unchanged.

- **Native frame borders fixed (dashboard navigation):** Navigation labels with emoji variation selector U+FE0F (`🛡️`, `⚙️`, `ℹ️` in cs/en/ar) are measured as 1 cell by Terminal.Gui 2.2.2 but drawn 2 cells wide by Windows Terminal, shifting row padding one cell into the content frame's left border (gaps seen at those rows). New `TuiGuiText.ForTerminal` strips U+FE0F from Terminal.Gui-bound text; `TuiDashboardModel.Create` sanitizes all navigation labels, `TuiGuiLayout.AddActionButtons` sanitizes button text (`↩️ Back`), About/Settings window titles sanitized. Tests: `TuiDashboardTests.NavigationLabelsAvoidVariationSelectorsThatBreakTerminalGuiWidth` (all cs/en/ar labels, ordinal check) + `TerminalTextNormalizationStripsVariationSelectorsOnly`. Commits: test `5276b45`, fix `8628afb`.
- **Destructive test failure / sleep prevention:** TUI destructive workflows never started `IPowerManagementService` sessions, unlike Avalonia `AbsoluteDestructiveTestViewModel`/`SafeDestructiveTestViewModel` (likely cause of a long destructive run failing when the laptop slept). New `TuiPowerSession.StartAsync/StopAsync` wraps `PowerSessionGuard` with localized `DestructiveTest.Power*` keys and a non-fatal warning dialog; `AbsoluteDestructiveScreen` and `SafeDestructiveScreen` start the session before phases (surfacing warnings) and restore it in `finally` even on failure/cancel; native `TuiGuiSurface` runs also keep a session active and show active/warning status. Tests: `AbsoluteDestructiveScreenTests` (+3: start/restore, restore on failure, warning surfaced), `SafeDestructiveScreenTests` (+2) using `FakePowerManagementService`; targeted 27/27. Commits: test `b190c2b`, fix `ae3fb0a`.
- **Native dialogs in Terminal.Gui screens:** Native screens called Spectre `context.Dialogs.*` while Terminal.Gui owned the terminal (Surface full-test confirm/errors, SMART certificate warnings/errors, post-test partition offer), which fights the active driver. Added `TuiGuiDialogs` (`MessageBox` wrapper; Confirm buttons `[Continue, Cancel]` with Cancel last/default, danger uses ErrorQuery, `Choose` buttons for file systems) and injectable `TuiPartitionPrompts` for `PostTestPartitionPreparation` (classic defaults unchanged, native Surface passes native prompts/picker). `TuiGuiSmartOverview` and `TuiGuiSurface` use native dialogs only; `TuiGuiDialogsTests` includes `NativeScreensDoNotUseSpectreConsoleDialogs`; fixed double-escaped newlines in `Tui.Surface.FullTestConfirm`. Commits: test `4aac73c`, fix `3ea232f`, locale fix `cc32aea`.
- **SMART trend history in native SMART overview (F3):** `TuiSmartOverviewModel.FormatTrends` formats real persisted `SmartTrendReport` (localized snapshot count/date range, explicit needs-2-snapshots, degrading/critical counts, stable state; no invented values). `TuiGuiSmartOverview` looks up the real disk card via shared `TuiDiskCardLookup` (also used by classic `DiskSelectionScreen`), builds trends from a scoped `SmartTrendService`, loads off the UI thread with generation guard/timeout and explicit loading/unavailable states. New cs/en/ar keys `Tui.Smart.Overview.Trends*` (4214 keys each). Tests: `TuiSmartOverviewTests` +3 (6/6), `LocalizationCoverageTests` green. Commits: test `66e6e8c`, implementation `28dc1cc`.
- **SMART self-test controls in native overview (done):** `TuiGuiSmartOverview` now offers Short/Extended self-test and Abort with native confirmation dialogs (system disk refused), async starts through scoped `SmartCheckService`, status polling via `AddTimeout` + `app.Invoke` (no UI calls from workers), localized last self-test type/status from the stored log, and fresh SMART reload after completion/abort. New cs/en/ar keys `Tui.Smart.Overview.SelfTest*` (4239 keys each). Tests: `TuiSmartOverviewTests` +2 (8/8), `LocalizationCoverageTests` green. Commits: test `5b1dbac`, feature `82c7d0f`, fresh reload `4cdb250`, UI-thread marshalling `243476c`.
- **Native absolute destructive test (done):** new `TuiGuiAbsoluteDestructive` screen drives the same tested workflow as the classic screen through shared internal methods on `AbsoluteDestructiveScreen` (`ResetRunState`, `CreateRunProgress`, `ExecutePhasesAsync`, `CompleteRunAsync`): 2× zero-fill+verify, 3 seek patterns, SMART before/after, session+certificate persistence and optional GPT preparation. Safety matches the native full surface test: system disk refused, target identity captured before confirmation and re-verified fail-closed before every sanitization and seek phase, danger confirmation with Cancel default, `TuiPowerSession` (native warning dialog, always restored), native partition prompts marshalled to the UI loop via `app.Invoke`, no Spectre dialogs. UI provides Start/Stop, live 8-phase progress + chart, result panel (grade/score/sanitizations/seeks/temperature/certificate/PDF), Results, Certificate, Classic actions and Back. Classic workflow strings/results localized through `Tui.AbsoluteDestructive.*` keys (4314 keys each); fixed completion status to append a real PDF warning. Tests: `AbsoluteDestructiveNativeTests` (3/3), existing `AbsoluteDestructiveScreenTests` + `PostTestPartitionSafetyTests` unchanged and green. Commit: `5234ae0`.
- **Safe destructive test ↔ backup/restore module (done):** `SafeDestructiveScreen` now offers RAW and fixed VHDx image formats (format selector, shared `TuiVhdxImageUtility`) and writes a manifest compatible with `TuiImageBackupService` (`Mode`, `DataStartOffset`, `VirtualDiskBytes`, `MountableImage`, `Sha256`, `UnreadableBytes`, `Parts`/`PartFiles`), so safe backups are discovered by `ReadBackup`/`ScanBackups` and restorable by the module; existing raw manifests remain compatible. Added `TuiBackupDestinationSafety` (Windows disk extents via `WindowsBackupVolumeSafety`, Linux `lsblk`, unknown mapping fail-closed): physical sources cannot back up to a volume on the same physical disk – enforced in target discovery, before confirmation and inside both backup services. Images and manifests are flushed to disk (`Flush(flushToDisk:true)` / WriteThrough) before verification/destructive phases; VHDx header/offset/virtual size validated before any target I/O; regular-file restore truncates stale trailing bytes; partial (unreadable gaps) backups no longer get `DataVerified=true`. New synthetic MBR virtual disk (EFI FAT32 + NTFS partitions) tests: module RAW/VHDx round-trip, safe screen RAW/VHDx round-trip, VHDx emergency restore after destructive failure, VHDx backup-only, tampered VHDx payload rejected before target open, format selector, same-disk target rejection. Tests: `SafeVirtualDiskRoundTripTests` (8), `BackupDestinationSafetyTests` (4); full TUI suite **450/450**, build 0/0. Commits: test `e33a146`, implementation `e58ddf8`.
- **Guarded physical restore + restore integrity (done 2026-12-22):** `TuiImageBackupService.RestoreAsync` now supports a fail-closed physical-device path only when `TuiRestoreRequest.TargetDisk` (confirmed detected disk) and `VerifyTarget` callback are supplied; a typed `/dev/...` or `PhysicalDrive...` path without detected identity still throws `NotSupportedException`. The device path verifies the complete image payload SHA-256 before opening the target, requires a manifest checksum and a lossless image (`UnreadableBytes == 0`), refuses system disks and undersized targets, validates VHDx header/offset/virtual size and target path match, re-verifies target identity before opening and again after the write before read-back, streams with `DiskStreamIoWatchdog`, writes through, flushes to disk, then hashes the full written target region and fails if it differs. Classic `RestoreScreen` now selects physical targets only from detected drives (or typed paths matching a detected disk), captures `PhysicalTargetIdentity` before confirmations, rejects system/undersized disks, shows model/path/serial/size in the physical confirmation, and passes `PhysicalTargetGuard` as the identity verifier; custom regular-file targets keep the existing staged restore path. New locale keys for physical confirmation and errors (cs/en/ar, 4325 keys). Tests: `RestoreDeviceIntegrityTests` (12 tests: guarded write+readback+double identity check, VHDx device restore, missing guard, system disk, undersized target, partial/checksumless image, identity change before write, tampered image before target I/O, read-back mismatch, screen physical restore, screen system/undersized refusal, typed block-device refusal); full TUI suite **462/462**, build 0/0. Commit `bab531b`.
- **Disk failure diagnosis and device-loss hardening (done 2026-12-22):** new Core `DiskFailureClassifier` classifies native Win32/errno and sanitizer codes into `DeviceDisappeared`, `DeviceNotReady`, `UsbBridgeCommunication`, `IoTimeout`, `MediaReadError`, `DataIntegrity`, `AccessDenied`, `DeviceBusy`, `OpenFailed`, `InvalidOperation`, with likely side `Device`/`UsbBridgeOrCable`/`HostOrPermission` and localized actionable advice keys (`DiskFailure.Advice.*`, cs/en/ar 4340 keys each). `SeekTestExecutor` now captures native read errors (Windows error code / Linux errno), aborts immediately on device disappearance, not-ready, permission or busy failures and after 3 consecutive timeout/USB-bridge failures (instead of finishing thousands of seeks), reports a real failure diagnosis when the device cannot even be opened (previously an all-error "completed" result), and persists `FailureKind/Side/Code/AdviceKey` on `SeekTestResult`; native TUI seek and classic seek now show device failure with advice instead of mislabeling it as user cancellation. `SurfaceReadScanner` never reports `FullDiskRead=true` after premature EOF or I/O failure, classifies read failures/premature EOF and wraps reads in `DiskStreamIoWatchdog` with timeout classification; `TuiSurfaceTestRunner` rejects zero-size devices, classifies premature EOF/write/verify failures (with USB bus flag), propagates diagnosis through `TuiSurfaceResultMapper` to `SurfaceTestResult`, and uses the watchdog for read/write/flush; both TUI surface screens append localized advice. `AbsoluteDestructiveScreen` and `SafeDestructiveScreen` now abort the workflow on an aborted/failed seek result (previous behavior marked the phase completed and continued; Safe now triggers emergency restore), append failure advice to failure statuses, diagnose sanitization error details, and localize sanitization recovery states in Absolute. Backup/restore: fixed two Windows device-path bugs where `File.Exists`/`FileInfo` rejected `\\.\PhysicalDriveN` (safe-test restore verification `TuiSafeWorkflowService.VerifyRestoreAsync` and `TuiImageBackupService.RunImageAsync`); backup from a disappearing/unplugged device or a truncated source now aborts immediately with `DeviceDisappeared`/USB-bridge diagnosis instead of zero-filling up to 64 blocks and blaming the disk; Classic Backup/Restore screens append advice and pass USB bus info. Repository: `DiskCardRepository.GetTemperatureSampleSeriesAsync` and downsampled variant now fall back to surface temperatures when the EF `TemperatureSample` table exists but `TestSessions_TemperatureSamples` does not (fresh `EnsureCreated` schema crash fixed). Settings: `SettingsViewModel` exposes its background load task, Save awaits it before persisting, and the flaky runtime-application test awaits initialization before editing fields. Tests: `DiskFailureClassifierTests` (8), `SeekTestExecutorDiagnosticsTests` (11 cases), extended `SurfaceReadScannerTests`, `TuiSurfaceNativeTests`, `TuiSeekNativeTests`, `AbsoluteDestructiveScreenTests`, `SafeDestructiveScreenTests`, `SafeVirtualDiskRoundTripTests`, new `BackupDevicePathTests` (2); TUI suite **473/473**, build 0/0. Commits `43eff7f`, `301601a`, `e946e5f`.
- **Verification:** `dotnet build DiskChecker.slnx` 0 warnings/0 errors; full `DiskChecker.Tui.Tests` **473/473 passed**; full `DiskChecker.Tests` **1155 passed / 6 skipped / 0 failed** (1161 total) after the repository/settings fixes; final seek positioning-error tweak verified by targeted seek/diagnostic tests 60/60 and build 0/0. No physical disk or production DB touched (synthetic fakes/temp files only). While the maintainer's real disk test is running, the application/TUI was not launched and no device-touching checks were executed.
- **Next action:** wait for the maintainer's running disk test to finish, then perform the joint real acceptance review using `docs/TUI_REAL_ACCEPTANCE_CS.md` (dashboard frames, all buttons/keyboard, SMART self-tests/trends, native Surface full test, native absolute destructive test incl. power/partition/certificate, safe destructive test with RAW and VHDx backups on an independent target, classic Restore regular-file and guarded physical restore incl. deliberate refusal cases, dialogs, ASCII/NO_COLOR/SSH/Linux/RTL). Remaining optional plan item: native Safe destructive workflow (`SafeDestructiveScreen` stays classic with proven backup/restore guards and handoff; now VHDx-aware and module-compatible). All other TUI plan slices F0–F4 are implemented; manual visual acceptance is the only open gate.

---

# Active handoff — 2026-12-21 — TUI action buttons fixed + native disk selection

Branch `fix/p0-disk-identity-safety` (base `5d9c0ec`); `gh` is not authenticated, so these commits are local only (no push/PR/CI for them). Previous active audit-remediation section follows unchanged.

- **TUI native button clicks/Tab fix (done):** Root cause of dead buttons in native Terminal.Gui screens on Windows was two Terminal.Gui 2.2.2 behaviors: (1) a sibling `Button.IsDefault=true` in the same parent frame redirects `Command.Accept` from any non-default button to the default view and swallows the clicked button's `Accepted` event (`TryBubbleUp`/`DefaultAcceptHandler`, proven with a standalone probe); (2) `FrameView.TabStop = TabBehavior.NoStop` hides frame children from the Tab chain because `GetFocusChain` inspects only direct children (probe: Tab cycled TextField/ListView and skipped every button). `TuiGuiLayout.ConfigureFrame` now uses `TabBehavior.TabStop`; new `TuiGuiLayout.AddActionButtons` clears `IsDefault` and adds buttons; all native screens (About, Analysis, Backup, Cards, Certificates, Comparison, Dashboard, DiskSelection, History, Reports, Restore, Seek, Settings, SmartOverview, Surface) route their action buttons through it and no longer declare `IsDefault = true`. Tests: new `TuiGuiLayoutTests` 2/2 (sibling default click routing + Tab reaches frame buttons), updated `TuiDashboardTests` layout assertion; full `DiskChecker.Tui.Tests` **418/418**, build 0 warnings/0 errors. Commits: test `adc094a`, fix `82fcb2f`.
- **TUI native disk selection overview (F3 slice, done):** New `TuiGuiDiskSelection` (Terminal.Gui) replaces the classic screen when choosing "Výběr disku" in the dashboard: lists real disks from `ITuiDiskCache`, formats rows/detail in pure `TuiDiskSelectionModel` (real fields, `N/A` for missing values), synchronizes the selected disk to shared `TuiSelection`, loads selected-disk SMART health/grade off the UI thread (10 s timeout + generation guard, explicit loading/unavailable states), refreshes detection off the UI thread, offers native "Open SMART" navigation and classic handoff for lock/history actions; `TuiDashboardModel.FormatDetail` gained an explicit `smartLoading` state and `TuiDashboardModel.FormatRow` is shared. New locale keys cs/en/ar (4208 total): `Tui.DiskSelection.Native.{Loading,LoadFailed,Classic,Hint}`. Tests: `TuiDiskSelectionNativeTests` 4/4, `LocalizationCoverageTests` + navigation/dashboard suites green; full `DiskChecker.Tui.Tests` **418/418**, build 0/0. Commits: test `6d90c5c`, implementation `800327f`.
- **Not verified:** no live interactive TUI session or Windows visual acceptance was run in this session (no real disks, no production DB; all tests use synthetic data/temp DBs). Manual terminal check recommended on the maintainer's Windows Terminal.
- **Next action:** maintainer push + optional visual acceptance of dashboard/native screens (mouse clicks on all buttons, Tab/Enter, theme/ASCII fallback); remaining TUI F3/F4 candidates: native Terminal.Gui message/confirmation dialogs replacing Spectre prompts inside native screens, SMART trend history on native SMART overview; then Avalonia 1.0 gates A0/A1/A4.

---

# Active handoff — 2026-12-15 — audit remediation: P0 disk identity and safety (in progress)

Independent whole-codebase audit is recorded in [docs/AUDIT_2026-12-15_CS.md](docs/AUDIT_2026-12-15_CS.md) and its findings are mapped into the audit remediation queue in [IMPLEMENTATION_PLAN.md](IMPLEMENTATION_PLAN.md). Work is on local branch `fix/p0-disk-identity-safety` from master `6429e2c7c0a8d017e55d263c6b4158342e19cbe5`; base docs commits `617182d`, `b069d40`. Previous local branch `fix/avalonia-seek-chart-appearance` (commits `1f3693b`, `6e21f83`, `0bce576`) remains separate and unpushed. `gh` is not authenticated, so no push/PR/CI run exists for this branch yet.

Maintainer decisions for this queue: (1) never estimate/guess a physical or system disk target when identity is ambiguous; (2) keep planned PostgreSQL and SQL Server support — document current gaps and complete them via migrations, provider-neutral SQL and CI integration tests (AUD-P1-03), do not remove the providers from UI; (3) a grade lowered by critical-attribute ceilings is acceptable — prefer a transparent explanation of the cap over changing the measured score (AUD-P2-01); (4) no destructive experiments on real physical disks. Each finding was verified with a synthetic/mock reproduction test first (RED), then fixed and re-tested (GREEN), with separate logical commits.

Completed P0 slices (test-first commits in parentheses):
- **AUD-P0-01 Linux system-disk resolution (done):** inverse `lsblk -J -s` root stack (partition/LVM/mdraid/dm-crypt), fail-closed protect-all on unresolved; `LinuxSystemDiskProtectionTests` (`444100d`, `5c5feba`).
- **AUD-P0-02 Windows system-disk detection (done):** resolves actual `%SystemDrive%` via `Environment.SpecialFolder.Windows`/SystemDirectory, no `C:` hardcode or `PhysicalDrive0` fallback guess; `SmartCheckViewModel` uses `CoreDriveInfo.IsSystemDisk`; `WindowsSystemDiskDetectionTests` (`dc83bb5`, `b1df1cf`).
- **AUD-P0-03 Windows volume format guard (done):** removed `diskpart list volume` RAW fallback, disk-scoped PowerShell lookup, membership re-check before `format.com`, fail-closed `PhysicalDriveN` parsing; `WindowsVolumeFormatGuardTests` (`ab88b89`, `bc181b1`).
- **AUD-P0-04 Linux target identity (done):** `SanitizationTargetIdentity` threaded through `IDiskSanitizationService`, `SafeSanitizationPass`, Avalonia and TUI callers; `VerifyExpectedTargetAsync` checks path/capacity/serial (fresh `lsblk` OS identity or fresh SMART) before sanitize, after unmount and before partition, rejects missing/cached/changed identity and renamed paths; `WindowsDiskSanitizationService` also validates expected target snapshot against handle descriptor/fresh SMART. Tests: `LinuxTargetIdentityTests`, `SafeSanitizationPassTests`, existing Linux/Windows sanitizer tests (`dc63e1e`).
- **AUD-P0-05 seek timeout safety (done):** `SeekIoLease` serializes native I/O, stops loop on timeout/cancel, defers buffer/handle cleanup until in-flight P/Invoke drains; `SeekIoDrainTests` (`6f35ac4`, `63ff459`).
- **AUD-P0-06 unified lock identity (done):** `DriveIdentityResolver.IsSameDiskIdentifier`/`BuildLockIdentifier`/`IsLockedByAny` used by SettingsService, PhysicalTargetGuard, Avalonia and TUI; serial locks normalized, exact path fallback, no digit extraction, no Linux `PhysicalDrive0` default; `DiskLockIdentityTests` + guard/settings/TUI tests (`89cd8fd`, `7f2ed41`).
- **AUD-P0-07 Windows initial handle identity (done):** descriptor query for all buses (`IsUsb` flag), `EvaluateInitialIdentity` before first write requires reliable handle serial+capacity matching fresh SMART/disk size; mismatch/unavailable refuses; `WindowsInitialIdentityTests` (`35b43d0`, `0a849f1`).
- **AUD-P0-08 security (partial):** `SUDO_USER` safe resolver; backup credential scrub; at-rest secrets via `ISecretProtector`/`SystemSecretProtector` (Windows DPAPI, Linux Secret Service/`secret-tool` stdin) for SMTP password and secret-bearing DB connection strings, legacy migration, fail-closed unavailable errors and clear UI warnings (`SecretProtectorTests`, `EmailSettingsSecretStorageTests`, `SettingsSecretStorageTests`); privilege-separation plan in [docs/PRIVILEGE_SEPARATION_PLAN_CS.md](docs/PRIVILEGE_SEPARATION_PLAN_CS.md). **Remaining:** privilege separation stages 1–3 (new `DiskChecker.Platform.Linux`, D-Bus/polkit helper + IPC client, unprivileged GUI/read-only fallback); Linux GUI still requires euid 0 and needs real Linux D-Bus/polkit + packaging verification.
- **AUD-P1-08 Windows volume label (done):** validated/normalized label applied consistently in diskpart script and `format.com` via `ArgumentList`; `WindowsVolumeLabelTests` + `WindowsVolumeFormatGuardTests` (`384d387`).
- **AUD-P1-01 shared scoring (partial):** Core `SeekScoring`, `SafeDestructiveScoring`, `AbsoluteDestructiveScoring`, `ScoreGradeBands` used by Avalonia and TUI; surface legacy/card share `BuildCombinedSurfaceScoreBreakdown`; tests `SharedScoringTests`, `SurfaceScoringConsistencyTests`, `SeekTestScreenTests` (`aeb08d5`). Remaining: TUI SafeDestructive persistence through shared Application service.
- **AUD-P1-02 analysis performance (done):** count-only repository methods (`CountAsync`) for summaries, archive-first `GetAnalysisDataAsync` avoiding SQLite telemetry load, cancellation tokens; `TestAnalysisDataServiceTests` (`c35f189`).
- **AUD-P1-05 persistence consistency (partial):** atomic relational surface legacy+card save, no swallowed exceptions, `Phase`-based write/read split, summary-only `SeekResultsJson` with downsampled certificate points; tests `SurfaceScoringConsistencyTests`, `SeekResultStorageTests` (`3a4b871`). Remaining: single authoritative sample copy migration (legacy SurfaceSamples vs session samples), TUI SafeDestructive shared persistence.
- **AUD-P1-06 honest derived data (done):** synthetic temperature removed, real OS RAM detection (`SystemMemory`), shared `SafeDestructiveHealth` enum mapping; nullable `SurfaceTestSampleRecord.Temperature` with one-time SQLite table rebuild preserving rows/FKs/indexes, persistence stores `NULL` instead of 0, archive round-trip preserved; `SystemMemoryTests`, `TestAnalysisDataServiceTests`, `SurfaceTemperaturePersistenceTests`, `SchemaCompatibilityPatcherTests` (`f5ad23e`).
- **AUD-P1-07 UI/threading robustness (done):** `NonBlockingUiActionDispatcher` for safe-destructive progress, per-test sleep session with non-fatal detailed warning (Windows/Linux), single-flight Avalonia `DiskCacheService` and TUI `TuiDiskCache`, parallel stderr read; async `DatabaseStartupService` (EnsureCreatedAsync + patcher off UI thread, localized visible error dialog + shutdown instead of blocking startup); `UiThreadingRobustnessTests`, `PowerSessionGuardTests`, `WindowsPowerSessionTests`, `DatabaseStartupServiceTests` (`42d5962`, `ea086f0`, `bc2e700`).
- **AUD-P1-04 localization (done in audit scope):** `QualityCalculator` warning and `TestAnalysisDataService` SMART notes/summary (`SharedLayerLocalizationTests`, `c38f18b`); completion notification status/subject/HTML body and `ReportGenerationService` terminal reports (`CompletionEmailLocalizationTests`, `ReportLocalizationTests`, `ee894f2`, `18842a2`); legacy `TestReportAnalysisService` (`AnalysisReportLocalizationTests`, `3461ed4`); completion e-mails honor `ReportLanguage` via explicit-locale lookup without changing UI locale (`e87ae5b`); `AnalysisViewModel` and `SafeDestructiveTestViewModel` statuses/details/logs/certificate texts localized with cs/en keys and Czech fallback (`EnglishLocaleLeakageTests` verifies en catalogue has no Czech leakage and required keys exist in cs/en, `5bb7ad5`). Follow-up outside audit scope: other Avalonia ViewModels (Backup/Restore/SmartCheck/ExportImport/Report etc.) still contain legacy hardcoded Czech status strings.
- **TUI dashboard shortcuts:** F5 refreshes disks, Esc exits; pure map `TuiDashboardShortcuts` tested in `TuiDashboardTests`; hint localized (`371472e`).
- **TUI dashboard command palette:** Ctrl+P focuses the accent-insensitive screen filter `TuiCommandPalette.Filter` (label or id); Enter/Open respects the filtered list; empty state localized; tests `TuiDashboardTests` 13/13 (`4a853e8`).
- **TUI ASCII fallback:** dashboard rows/detail/status/title use `TuiDashboardFormats` (`·`/`●`/`—` vs `|`/`*`/`-`) based on `TuiThemeManager.SupportsUnicode`; tests `TuiDashboardTests` 14/14 (`c452931`).
- **TUI F3 first native screen:** `TuiGuiAbout` opens from dashboard in Terminal.Gui with real system/runtime info, licenses and destructive warning; `TuiAboutModel.BuildLines` pure/tested (`TuiAboutNativeTests` 2/2); classic About remains for `--screen`/`--classic` (`81557c4`).
- **TUI dashboard selection sync:** selected dashboard disk is propagated to shared `context.Selection` via `TuiDashboardModel.SynchronizeSelection`; same disk preserves selected card id, different disk resets it (`TuiDashboardTests` 15/15, `5691484`).
- **TUI native SMART overview:** `TuiGuiSmartOverview` opens for the selected disk, loads real SMART asynchronously (10 s timeout + generation guard), shows summary and ID-sorted attributes with `N/A` for missing values and explicit unavailable/no-disk states; "More actions (classic mode)" hands off to the classic SMART screen, Back/Esc returns to dashboard; `TuiSmartOverviewTests` 3/3, full TUI suite 340/340 (`672e209`).
- **TUI native quick settings:** `TuiGuiSettings` cycles and saves language, terminal theme, certificate/report language and logging immediately; advanced settings (database, backups, email) hand off to the classic Settings screen; pure `TuiSettingsOverviewModel` cycles/descriptions tested in `TuiSettingsNativeTests` 2/2; full TUI suite 342/342 (`925c31f`).
- **TUI native reports overview:** `TuiGuiReports` asynchronously loads real persisted cards/sessions, filters by model/serial/type/grade/date, shows row list and KPI detail with `N/A` for missing temperatures; "Classic actions" hands off to the classic Reports screen (full report, certificate PDF, delete); Back/Esc returns to dashboard; `TuiReportsModel` pure filtering/formatting tested in `TuiReportsNativeTests` 3/3; full TUI suite 345/345 (`641367d`).
- **TUI native seek test with live measurement:** `TuiGuiSeek` runs the real `SeekTestService` with SMART recommendation; measurement callback only updates thread-safe `TuiSeekProgressState` and bounded `TuiLiveSeries`, UI polls via Terminal.Gui timeout (no UI dispatch from measurement thread); live `TuiSparkline` (Unicode/ASCII, gaps for errors), progress/ETA and result metrics; Stop/Esc cancels safely, completed results persist session/samples/certificate through shared `SeekResultPersistenceService` (classic `SeekTestScreen` refactored to use it), classic handoff preserves custom patterns/detail; `TuiSeekNativeTests` 4/4, `SeekTestScreenTests` 11/11, full TUI suite 349/349 (`ad31d8c`, `59df2d2`).
- **TUI native read-only surface screen:** `TuiGuiSurface` runs real non-destructive full or 512 MB read scans with live throughput sparkline (`TuiLiveSeries` + `TuiSurfaceProgressState`, Terminal.Gui timeout polling, no UI dispatch from progress reporter), progress/ETA and result metrics; Stop/Esc cancels safely; completed runs persist through shared `SurfaceResultPersistenceService` and `TuiSurfaceResultMapper` (classic `SurfaceTestScreen` refactored to use them); write+verify and sanitization intentionally remain classic-only with their confirmations/guards; `TuiSurfaceNativeTests` 4/4, `SurfaceTestScreenTests` 7/7, full TUI suite 353/353 (`23259c7`, `ee41779`).
- **TUI native certificate browser:** `TuiGuiCertificates` asynchronously loads real persisted cards/certificates, filters by model/serial/number/grade, shows rows and real detail (number, disk, test/grade/score, generation date, duration/errors, recommendation, notes); PDF export/technician assessment/card opening hand off to the classic certificate browser; Back/Esc returns to dashboard; `TuiCertificatesModel` pure filtering/formatting tested in `TuiCertificatesNativeTests` 4/4; full TUI suite 357/357 (`b2591e9`).
- **TUI native disk cards overview:** `TuiGuiCards` asynchronously loads real persisted cards, filters by model/serial/notes/grade, shows rows with archived/locked tags and real detail (identity, path, capacity, type/interface, grade/score, test count, created/last tested dates, archive state/reason, notes) with `N/A` for missing values; selected card syncs to `context.Selection.SelectedDiskCardId`; archive/restore, notes, card detail, certificate and duplicate maintenance hand off to the classic cards screen; `TuiCardsModel` pure filtering/formatting tested in `TuiCardsNativeTests` 4/4; full TUI suite 361/361 (`273b940`).
- **TUI native history overview:** `TuiGuiHistory` asynchronously loads real reports from `TestHistoryService` (falls back to legacy `HistoryService` when no reports exist), filters by disk/serial/type/grade/date, shows rows and real detail (date, disk, test type, rating, health, errors, duration, serial, notes) with `N/A` for missing values; detail/certificate, delete and clear remain in classic History via handoff; `TuiHistoryModel` pure filtering/formatting tested in `TuiHistoryNativeTests` 4/4; full TUI suite 368/368 (`023e29a`).
- **TUI native read-only restore overview:** `TuiGuiRestore` scans attached volumes via `TuiImageBackupService.ScanBackups` off the UI thread, filters by model/source drive/date/mode/folder, shows rows and real detail (source, date, mode, size, parts, unreadable bytes, SHA-256 or `N/A`, image availability, folder); native mode never writes to disks — actual restore/manual manifest stay in classic Restore via handoff; `TuiRestoreModel` pure filtering/formatting tested in `TuiRestoreNativeTests` 4/4; full TUI suite 372/372 (`c4529e3`).
- **TUI native two-disk comparison:** `TuiGuiComparison` loads active tested cards, filters by model/serial/grade, lets the operator pick Disk 1 and Disk 2 (rejects the same disk), calls shared `IDiskComparisonService.CompareAsync` and `ComparePerformanceAsync`, and renders ranking (grade, score, write/read only when actually measured else `N/A`, errors, recommendation) plus real performance comparison; read-only native mode, multi-disk 2–5/classic detail stay in classic Comparison via handoff; `TuiComparisonModel` pure filtering/formatting tested in `TuiComparisonNativeTests` 4/4; full TUI suite 376/376 (`606377a`).
- **TUI native analysis overview:** `TuiGuiAnalysis` asynchronously loads real stored measurements via `ITestAnalysisDataService`, filters by disk/serial/type/grade, shows rows and real detail (disk/serial, test/grade/score/duration, telemetry/anomaly/stall/seek counts, SMART summary and trends via `SmartTrendService`, top anomalies with phase/range/avg/max speed/deviation/severity/defect type, top stalls with phase/range/duration/bytes); missing data explicitly unavailable/`N/A`; charts/zoom/event detail stay in classic Analysis via handoff; `TuiAnalysisModel` pure filtering/formatting tested in `TuiAnalysisNativeTests` 4/4; full TUI suite 380/380 (latest commit).
- **TUI native backup readiness overview:** `TuiGuiBackup` loads the selected source disk and writable target volumes off the UI thread, switches Raw/VHDx mode, computes required space, free space and system reserve, explicitly reports fit yes/no and readiness/warning; native mode writes nothing — actual backup (including file-level folder selection, confirmation and progress) stays in classic Backup via handoff; `TuiBackupModel` pure formatting tested in `TuiBackupNativeTests` 4/4; full TUI suite 384/384 (latest commit).
- **Audit P2 cleanup (2026-12-16):** AUD-P2-01 transparent grade-ceiling explanation (measured score unchanged; localized reasons in SmartCheck panel, text certificate and session findings; `GradeCeilingExplanationTests` 3/3); AUD-P2-02 media classification (`rotation_rate` parser + declared type + rotational/SSD attribute rules; `MediaCategoryClassificationTests` 4/4 + parser test); AUD-P2-03 live file logger driven by `EnableLogging`/`LogLevel` under `<settings>/logs/`, wired into Avalonia and TUI hosts, Avalonia Settings UI controls added (`FileLoggerProviderTests` 1/1); AUD-P2-04 unified persisted SMART cache TTL setter and removed `TestDiskProvider` stub; AUD-P2-05 performance test robust 50 samples/s floor within 60s timeout. Latest verification: build 0/0; full TUI suite 388/388; full `DiskChecker.Tests` 1100 passed / 4 skipped / 1 failed (`SettingsViewModelInteractionTests.SmtpConfigurationStoresChangesWithoutExposingStoredPassword`, pre-existing test-isolation flake that passes alone).
- **TUI dashboard live measurement activity panel:** `TuiMeasurementActivityTracker` thread-safe mailbox (brief lock only, no UI calls from measurement callbacks) written by native Seek (`progress`, average latency) and Surface (`percent`, phase, throughput) and read by dashboard `TuiDashboardModel.FormatActivity`; dashboard updates the panel every second via `Application.AddTimeout`, shows real values with `N/A` for missing fields and honest `no active measurement` when idle, clears on completion/cancellation/error; tests `TuiMeasurementActivityTests` 3/3, full TUI suite 388/388 (latest commit).
- **Arabic localization shipped:** complete `Locales/ar.json` (3737 keys, Modern Standard Arabic; placeholders/newlines/technical terms preserved, Arabic date format) auto-discovered in Avalonia and TUI menus as `العربية (RTL)`; tests `ArabicLocaleTests` 5/5, `TuiArabicLocaleTests` 1/1, `LocalizationCoverageTests` 2/2 generalized to every shipped dictionary, full TUI suite 388/388. Manual RTL/terminal acceptance checklist in `docs/LOCALIZATION_RTL_ACCEPTANCE_CS.md` (visual results pending real environment).
- **P2-06/P2-07/P2-08 complete:** AUD-P2-06 (async certificate destination + generator split into core/Rendering/Grading/Images partials, 52 certificate tests green), AUD-P2-07 (analysis cancellation, diagnostic debug output replacing empty catches), AUD-P2-08 (complete Avalonia localization sweep across ViewModels, converters, controls and services; 4174 cs/en/ar keys; `AvaloniaLocalizationLeakageTests` guard; full Avalonia suite 1104 passed / 4 skipped, full TUI suite 388/388). P2-09 automated part complete (complete Arabic catalogue, dynamic menus, RTL FlowDirection, automated RTL/Arabic tests); only manual visual RTL/terminal acceptance in `docs/LOCALIZATION_RTL_ACCEPTANCE_CS.md` remains user-side.
- **A1 chart appearance — standalone seek slice (2026-12-17):** `SeekTestViewModel` reloads persisted `ChartAppearanceSettings` on navigation and before each test; live latency line and normal final scatter points use the configured `Seek` colour/width/pattern via `ChartStrokeFactory`, semantic outlier/reference colours remain, invalid settings fall back to default; tests `SeekChartAppearanceTests` 2/2 plus navigation/surface appearance 9/9, build 0/0. Commits `108030e` (seek), `4dbe75b` (TUI navigation audit: classic Backup/Restore/Settings now expose Navigace, localized labels, dashboard covers all 16 screens; tests 4/4 + screen suites), `c4e5a78` (analysis curves use PreviousWrite/PreviousRead/Seek styles via AnalysisView bindings; `AnalysisChartAppearanceTests` 2/2). TUI dashboard live measurement charts `TuiMeasurementActivityTracker` now records bounded 120-sample throughput/latency ring buffers alongside the current activity snapshot (missing values stay `null` gaps, cleared on start/complete); dashboard adds a two-line live sparkline panel (`TuiDashboardModel.FormatActivityCharts`, Unicode/ASCII via `TuiSparkline`, `N/A` when no real sample, localized idle text) updated by the 1 s `Application.AddTimeout` without touching measurement threads; layout reserves height for disk list/detail/activity/chart inside the inset body. `TuiHost` now registers `ISmartaProvider` as singleton for the same cache reuse as Avalonia. Tests: `TuiMeasurementActivityTests` 5/5, targeted dashboard/live-chart/localization suite 30/30; build 0/0. Remaining TUI: visual acceptance, optional native destructive workflows; docs updated. `ISmartaProvider` now registered as singleton so SMART cache survives navigation; Windows/Linux providers cache raw `smartctl -j -a` JSON (attributes + self-test log/status reuse one process), serialize smartctl per device, expire negative cache in 30 s and never cache cancellation/permission failures; raw smartctl output goes through the provider with 2-minute cache and device lock. `SmartCheckViewModel` uses generation-guarded cancellation (stale loads cannot clear the latest spinner/status), 30 s timeout, stage statuses (`Načítám SMART data / atributy / self-test log`) mirrored into the main status bar, SMART panel loading overlay, selectable disk list during SMART load, navigation allowed during SMART load; missing SMART data shows `-` instead of fake zeros. TUI dashboard content is placed inside a 1-cell inset body so list/detail labels no longer draw over the `Detekované disky` FrameView border. Tests: `SmartCheckResponsivenessTests` 2/2, targeted provider/cache/localization/dashboard tests 28/28 + 15/15; build 0/0. Needs user visual verification on Windows/USB bridge and TUI terminal. Settings chart appearance now includes a graphical accessible colour palette next to the retained HEX entry and a live `<Path>` sample preview for all five styles (active/previous write/read, seek) reflecting colour, width and solid/dashed/dotted pattern. Preview width parsing accepts current/invariant culture and clamps to 1–8; draft reset reverts appearance only; palette/HEX selection stays in sync. New `ChartAppearanceEditorTests` 3/3 cover palette/HEX sync, preview bounds/patterns, persistence and reset; `SurfaceChartAppearanceTests`, `SettingsViewBindingTests`, Arabic locale and leakage guard pass (13/13 targeted), solution build 0/0. Commit `cdf3172`. Remaining A1 slices: standalone seek style, history/analysis charts, chart technology audit; manual visual check in light/dark themes.
- **TUI interactive bugfix pass (2026-12-17):** root cause of non-working native buttons/selection was `TuiGuiLayout.CreateBody` setting `FrameView.CanFocus = false` on a parent container, which made Terminal.Gui reject `SetFocus` for every descendant button/list; additionally `Button.DefaultShadow` (Opaque) made every button two rows high and overlap adjacent rows/hints, and `FrameView.DefaultBorderStyle` (Rounded/tab title) misaligned titles and borders. Fixes: module initializer sets `FrameView.DefaultBorderStyle = LineStyle.Single` + `Button.DefaultShadow = ShadowStyles.None`; `TuiGuiLayout.ConfigureFrame` uses single-row thickness-1 title border with focusable, non-tabstop frame; `CreateBody` returns the configured frame with direct focusable children (used by all native screens: backup/restore/cards/history/reports/certificates/comparison/analysis/seek/surface/smart/settings/dashboard). Dashboard layout: explicit search label + field, non-overlapping navigation/content/actions heights, Actions panel height 6 with button row, localized keyboard hints and status row inside panel; selected disk re-applied after first layout and preserved through shared `TuiSelection` (no reset on navigation/refresh). Seek: type button now starts with real localized type label, defaults to FullStroke, cycles Full Stroke (V profile) → Random → Skip, V-profile description retained; Surface full WriteVerify button (zeros once + verify + partition offer) and Classic actions/More actions/Settings quick buttons now visible and clickable. SMART overview actions/certificate visible and focusable; classic handoff opens classic screen. Tests: `TuiDashboardTests` 18/18 (incl. focusable frame/flat border, hint coverage), full TUI suite **411/411**, build 0/0. Manual terminal visual check still recommended by maintainer.
- **A3 completed (2026-12-17):** remaining displayed-setting consumer gaps fixed: TUI `AnalysisScreen` now reads persisted `AnalysisWorkspaceMode` on entry; `Compact`/`Full` override terminal width, `Auto` chooses width >= 150; tests `CompactWorkspacePreferenceOverridesWideTerminal`, `FullWorkspacePreferenceForcesFullLayoutOnNarrowTerminal` (`AnalysisScreenTests` 14/14). Certificate report fallback for unsupported locales (`ar`/`de`/`fr` app/preference) locked by `CertificateReportFallsBackSafelyForUnsupportedLocales` in `LocalizedCertificateCategoryTests`. A3 audit closed: SMART TTL/timeout, TUI language persistence/reset, workspace mode, export/certificate paths, logging, SMTP recipient/PDF attachment, USB retry, database provider/connection and backup/restore are wired to real consumers; SMTP/language/import-export/backup/recovery suites and 71/71 targeted settings/email/backup/certificate tests green; build 0/0. No secrets or real serials in fixtures. Remaining: A0/A1 manual visual checks and A4 release gates.
- **A3 settings audit progress — TUI language choice persistence + reset runtime apply (2026-12-17):** TUI Settings applied language immediately via `Locale.SetLocale` but only called `SetLanguageAsync` on explicit Save, so Back after choosing a language left UI in the new language until restart and then reverted. `ChooseLanguageAsync` now persists the chosen language immediately (localized error + old locale kept if persistence fails), and TUI Reset re-applies default language and SMART runtime cache TTL/probe timeout to the provider. New test `LanguageChoiceIsPersistedEvenWhenLeavingWithoutSave`; TUI `SettingsScreenTests` 16/16. Reviewed A3 SMTP PDF attachment/language separation and import/export/backup/recovery paths: existing tests cover valid/missing PDF, SMTP rejection, independent report language, historical import remapping/rollback/cancellation, backup credential scrubbing and recovery journal; no further defect in those paths.
- **A3 settings audit progress — SMART runtime settings wired (2026-12-17):** persisted `SmartCacheTtlMinutes` was not applied when providers were created (Windows only read appsettings, Linux always 2 min) and `SmartProbeTimeoutSeconds` had no consumer while TUI displayed an unimplemented parallelism control. Added `IAdvancedSmartaProvider.SetProbeTimeoutSecondsAsync` (default interface no-op), `SmartProviderSettings.ApplyPersisted/ApplyPersistedAsync`, provider factories in Avalonia `App.axaml.cs` and TUI `TuiHost.cs` apply persisted TTL+timeout, Windows/Linux providers clamp values and use `_probeTimeout` for smartctl process timeouts (Windows retry probe keeps 8 s cap), Avalonia `SettingsViewModel` (save + reset) and `SmartCheckViewModel` timeout setter and TUI `SettingsScreen.SaveAsync` apply runtime values, and TUI no longer displays/saves the unimplemented parallelism edit control (persisted key remains). Tests: `SmartProviderSettingsTests` 2/2, `SettingsRuntimeApplicationTests` 1/1, `SettingsScreenTests` 15/15, build 0/0. Remaining A3: SMTP PDF attachments, import/export, backups/storage/recovery, language/report-language and error paths.
- **AUD-P1-03 progress — live integration test harness + CI workflow (2026-12-17):** `DatabaseProviderIntegrationTests` runs live PostgreSQL/SQL Server checks only when `DISKCHECKER_TEST_POSTGRES` / `DISKCHECKER_TEST_SQLSERVER` env connection strings are set (otherwise `Assert.Skip`): applies migrations twice, inserts/read/deletes a synthetic `DiskCard`, runs `DatabaseWritePreflight.CheckAsync`. SQL Server helper creates the named test database via `master` when absent (disposable test DB only; never drops databases). New workflow `.github/workflows/database-provider-tests.yml` provisions `postgres:16` and `mssql/server:2022-latest` service containers with synthetic test-only credentials and runs the filtered tests. Local run: skipped 2/2; not executed against live server or CI yet. P1-01 and P1-05 marked complete in plan based on recorded shared persistence/single-copy tests.
- **AUD-P1-03 progress — provider-neutral SQL + migrations (2026-12-17):** `DiskCardRepository` downsampling queries no longer hard-code `LIMIT` (`RowLimitClause`: SQLite/PostgreSQL `LIMIT`, SQL Server `OFFSET 0 ROWS FETCH NEXT @maxPoints ROWS ONLY`); legacy `PRAGMA table_info` probe returns true on non-SQLite. Initial EF Core migration `20261217100421_InitialCreate` generated and stripped of SQLite-specific types/autoincrement annotations; `DatabaseSchemaInitializer.InitializeAsync` replaces `EnsureCreated`+patcher at Avalonia/TUI startup, preserves legacy SQLite DBs via patcher + `__EFMigrationsHistory` baseline, and runs `MigrateAsync` for new SQLite/PostgreSQL/SQL Server DBs. Non-SQLite `DatabaseWritePreflight` now performs rollback-only transactional create+insert probe with provider-safe identifier quoting. Tests: `DatabaseSchemaInitializerTests` (fresh SQLite migration, legacy EnsureCreated baseline with data preserved, PG/SQL Server script generation) + `ProviderNeutralSqlTests` 8/8 green; Avalonia startup/preflight/patcher tests 16/16; TUI smoke 15/15; build 0/0. Limitations documented in `docs/DATABASE_PROVIDERS_CS.md` (SQLite-only backup UI, legacy patcher SQLite-only, live server/CI integration pending, no live PostgreSQL/SQL Server execution yet). Note: `Microsoft.EntityFrameworkCore.Design` added as PrivateAssets design-time package; `dotnet-ef` 10.0.9 installed locally for migration generation.
- **A2 completed (2026-12-17):** final certificate output consistency: `CertificateViewModel.LoadCertificateAsync` only attaches linked session if its `DiskCardId` matches the certificate card, fallback initial session never bypasses that; `HydrateCertificateForOutputAsync` verifies the session belongs to the certificate disk before PDF/print and throws localized `CertificateView.Error.SessionMismatch` (cs/en/ar, 4186 keys); TUI `CertificateScreen` mirrors guard. Tests: `CertificateSelectionConsistencyTests` 3/3 + preview/navigation 7/7 (9/9 combined), `CertificateScreenTests` 9/9. A2 verification: `dotnet build DiskChecker.slnx` 0/0; full `DiskChecker.Tests` **1119 passed / 4 skipped**; full `DiskChecker.Tui.Tests` **400 passed**; policy thresholds covered by `ReallocationPolicyRegressionTests`. Manual visual/real-device acceptance remains tracked under A0/A4.
- **A2 TUI sanitization persists measured telemetry (2026-12-17):** TUI `SurfaceTestScreen` previously saved sanitization sessions with `writeSamples: null, readSamples: null` while showing live charts. It now records bounded (max 4096/phase) downsampled `SpeedSample`s from every 0.5% progress/ stall update using synchronous `InlineProgress`, and passes them to `DiskCardTestService.SaveSanitizationAsync`; test verifies the stored session has non-empty `WriteSamples` and `ReadSamples`; `SurfaceTestScreenTests` 8/8 green.
- **A2 TUI certificate view mixed measurement-ID guard (2026-12-17):** `CertificateScreen.LoadAsync` no longer lets an explicitly selected persisted `DiskCertificate` borrow an unrelated `SelectedTestSessionId`: mismatched session is cleared, selected-session fallback only runs without a persisted certificate, linked session is rechecked against `DiskCardId`, and initial `_sessionId` comes only from the certificate's own session (or selected session for unsaved previews). New `CertificateScreenTests.LegacyCertificateDoesNotBorrowUnrelatedSelectedSession`: legacy certificate resolves card A, clears session 99 of card B; all `CertificateScreenTests` + `CertificateBrowserScreenTests` 17/17 green.
- **A2 certificate view mixed measurement-ID guard (2026-12-17):** `CertificateViewModel.LoadCertificateAsync` no longer attaches an unrelated `SelectedTestSessionId` to an explicitly selected persisted certificate: mismatched session is cleared, selected-session fallback only runs when no persisted certificate is selected, initial detail session prioritizes the certificate's own `TestSessionId`, and graph data only borrows `SelectedTestSessionId` for unsaved previews (`certificate.Id <= 0`). Prevents certificate A being shown/exported with disk B/card B graph or session detail. New `CertificateSelectionConsistencyTests` verifies legacy certificate stays on its own disk and never queries the unrelated session; certificate view/navigation tests 8/8 green.
- **A2 TUI SurfaceTest destructive target guards (2026-12-17):** `SurfaceTestScreen` destructive `WriteVerify` and sanitization refuse system disks, capture `PhysicalTargetIdentity` before confirmation, and invoke `PhysicalTargetGuard.VerifyAsync` after confirmation/before runner or sanitize I/O; identity refusal is displayed via error dialog instead of escaping. New test `SurfaceTestScreenTests.SwappedDiskIdentityAbortsDestructiveWriteAndSanitization` proves zero runner/sanitize calls on a swapped disk; `SurfaceTestScreenTests` 8/8 green, TUI builds 0/0.
- **A2 TUI AbsoluteDestructive fresh identity guard per destructive phase (2026-12-17):** `AbsoluteDestructiveScreen` captures `PhysicalTargetIdentity` before the destructive confirmation and re-verifies with `PhysicalTargetGuard` immediately before every sanitization pass and every seek phase; a swapped/replaced disk aborts before I/O. New test `AbsoluteDestructiveScreenTests.ChangedDiskIdentityAbortsBeforeDestructiveSanitization` asserts `SanitizeDiskAsync`/partition are never called on mismatch; whole `AbsoluteDestructiveScreenTests` 8/8 green; TUI builds 0/0.
- **A2 TUI post-test partition preparation fresh identity guard (2026-12-17):** TUI `PostTestPartitionPreparation.OfferAsync` accepts a `verifyTarget` callback run after final destructive confirmation and before `CreatePartitionWithFileSystemAsync`; `AbsoluteDestructiveScreen` and `SurfaceTestScreen` pass a `PhysicalTargetGuard` bound to captured `PhysicalTargetIdentity`, so a changed/replaced disk fails closed before GPT/format I/O. Dialog strings now use shared localized `PostTest.*` keys instead of hardcoded Czech. `PostTestPartitionSafetyTests` 1/1 verifies the guard throws and `CreatePartitionWithFileSystemAsync` is never called; TUI project builds 0/0.
- **A2 Avalonia restore re-verifies backup image checksum (2026-12-17):** `SafeDestructiveTestViewModel.RunRestorePhaseAsync` now calls `VerifyBackupImageBeforeRestoreAsync` before opening the backup/target streams: requires `_backupVerified` and non-empty SHA-256, checks image region length, recomputes region SHA-256 with `ComputeFileRegionSha256Async` and fails closed with localized `SafeDestructive.RestoreVerify.BackupChanged` on mismatch; applies to normal and emergency restore. TUI `RunTestAsync` additionally refuses destructive work unless backup is verified with checksum. New keys `SafeDestructive.RestoreVerify.{BackupChanged,RecheckingBackup,LogBackupRechecked}` cs/en/ar (4185 keys); `SafeDestructiveRestoreIntegrityTests` 2/2 (tampered image rejected, prefixed intact region accepted) + backup UI/localization/leakage 10/10; build 0/0.
- **A2 TUI safe-destructive backup integrity before restore (2026-12-17):** `TuiSafeWorkflowService.RestoreVerifiedAsync` re-verifies backup SHA-256 and region length right before target I/O and aborts with `InvalidDataException` on changed/truncated image; classic TUI `RunRestoreAsync` requires `backup.Verified` and uses the verified restore path, emergency restore does the same; new localized `Tui.SafeDestructive.Error.BackupChanged` cs/en/ar (4182 keys); `TuiSafeWorkflowIntegrityTests` 2/2 (tampered image never opens target stream, intact image restores/verifies), SafeDestructiveScreen + localization tests 19/19; build 0/0.
- **AUD-P1-05 single sample copy (2026-12-17):** legacy `SurfaceTestPersistenceService.SaveAsync` now calls `DiskCardTestService.SaveSurfaceTestAsync(..., persistSamplesInSession: false)` so samples live only in `TestRecord.SurfaceSamples` for the legacy/archive path; modern card path (Avalonia/TUI) continues storing exactly one copy in the session owned collections. `SurfaceScoringConsistencyTests` asserts legacy record has all samples while session Write/Read/Temperature collections are empty; surface/large-scale/temperature tests 16/16 green. Historical duplicate rows are left untouched (no destructive rewrite). Build 0/0.
- **AUD-P1-01 shared SafeDestructive persistence pipeline (2026-12-17):** `SafeDestructiveResultPersistenceService` centralizes card resolution, session save, base certificate generation, caller configuration and certificate linking/save; classic TUI `SafeDestructiveScreen` resolves it from DI (no direct repository/generator persistence), registered scoped in Avalonia and TUI hosts; `SafeDestructiveResultPersistenceServiceTests` 2/2 (ordered persistence/linkage + configuration failure leaves no certificate), solution build 0/0; commit `622b25f`.
- **Dynamic language discovery + RTL foundation (Avalonia + TUI):** shared Core `LanguageCatalog` reads `Locales/languages.json` (185 languages with native names and `rtl` flags) and discovers available `Locales/*.json` dictionaries, excluding the metadata file; adding a dictionary (e.g. `ar.json` in future) automatically exposes it in Avalonia header/Settings menus and TUI classic/native Settings with native name and `(RTL)` marker; `LocaleService`/`TuiLocaleService` expose `GetAvailableLanguages`/`IsRightToLeft`; Avalonia applies `FlowDirection` to MainWindow and dialogs; tests `LanguageCatalogTests` 4/4, updated `TuiLocaleServiceTests`/`TuiSettingsNativeTests`, full TUI suite 364/364. Full Arabic dictionary and visual RTL acceptance tracked as AUD-P2-09 in `IMPLEMENTATION_PLAN.md`.
- **TUI theme persistence:** `ISettingsService.GetTuiThemeAsync`/`SetTuiThemeAsync` (default `auto`, normalized dark/light/contrast, persisted `TuiTheme`, reset to auto); TUI Settings selects theme and applies it on save/reset; dashboard theme button persists the choice; startup applies persisted theme (`auto` honors `DISKCHECKER_THEME`); tests `SettingsServiceTests`, `SettingsScreenTests`, `TuiThemeTests` (`c0c5b9d`).
- **TUI 1.0 redesign F0/F1 + F2 slices:** Terminal.Gui 2.2.2 (MIT; 2.6.0 rejected due vulnerable `System.Text.Json 11.0.0`) default interactive dashboard with real disk inventory, navigation, theme toggle, responsive wide/narrow layout, refresh, `--classic`/`--screen` fallback; theme engine + fallback; dashboard selection shows real selected-disk details (name, path, capacity, interface, serial, firmware, SMART availability, volume count, flags) with `N/A` for missing values and no invented measurements; selected SMART-capable disk asynchronously loads real SMART summary (temperature, shared health classification, power-on hours) without blocking UI/measurement, shows `SMART data: unavailable` while/if unavailable; updated on selection/refresh; returning via Back on the root classic screen reopens the Terminal.Gui dashboard (classic `--classic`/`--screen` unchanged, `TuiShell.ReturnToDashboardExitCode`, `0e84110`); bounded thread-safe `TuiLiveSeries` ring buffer + `TuiSparkline` Unicode/ASCII renderer with honest missing gaps and `N/A` for no real samples (`98deb91`, `TuiLiveChartTests` 7/7); `TuiDashboardTests` 15/15, `TuiShellNavigationTests` 8/8; docs [docs/TUI_REDESIGN_PLAN_CS.md](docs/TUI_REDESIGN_PLAN_CS.md), credits in About/`THIRD-PARTY-NOTICES.md` (`135d4fc`, `f0aca31`, `93af0c7`, `479d27c`). Remaining: remaining native Terminal.Gui screens (backup creation, destructive workflows intentionally classic for confirmations/safety), manual visual RTL/terminal acceptance results from `docs/LOCALIZATION_RTL_ACCEPTANCE_CS.md` in SSH/Windows Terminal/Linux terminals.

Latest language/RTL slice verification: `dotnet build DiskChecker.slnx` 0 warnings / 0 errors; full `DiskChecker.Tui.Tests` 364/364 passed; targeted Avalonia language/settings/localization tests (`LanguageCatalogTests`, `SettingsViewModelInteractionTests`, `SettingsViewBindingTests`, `AvaloniaKeyLocalizationTests`, `EnglishLocaleLeakageTests`) 15/15 passed; full `DiskChecker.Tests` 1086 passed, 4 skipped, 2 failed — known timing-sensitive `LargeScalePersistenceTests.SavePerformance_ScalesLinearly` (AUD-P2-05) still fails intermittently when tests run together. All language tests use synthetic dictionaries in temp folders.

Verification: `dotnet build DiskChecker.slnx` 0 warnings / 0 errors; full `DiskChecker.Tests` 1071 passed, 4 skipped, 1 failed in this run (known flaky timing `LargeScalePersistenceTests.SavePerformance_ScalesLinearly`, AUD-P2-05; targeted `LargeScalePersistenceTests` 10/10 passed), full `DiskChecker.Tui.Tests` 317 passed, 0 failed; targeted `SurfaceTemperaturePersistenceTests` + `SchemaCompatibilityPatcherTests` 7/7, `DatabaseStartupServiceTests` 2/2, `TuiDashboardTests` 11/11, `SharedLayerLocalizationTests` + related analysis/thermal tests 16/16. All new tests use synthetic data/temp files/fakes; no physical disk, production DB or recovery artifact was touched. Maintainer completed a full real-disk destructive test on branch head with certificate generation (reported clean; not independently re-verified here).

Next action: (1) finish remaining P1 items: single sample copy migration + TUI SafeDestructive shared persistence (P1-05), localization/RTL foundation (P1-04), PostgreSQL/SQL Server migrations+CI (P1-03); (2) continue TUI redesign F2–F4: live SMART/test state panel, live charts from ring buffers, native Terminal.Gui screens, command palette/shortcuts, visual acceptance; (3) leave AUD-P0-08 privilege separation for native Linux D-Bus/polkit environment per maintainer. Keep PR/CI pending until maintainer auth is available.

---

# Rescue roadmap coordination — 2026-12-14

CopyMe planning commit 7993c4c8d452f047e8c944ffd71d8c0c2643e23d records owner-approved Linux-first offline rescue, broad driver support/import, Windows PE fallback and portable capture. CopyMe first; independent VHDX safety work remains ready. No code, tests, media or release produced in this documentation change. DiskChecker baseline 6db04125229494df9e97027dcffd4acec40a7abd. Next DC-B01 if working here; otherwise upstream CM-01. See DevelopmentHandoff.md.

---

# Active status — 2026-12-14 — backup and CopyMe release amendment

Baseline: master `6429e2c7c0a8d017e55d263c6b4158342e19cbe5`. PR #53 merged at this SHA; exact PR head fff963c30495f3a171f2a0c4341ebce77f7d0192 passed four workflows (49249233439, 49249233467, 49249233442, 49249233455). Maintainer is testing the affected USB disk; no physical acceptance yet. Older #53 draft/pending notes below are historical.

Static audit found safe VHDX test does not independently mount before destructive writes; ordinary VHDX manifest lacks SHA-256; generator hardcodes 512/4096 sectors; emergency/ordinary restore does not rehash backup before writing; truncated restore can report IsVerifyOk=true; old writer remains in SafeDestructiveTestViewModel. QEMU tests exist but native Windows mount acceptance is missing. Actual cause of maintainer's earlier mount failure is unconfirmed without image/error. See DC-B01–03 in plan; no code fixes or new tests executed in this planning change.

Owner approved adding intelligent migration/rescue before Avalonia 1.0 acceptance. Upstream [CopyMe](https://github.com/afrowaveltd/CopyMe) planning commit 80d7795bddcfa564a2cf4fbaf678be096fc6dd0f; independent upstream, no reverse dependency. Its README reports 119 tests (not rerun), Windows hardware/boot unverified, adaptive rescue/resume and Linux backend pending. See DC-CM01–03 and upstream CM queue. No package or implementation integrated yet.

Next: DC-B01 test-first Windows VHDX reproduction and independent verification; parallel CopyMe agent starts CM-01. Read [DevelopmentHandoff.md](DevelopmentHandoff.md). All existing release gates remain open unless individually evidenced. No release or physical operation authorized.

---

# Active handoff — 2026-12-14 — Windows USB transition recovery (PR #53)

Maintainer reproduced a first verification read waiting indefinitely after zero-fill and Cancel recording the click without completing. Root cause in master `9fc5d1e`: timeout cancellation drained the native read before calling device reset, so a driver ignoring cancellation prevented recovery from running. The draft PR uses a separate device-scoped reset control request while draining, then a cancellable unplug/replug state and identity-checked read-only reopen at the original path. It keeps both native operations alive until they finish, never replays writes, never resets a USB bus/hub, never treats a path alone as identity, and refuses automatic partitioning after a reopened handle. Current scope is first read on Windows USB; manual reconnect needs the original native media serial to match fresh SMART and capacity, and the same PhysicalDrive path. USB bridges exposing only a bridge serial or a newly assigned disk number must fail closed/require a fresh test. The shared sanitizer is used by absolute/safe and surface workflows; recovery/control samples are not throughput data. Avalonia pauses temperature polling while recovering; actual kernel cancellation cannot be guaranteed. Recovery downtime remains in effective elapsed/throughput. No real hardware validation or release authorized.

Test-first commit `8d3128481b17663fd6791d24e2933a4857843d8d`; initial implementation `b2ff9881ddeaf16179c2024e6212a97a5b95c17c`. New mock tests cover concurrent reset and drain, cancellation, reconnect retry bounds, physical identity and observed removal/return. Hosted verification of the final head and real USB acceptance remain pending. Do not merge until exact-head gates and review are green. Next action: inspect CI, then run maintainer-controlled disposable-disk test of the affected transition, including cancellation during recovery and safe workflow restoration guards.

---

# Roadmap note — 2026-12-09 (planning only)

The maintainer requested a 2.0 plan covering web/SignalR monitoring and remote certificate workflows, MCP agent-directed diagnostics within locally authorized sessions, and additional removable/optical media (USB flash, floppy, ZIP, CD, DVD, Blu-ray with capability-specific sacrificial write/verify). See [2.0 roadmap](docs/DISKCHECKER_2_0_ROADMAP_EN.md). The active release order remains Avalonia 1.0, then TUI 1.0, then 2.0. No implementation or release of 2.0 is authorized by this planning change. At inspection master was `33d3fa1f7cd420cb9797a2ccdd487829fd92b0bb`; PR #51 remained open, with hardware acceptance and exact-head CI to be rechecked. This note does not close any 1.0 gates or replace the existing active handoff below. Next action remains 1.0 stabilization; start V2-00 only after both 1.0 releases.

---

# Active handoff — 2026-12-02

PR #46 merged successfully at `8de8ab69d19eddb6c3a0d9ebaaeba82ea69fb67c`, final PR head `8773e8ffafad76f378691b37a191c8378127ae23`. All four exact-head workflows passed: [surface/SMART/TUI](https://github.com/afrowaveltd/DiskChecker/actions/runs/46639530325) (main suite 720 passed, 4 skipped, 0 failed; TUI 288 passed, 0 failed), [safety](https://github.com/afrowaveltd/DiskChecker/actions/runs/46639530268), [certificate](https://github.com/afrowaveltd/DiskChecker/actions/runs/46639530303), [installers](https://github.com/afrowaveltd/DiskChecker/actions/runs/46639530264) (Windows and Linux artifacts present). No unresolved review threads. Post-merge [surface](https://github.com/afrowaveltd/DiskChecker/actions/runs/46832948139) and [safety](https://github.com/afrowaveltd/DiskChecker/actions/runs/46832948163) were in progress at inspection. No public release.

A1 ordinary surface/sanitization chart slice is merged and automated gates passed; actual GUI rendering remains unverified. Next slice: standalone seek, then history/analysis, graphical picker and preview. A0/A0b real hardware, PDF, recovery and independent-process acceptance remain pending. A2–A4 unchanged. See previous implementation details below; historical open/pending PR #46 descriptions are superseded.

---

# Active handoff — 2026-12-01, A1 first slice

- PR #45 merged at `dafb9af6efd505fa4edf847ee800e574365656a2`; final head `dbdd2dfa4b59140bfc23ccc4b330ca925b78d5e8` passed [surface/SMART/TUI](https://github.com/afrowaveltd/DiskChecker/actions/runs/46591644646), [safety](https://github.com/afrowaveltd/DiskChecker/actions/runs/46591644699), [certificate](https://github.com/afrowaveltd/DiskChecker/actions/runs/46591644668), [installers](https://github.com/afrowaveltd/DiskChecker/actions/runs/46591644776); no review threads. Master [surface](https://github.com/afrowaveltd/DiskChecker/actions/runs/46594893682) and [safety](https://github.com/afrowaveltd/DiskChecker/actions/runs/46594893779) both succeeded. Actual multi-process/cross-user/session lock, crash and GUI recovery acceptance remain open (A0b).
- PR #46 [surface chart appearance](https://github.com/afrowaveltd/DiskChecker/pull/46), branch `fix/surface-chart-appearance`, started from merged #45. Test-first commit `c6b054459d9a4f6f047f277ba02719a8ab0236b5` demonstrated RED in [surface workflow 46639019030](https://github.com/afrowaveltd/DiskChecker/actions/runs/46639019030) (missing new APIs). Implementation through code head `13a9b388dfb708355ea0150fa73707dd2c002082` reuses persisted ChartAppearanceSettings and shared LiveCharts stroke factory, changes active/reference styles and paint/order with actual write/read phase, keeps original bounded sample collections/axes/zoom, reloads on navigation and test start, and binds legend strokes, width, dash pattern and sample pulse colors. Read-only profiles start in read phase, with no write legend or fabricated samples; when idle both measured lines are reference styles. No new settings store, dependency, PDF style, scoring or raw I/O behavior.
- New view-model tests cover configured paints, active layering, sample preservation, read-only legend, reload and invalid fallback. All four workflows for the implementation head were in progress at inspection; check exact current PR head after documentation commits. No real GUI rendering, hardware, local build or public release performed. No merge of #46 before successful gates and review.
- Next: verify current #46 CI/logs and review, fix findings, then standalone seek, history/analysis, graphical picker/preview and remaining A1 acceptance. A0/A0b actual hardware/GUI/PDF acceptance remains separate; do not mark complete. A2–A4 unchanged.

---

## Superseded earlier handoff (historical)

# Active handoff — 2026-12-01

## 2026-12-01 — superseding recovery / single-instance decision

Maintainer requires one DiskChecker instance per machine (Avalonia and TUI) to avoid distorted performance tests. PR #45 head `dbdd2dfa4b59140bfc23ccc4b330ca925b78d5e8` adds a shared cross-user/session named mutex held before normal startup until shutdown; duplicate GUI shows a minimal notice without measurement services, duplicate TUI writes an error and exits. New tests cover contention/reacquisition (threads); actual independent process, crash, cross-user/session and GUI runtime acceptance still needed. Under exclusive startup, explicit cleanup no longer protects old damaged/interrupted/recent artifacts solely because of age/state. Unimportable leftovers offer Save (copy/flush then remove source outside scanned storage), Delete or Ignore, also after partial import. Existing valid DB/telemetry, backups and PDFs remain untouched. No historical measurements reconstructed. Previous head `5053d78` passed four workflows; latest changes require new CI; PR remains open. See A0b; older descriptions of age protection below are superseded.


## Merged code and verification
- [PR #44](https://github.com/afrowaveltd/DiskChecker/pull/44) merged successfully as `99b181b0f89ddb056979a1c793828d45cd20308d`. Final head `2c3704a289276cacf19f03892834fa8fe5ee8f7a` passed [surface/SMART/TUI](https://github.com/afrowaveltd/DiskChecker/actions/runs/46589177287), [safety](https://github.com/afrowaveltd/DiskChecker/actions/runs/46589177290), [certificate](https://github.com/afrowaveltd/DiskChecker/actions/runs/46589177310), [installers](https://github.com/afrowaveltd/DiskChecker/actions/runs/46589177294). Added paired absolute certificate layout regression and verified renderer uses the paired certificate; review thread resolved. Master post-merge runs [surface](https://github.com/afrowaveltd/DiskChecker/actions/runs/46590026289) and [safety](https://github.com/afrowaveltd/DiskChecker/actions/runs/46590026273) were still running at initial observation.
- No real disk, old production DB or old recovery files accessed. Original user-machine save exception remains unknown; actual GUI, PDF and hardware acceptance pending. Maintainer explicitly does not want individual reconstruction of older tests. No release published.

## Open work
- [PR #45](https://github.com/afrowaveltd/DiskChecker/pull/45), branch `fix/recovery-dialog-actions`, head at handoff `5053d78c5f892f591b79522276a4f976ef5529eb`: explicit startup recovery choice; read-only inventory, Ignore/close leaves all files; confirmed Delete removes only unchanged eligible aged terminal journals and old unlinked pending telemetry; protected files are retained. Import uses selected unchanged records; support complete new-format absolute destructive results in addition to sanitization. Older metadata-only, running, recent, damaged and ambiguous records are not automatically imported. New regression tests for inventory, safe discard, SQLite absolute import and CS/EN dialog labels. No automatic physical resume. Full CI at this head and live UI still pending. Follow A0b before A1.
- Then A1 chart appearance rollout, A2/A3 audit and A4 release gates. Read AGENTS.md. Keep exact test evidence and current head in status.

---

## Historical handoff from 2026-11-30 (superseded by current status above)

# Active handoff — 2026-11-30 (before PR #44 merge)

### New release blocker — absolute destructive result saving

Maintainer reported that a completed absolute destructive test failed to save to the database. Exact exception and affected database schema are not available; root cause on that machine is unconfirmed. Source audit found path-only card resolution, premature DB operations while building the certificate, repository regeneration of session GUID/start time (incompatible with recovery), and loss of detailed error status. PR #44 branch now contains shared DiskCardTestService persistence, pre/post DB preflight, telemetry storage preflight, pinned original disk identity, full terminal session checkpoint before DB writes, stable GUID/start time, idempotent retry, exact session/certificate/PDF verification and distinct localized errors. The existing Show Certificate command retries frozen data without raw I/O after a failed save. No schema migration, no physical operations, no automatic absolute restart recovery; older journals are metadata-only. The failure-injection regression uses only isolated in-memory SQLite. Do not equate older CI success with current head.

- Latest code head at handoff: `1e6a90a188c70ac67fbaf74eb59441a8d1086dd4` (PR #44, open).
- Test-first commit `58b921e` demonstrated RED at compilation (missing APIs; test fixture also had ambiguous enum, subsequently corrected). Intermediate implementation `6efd081` passed surface/SMART workflow [46441005935](https://github.com/afrowaveltd/DiskChecker/actions/runs/46441005935); additional failure/identity regression tests and localized diagnostics were added afterwards. Final-head CI pending at this observation.
- Next: verify current head all workflows and review, reproduce exact failure against old DB if possible without modifying production data, verify real UI retry/ PDF and physical acceptance. No merge or release performed. See A0a in plan.

The earlier evidence below is for the preceding code baseline, not the current PR head.

## Verified repository state
- Source: `afrowaveltd/DiskChecker`, default branch `master`. Code baseline at inspection: `94d69193723ad9f2b8e1d009aa7415ec588b8af8` (PRs #41–43 merged).
- PR #44 is OPEN, mergeable at inspection, branch `fix/absolute-destructive-three-page-certificate`, head `5d1268c83e815ae0d36ddd458dbcaa9ebfa09022`. Do not assume it is merged or that future heads have the same results.
- Verified CI for that exact head: [surface/SMART/TUI](https://github.com/afrowaveltd/DiskChecker/actions/runs/46427001056), [installers](https://github.com/afrowaveltd/DiskChecker/actions/runs/46426999722), [safety Win/Linux](https://github.com/afrowaveltd/DiskChecker/actions/runs/46426999883), [certificate Win/Linux](https://github.com/afrowaveltd/DiskChecker/actions/runs/46426999715) — 4/4 workflows, 7/7 jobs successful. Individual test counts not checked. Earlier compiler/analyzer failures were fixed.
- One review thread remains unresolved but outdated: paired certificate preservation. Source now falls back to the original paired layout when PairedCertificate is present; add explicit regression/verify before resolving. Standalone absolute report is three pages; paired layout is an intentional compatibility exception pending verification.
- No local execution, new physical test, visual PDF inspection, or new public release performed in this handoff. No merge performed.

## Implemented code vs. pending acceptance
- #41: bind report/certificate operations to the originally selected measurement, clear stale detail, real confirmed DB deletion. #42: source-aware fresh SMART identity check without weakening physical-device guards. #43: correct worse-grade selection, distinguish absolute SMART values from confirmed growth, threshold 10 HDD realocations, expanded combined cover. These are merged; do not duplicate them. Physical acceptance and score/recommendation audit remain open.
- #44 (branch only): independent seek/sanitization evidence and 3-page absolute PDF; separate monotonically increasing write/read counters reset per pass; GiB units; configurable active/completed read/write and seek line styles, applied in absolute test only, persisted with existing settings. CS/EN controls, HEX colors, width and patterns; legend color/width binding. PDF palette unchanged. Older missing curves stay unavailable. Existing in-app preview shows cover only.
- Maintainer approved extending accessibility styles to remaining Avalonia charts and adding a graphical color picker before 1.0; advanced presets/profiles and PDF styling deferred. See A1 in IMPLEMENTATION_PLAN.md.
- Immediate next action: A0, then A1 in small tested slices; finish remaining audit and release gates A2–A4. TUI 1.0 follows Avalonia; web 2.0 follows TUI.

## Handoff rules
Update this active section with exact branch/commit/PR, next action, test evidence, blockers and maintainer acceptance after each slice. Keep earlier historical entries below intact; their older pending states do not supersede verified later evidence.

---

# DiskChecker implementation status

## TUI application icon (2026-12-17)

`b4399794` embeds a green variant of the original Avalonia icon via the TUI project's `ApplicationIcon`. A local asset check failed on the missing mapping before the change, then decoded all ten 32-bit sizes (16–256 px) and verified the ICO directory, colors and original alpha. The same check passed after a temporary three-way merge of the project file with `edefb10a`. The desktop icon is unchanged. No local .NET SDK or Windows shell was available. See the pull request for hosted checks. Visual acceptance in Explorer remains open.

## 2026-11-22 — Linux package launcher and missing menu icon

**Source of truth:** `afrowaveltd/DiskChecker`,
default branch `master`. Commit every change
alongside installer tests and documentation.

### Evidence and scope

- Maintainer confirms Windows works and a
  manually compiled Linux application works.
- Test DEB installs, prompts for administrator
  credentials, but no window appears after
  authentication; the desktop icon is blank.
- Packaging review found direct
  `pkexec /opt/diskchecker/DiskChecker.UI.Avalonia`
  in the installed desktop entry and a missing
  hicolor icon installation despite
  `Icon=diskchecker`.
  These defects have been corrected in the
  packaging scripts for all Linux formats.
  The exact cause of this machine's GUI
  exit remains to be confirmed from logs.

### Committed implementation

- Unified `/usr/bin/diskchecker` launch path
  in DEB/RPM/portable and desktop entry.
- New polkit-authenticated root-owned helper
  passing only explicit X11/Wayland session
  coordinates; strict `PKEXEC_UID` checks,
  controlled root HOME/PATH and journald
  startup-error logging when available.
- New narrowly scoped
  `org.afrowave.diskchecker.policy`
  (administrator authentication required).
- Install existing SVG as
  `/usr/share/icons/hicolor/scalable/apps/diskchecker.svg`.
- Correct Debian `polkitd` / `pkexec`
  runtime dependencies; RPM requires polkit.
- New `installer/tests/verify-linux-packages.sh`
  checks package contents and configuration;
  updated non-release test installer workflow.
- Updated `docs/LINUX_INSTALL.md`,
  new `docs/Linux-Desktop-Launcher/en.md`,
  root `README.md`, `README-EN.md`,
  plus scoped `IMPLEMENTATION_STATUS.md`
  files for installer and Avalonia UI.
- No changes to disk operations, Windows
  setup, Avalonia startup code or PDF logic.

### Verification state

**Pending:** new Linux DEB/RPM/portable package
build + tests, actual graphical login test
on maintainer's Debian, and log confirmation
if application still exits after polkit.

Use:
`bash installer/tests/verify-linux-packages.sh`
after building packages; install fresh DEB,
launch `diskchecker` as a normal desktop
user (no `sudo`), and collect
`sudo journalctl -b -t diskchecker
--no-pager -n 150` if needed.

Do not create a new public release until
the maintainer confirms the installed Linux
GUI and icon both work. On some Wayland
compositors, privileged GUI clients may
remain unsupported; investigate logs and
prefer privilege separation long term.

## 2026-11-22 — SMTP PR review reconciliation and smartmontools installer

- Read PR #17 metadata, its top-level and inline
  comments, all **seven** Copilot review threads,
  PR #15/#16/#18 states, and the current master
  implementations. PR #16 was merged at
  `3d345e2d24d48810ad86708a2448a1191e461b91`,
  superseding most PR #15/#17 SMTP changes.
  PR #17 remained unmergeable and 67 commits
  behind master at inspection. Do not force-merge
  stale code over the more recent master.
- Forward-fixed remaining visible defects directly
  on master: final power-restoration message
  no longer hides SMTP/certificate warnings;
  completed safe-destructive SMTP delivery does
  not depend on the navigational cancellation token;
  absolute destructive adds bounded actual seek
  samples to generated PDF; safe destructive
  populates all sanitization and seek graph
  series plus generic speed figures; renderer
  recognizes localized comprehensive tests
  using measured data rather than one fixed
  English display string.
- Added `tests/DiskChecker.Tests/LocalizedCertificateCategoryTests.cs`
  for localized test categories, seek-only and
  read-only fallbacks and bounded ordered points.
- The DEB/RPM already declared native
  `smartmontools` dependencies; portable
  installer now checks `smartctl --version`
  before copying app files and installs missing
  `smartmontools` via an available trusted
  distribution package manager. Added safe mock
  tests and package metadata/archive validation.
- Documentation:
  `docs/Pull-Request-Reconciliation/en.md`,
  `docs/Installer-Dependencies/en.md`,
  updated `docs/LINUX_INSTALL.md`, root README
  and scoped implementation status files.
- **New focused/full .NET and installer CI checks
  still pending**, as are runtime SMTP, PDF,
  and DEB GUI smoke tests. No production release
  created from these changes.

## 2026-11-22 — Windows smartmontools dependency preflight

- Inno Setup now verifies that `smartctl.exe --version` works
  from the standard Program Files directory or PATH before
  installing DiskChecker.
- If smartmontools is missing, the elevated installer requests
  the exact `smartmontools.smartmontools` WinGet package
  from the `winget` source, with silent installation
  and source/package agreements explicitly accepted.
  WinGet's manifest controls checksums; no arbitrary
  unsigned remote EXE is executed directly by DiskChecker.
- A failed WinGet installation or unusable smartctl
  aborts DiskChecker setup before copying application
  files, with a clear manual-install instruction.
  Already installed usable smartctl is left unchanged.
- Normal Windows deployments need working WinGet and
  network access when the dependency is absent;
  offline machines must install smartmontools separately.
- The Linux DEB/RPM dependencies and portable helper
  remain unchanged. GitHub Actions installer workflow
  passed after the earlier CA1512 fix; a new Inno
  compilation/runtime confirmation is still pending.
- Details in `docs/Installer-Dependencies/en.md`.

## 2026-11-22 — PR cleanup and CI verification checkpoint

- Closed superseded PRs **#15** and **#17** without merging
  their diverged branches into modern master; written
  comments explain why merged **#16** and subsequent
  forward fixes are now the source of truth.
  All seven earlier Copilot review threads were resolved
  and substantive issues were checked against master.
- Windows smartmontools dependency check/install added
  to Inno Setup; Linux DEB/RPM use native package metadata;
  portable Linux now checks and installs smartmontools.
- GitHub Actions
  [installer run 45010055347](https://github.com/afrowaveltd/DiskChecker/actions/runs/45010055347)
  passed for **Windows Inno and Linux DEB/RPM/portable**
  packages; preceding
  [run 45009823681](https://github.com/afrowaveltd/DiskChecker/actions/runs/45009823681)
  also passed the Linux package dependency checks.
  [surface/SMART run 45009823705](https://github.com/afrowaveltd/DiskChecker/actions/runs/45009823705)
  passed after the CA1512 fix.
- Broader safety workflows and real installed-app
  validation remain separate pending checkpoints.
  No new public release was created.


## 2026-11-23 — sanitization SQLite error 13, partial persistence visibility

A real 465.76 GB Windows disk sanitization finished its full
write+read verify but displayed
`SQLite Error 13: database or disk is full`
while saving the resulting disk card. The tested drive's
remaining space is **not evidence of a full SQLite volume**:
`SettingsService` can select a DB in the working folder,
beside the executable or under AppData, and transaction
journals/TEMP or SQLite limits can fail separately.
The **actual cause is still undetermined** without
inspectable running database path and free-space/quota data.

Code audit found that `SurfaceTestViewModel.RunSanitizationAsync`
had one broad `try/catch` for *both* the authoritative
`SaveSanitizationAsync` SQLite commit *and*
later certificate DB/PDF operations. This made a
post-commit certificate failure falsely appear as a
missing disk card. The UI now tracks whether the session
has been committed and uses a distinct warning when
only certificate/PDF creation fails. For a real
SQLITE_FULL (13), the error dialog also includes
the active startup DB path, available space on its
volume, SQLite extended error code and TEMP location;
it never prints connection passwords.

The physically finished test must **not** be repeated
merely to recover the card. Its old-process telemetry
may still exist as
`%LOCALAPPDATA%\\DiskChecker\\Telemetry\\pending_*.dat`;
the user was advised to copy (not delete) these
files while the process remains open. No SQLite
VACUUM, WAL cleanup, drive reformatting, or
destructive fallback is attempted by the fix.
This commit does not automatically reconstruct
a previously failed save, and it cannot alter
the already-running application instance.

## 2026-11-23 — SQLite sanitization save error classification verified

Change `c35eca9a95fac6a835cd7a517246879049ebf785`
compiles and passes the normal project/desktop
test suite:
- [Surface/SMART handoff](https://github.com/afrowaveltd/DiskChecker/actions/runs/45192209701)
  — success.
- [Windows/Linux safety tests](https://github.com/afrowaveltd/DiskChecker/actions/runs/45192209686)
  — both platforms success.

Documented read-only investigation, user-safe preservation
of closed `pending_*.dat` telemetry logs, and why
`SQLITE_FULL` is not evidence about the sanitized HDD:
`docs/Sqlite-Sanitization-Recovery/en.md`.
A DB/SQLite error 13 root cause remains unverified:
no original live database connection path, quota,
WAL state, filesystem details or SQLite pragmas
have been obtained from the affected machine.
No physical drive access, filesystem creation,
automatic SQLite cleanup or auto-retry was performed.

## 2026-11-23 — preventive storage preflight for destructive sanitization

The maintainer reports **230,741,725,184 B free on C:**
and **331,763,261,440 B free on D:**. The prior manual
PowerShell inventory found no `pending_*.dat` files in the
current user's LocalAppData telemetry folder; their absence
is not evidence that telemetry caused the SQLite error.
A 1-TB sanitization succeeded on this machine earlier
the same day. Root cause of the later `SQLITE_FULL` remains
**unconfirmed**; no disk-wide capacity hypothesis is assumed.

The long-running destructive sanitization flow now
performs **two blocking preflight checks before raw I/O**:

1. Real configured SQLite persistence: verify
   volume headroom (128 MiB minimum), `max_page_count`
   capacity (32 MiB minimum) and an **actual MAIN
   database CREATE TABLE + INSERT inside an explicit
   rollback-only transaction**. SQLite failures
   (permissions, no growth quota, no space, locked DB)
   block the destructive test early rather than
   allowing hundreds of GiB to be processed first.
   For PostgreSQL/SQL Server the current check
   is connectivity-only; this limitation is explicit.
2. The actual `DiskTelemetryArchive.ArchiveDirectory`:
   inventory `pending_*.dat` files, distinguish
   those older than one day, probe a 4-KiB physical
   write+flush, check 128-MiB volume headroom.
   No cleanup or modification of pending/committed
   archives; the probe is removed. Failure blocks
   the new destructive run. Existing pending files
   result in a localized warning, not deletion.

These are **point-in-time checks** and cannot
guarantee against later disk or database failures.
No destructive disk operations were performed for
the tests. The old in-progress application version
is unchanged until rebuilt/relaunched.

## 2026-11-23 — crash-resilient sanitization checkpoint, first slice

The GUI now creates a stable, versioned
`LongTestRecoveryJournal` **before raw I/O**
and periodically updates phase/progress/errors.
An explicit terminal `SanitizationResult`,
SMART and bounded chart samples are
flushed to JSON before SQLite writes.
`SaveSanitizationAsync` accepts a new
opt-in stable GUID for idempotent
`TestSession.SessionId` preservation.
The pending binary telemetry path is
recorded so the original detailed data
can be reattached after a crash.

An Avalonia startup reconciler imports
eligible completed/failed sanitization
records with a stable serial and valid
terminal outcome (age >=2min) into the
same DB. It never opens a raw device or
silently retries a physical disk operation.
Existing DB rows are not duplicated.
JSON safety records are deleted only
after exact session/certificate/PDF
and telemetry verification. Unclear,
legacy, incomplete, corrupt or active
records are retained for manual review.

**Not done:** raw block-level resume,
absolute destructive phase recovery,
safe destructive backup/restore recovery,
or retrospective import of old
`pending_*.dat` without result identity.
This code cannot patch an already-running
old DiskChecker process. See
`docs/Long-Test-Recovery/en.md`.
Actual cross-platform CI evidence follows.


## 2026-11-23 — long-test recovery CI verified on both platforms

Production code and replay tests at
`dbbaeba7e104160edbdeb9804b0db66d395b03f9`
have the following **verified successful** CI:

- [Surface/SMART tests](https://github.com/afrowaveltd/DiskChecker/actions/runs/45203442198):
  583 PASS, 4 SKIP, 0 FAIL in main desktop/core xUnit suite
  (587 total), and 288 PASS, 0 FAIL in TUI suite.
- [Windows/Linux safety tests](https://github.com/afrowaveltd/DiskChecker/actions/runs/45203442135):
  both Ubuntu and Windows jobs **success**.

The tests include disk-free, isolated recovery checkpoint
round trips, corrupted/truncated file preservation,
GUID-based deduplication, recovery from an explicit
completed/failing sanitizer result, PDF generation
with a real transient in-memory SQLite database
(rather than EF InMemory's unsupported raw SQL),
and closed binary telemetry reattachment.
The recorded failure of the early synthetic PDF test
was caused by EF InMemory not supporting the repository's
actual SQL UPDATE; the final test verifies real SQLite.

No physical 500-GB or 10-TB disk was written, scanned,
formatted, or resumed in CI. The original running
pre-update DiskChecker cannot acquire these new recovery
features retroactively. Automatic physical test resume,
absolute-destructive multi-phase replay and safe-destructive
backup/restore recovery remain **explicitly not implemented**.
