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
