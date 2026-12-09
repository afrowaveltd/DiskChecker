# DiskChecker 2.0 — Remote laboratory, MCP and removable media

**Status:** Proposed roadmap, 2026-12-09. Planning only. No 2.0 functionality is implemented or released by this document.

**Baseline:** master `33d3fa1f7cd420cb9797a2ccdd487829fd92b0bb`; PR #51 (shared safe destructive sanitization and restore watchdogs) was open at inspection. Recheck repository, CI and manual acceptance before implementation. Read [AGENTS.md](../AGENTS.md), [IMPLEMENTATION_PLAN.md](../IMPLEMENTATION_PLAN.md) and [IMPLEMENTATION_STATUS.md](../IMPLEMENTATION_STATUS.md).

## 1. Release order and scope

1. Finish, manually validate and release Avalonia 1.0.
2. Finish TUI 1.0, including terminal usability and parity on shared services.
3. Only then begin 2.0, in test-first slices.

Maintainer-requested 2.0 pillars:
- Optional web server, live SignalR streaming, remote supervision, history and certificate viewing/export/printing.
- MCP server for RCommander (RC) and other compatible agents, with locally authorized interactive diagnostics and complete test supervision.
- Support other storage media: USB flash drives, floppy disks, ZIP cartridges, CD, DVD and Blu-ray, including explicit sacrificial-media write/read verification when technically supported.

A remote browser is **not a remote raw disk console**. Physical attachment, selection, authorization and starting a test remain local operator actions. MCP may execute a diagnostic plan only inside a session explicitly started and scoped by the local operator. It cannot create or expand that authorization remotely. Preserve the existing single-run rule and safety contract. Changes to AGENTS.md safety policy, if needed, require a separate explicit maintainer decision before implementation.

## 2. Shared architecture

Proposed names are design placeholders, not existing APIs.

```text
 Avalonia / TUI (local operator, confirmation, emergency stop)
                      |
       Shared application session coordinator
       /              |                    \
 Web gateway     Diagnostic policy      MCP gateway
 HTTP/SignalR    event stream/journal   RC / other agents
       \              |                    /
         Core / Application use cases
                      |
      Infrastructure: hardware, persistence, reports
      Existing platform sanitizers + capability adapters
```

- Extract remaining UI-owned workflow orchestration into shared Application services incrementally. Reuse IDiskSanitizationService, surface/seek executors, SMART providers, target guard, IoStallMonitor, persistence and certificate generation. No second implementations for Web or MCP.
- Exactly one physical measurement owner per machine initially. Preserve the existing machine-wide OS lock across users and sessions. Web and MCP are clients of the same host, not new independent measurement engines.
- Initially host the coordinator with the local application. Evaluate a separate privileged hardware worker behind authenticated local IPC if required to isolate network-facing components from administrator/root access. Prefer this isolation for network exposure. A stdio MCP bridge must connect to the existing owner and must not enumerate or open hardware itself.
- Proposed logical components: operation coordinator, media capability registry, local authorization broker, event journal and query service, web gateway, MCP adapter. Choose actual project boundaries only after dependency audit.
- Use explicit operation/session IDs and device/media identity generations, not path or disk number. Serialization, cancellation, recovery and persistence are independent of frontend lifetimes.
- Keep existing SQLite and certificate compatibility. New schema changes need reversible backup/upgrade tests. No silent rewrite of historical grades or certificates.
- Initial platform target: Windows and Linux, matching existing supported packaging. No claims for a transport or device until actually verified.

## 3. Web server and SignalR

### 3.1 Browser functions

- Dashboard: running/queued local session status, selected media pseudonym, phase, progress, bytes read/written, throughput, latency, temperature, ETA, anomalies, recovery and warnings.
- Historical measurements: paginated search, filters by model/firmware/type/capacity/time, comparisons, zoom and trends. Unknown values remain unknown.
- Certificate browser: exact measurement association, existing PDF generation, preview, download and browser-local print. Optional authorized export/bundle; remote server-side printer control is deferred.
- Notifications: completion, failure, temperature threshold, communication loss, locally required action. Optional local desktop and existing SMTP integration. No external service required.
- Responsive layout, keyboard access, accessible charts, independent CS/EN UI and certificate language. Reuse appearance settings where appropriate.
- Remote operations allowed: display/filter/export reports and acknowledge notifications. Optional authenticated safe-stop request only if enabled locally and accepted by the coordinator; otherwise request attention. No remote start, resume, formatting, partition changes, restore, drive unlock, SMART maintenance or arbitrary shell/device access. Do not remotely terminate an in-flight native operation or restart a test.

### 3.2 Transport and backpressure

Proposed ASP.NET Core web host with SignalR, HTTP query/download endpoints and a browser client (evaluate Blazor or another lightweight UI at implementation; no framework lock-in yet). Use the existing .NET baseline and compatible maintained dependencies.

- HTTP initial snapshot + bounded SignalR deltas; event envelope: schemaVersion, sessionId, sequence, timestampUtc, kind, phase, typed payload. A session transition and final result are durable; high-rate live samples may be coalesced.
- Explicit sequence cursor, gap detection, reconnect snapshot + replay from journal. Never invent samples or move progress backwards. SignalR's transport reconnect alone is not durable replay.
- Suggested event kinds: SessionStarted, PhaseChanged, Progress, Temperature, SmartSnapshotAvailable, Anomaly, Stall, RecoveryAttempt, LocalActionRequired, Completed, Failed, Cancelled, CertificateAvailable.
- Use bounded per-subscriber queues, coalescing, rate limits and cancellable subscriptions. No measurement thread waits for slow browsers, agent inference, network IO or large export.
- Initial tunable live cadence 2–5 updates/s; phase transitions, severe warnings and terminal results promptly. Store native measurement resolution according to existing telemetry policy. Query large ranges by pages or resolution; bulk export over authorized HTTP, not hub messages.
- Client disconnect, reconnect, server restart and subscription churn do not start, stop, repeat or authorize hardware IO.
- Performance gate: compare local baseline versus streaming with multiple clients; report CPU, memory, throughput/latency disturbance and queue bounds. Establish limits from repeatable hardware measurements before release, not arbitrary claims.

## 4. Security and privacy

- Web/MCP disabled by default; local loopback first. LAN/VPN exposure is opt-in with bind address, TLS, firewall instructions, authenticated clients, explicit permissions and revocable credentials. No automatic public exposure or UPnP. Browser origin/CSRF checks, strict CORS, token audience validation, no secrets in URLs/logs, request/response and concurrency limits.
- Roles/capabilities: observer (live/history), report exporter (explicit export), local operator (physical authorization), agent (only granted diagnostic capabilities). Server-side checks on every operation and subscription; deny by default, object-level ownership for sessions and reports.
- Proposed pairing: locally displayed short-lived one-time code exchanged for a scoped revocable client credential over a protected channel; use mature identity mechanisms and verify MCP transport authorization requirements. No permanent OTP as a password. Do not invent custom cryptography.
- Local disk identity and serials/WWNs stay inside the trusted hardware boundary. Agent projection: opaque session/media ID, model, firmware, capacity, measurements, sanitized SMART and error LBAs. No raw user sectors, filenames, account identity, host paths, credentials, or raw SMART dumps containing identifiers. Certificate exports with personal/serial fields are a separate locally controlled capability; agent receives redacted diagnostic reports by default.
- All hardware commands, grants, revocations, denials, evidence and results are auditable. Keep logs free of sensitive raw data. Local operator always has priority. Grants expire, are session/device/range/operation bound and cannot be extended by a model.
- Treat SMART logs, imported comments, filenames, agent messages and tool results as untrusted data, not instructions. An agent has no generic shell, arbitrary pass-through command, arbitrary URL fetching or arbitrary disk path.
- Network gateway should run without raw-disk privileges where feasible. Threat-model local IPC, browser, MCP and credential storage before enabling network exposure. No mandatory account, telemetry collection, advertising or cloud provider.

## 5. MCP server and autonomous laboratory technician

### 5.1 Transport and schemas

Use standard MCP, with a maintained compatible C# SDK selected at implementation after checking license, spec revision, security and RC interoperability. Local stdio bridge and authenticated Streamable HTTP are candidates; neither may create a second engine. Negotiate protocol version and advertise capabilities dynamically. SignalR is the browser live channel, not a replacement for MCP. Publish tool schema, error codes, example calls and RC discovery instructions.

MCP tool outputs are versioned, bounded, typed and paginated. Long operations return an operation ID and status cursor instead of keeping a model call open for hours. Support polling/get-events as the portable baseline; notifications/subscriptions when negotiated. Read queries never initiate extra physical IO while the measurement owner is active unless explicitly scheduled by the coordinator.

### 5.2 Tool catalog (proposed)

| Group | Tools | Permission / behavior |
|---|---|---|
| Discovery | get_capabilities, list_devices, list_media, get_device_info, get_active_session | Sanitized metadata; cached observation when busy |
| Live | get_test_status, get_events, get_temperature, get_progress, get_anomalies | Observer; current vs stale clearly marked; sequence cursor |
| SMART | get_smart_snapshot, get_smart_history, get_error_log, compare_smart_snapshots | Historical/cache by default; fresh probe is scheduled under local policy |
| History | search_measurements, get_measurement, get_speed_profile, get_seek_profile, get_model_statistics, compare_measurements | Paged numeric results; measurement evidence IDs |
| Reports | get_certificate_summary, export_redacted_report, add_technician_note | Export/write-note scopes separate; never replace original score or evidence |
| Session | get_session_limits, propose_experiment, get_operation_status, get_operation_result, request_stop | No remote grant creation or test start; proposal can request local approval |
| Experiments | read_range, measure_latency, seek_between, repeat_operation | Only inside a locally started session, bounded range, workload and time; return observations not data contents |
| Sacrificial experiments | write_test_pattern, verify_test_pattern | Explicit local destructive grant; predefined patterns only, no arbitrary bytes |
| Notebook | append_observation, list_observations, link_evidence | Append-only agent notes with author/model/session/time; not measurement facts |

An approved test profile may run through the shared coordinator under a locally started session. The agent can supervise, pause at safe boundaries if allowed, propose changes, request stop or run bounded follow-up experiments. No direct privileged SMART vendor commands, firmware changes, arbitrary ATA/SCSI pass-through, secure erase or unrestricted raw read/write. Formatting and backup restoration remain explicit local workflows. Safe stop waits for driver-owned IO to drain and preserves verified recovery artifacts.

### 5.3 Locally authorized diagnostic session

- Modes: observe only; collaborative (local confirmation for experiments); autonomous within a pre-approved envelope. Local operator initiates the session and sees an unmistakable indicator and current operation.
- Scope: original device/media identity + generation, permitted operation kinds, allowed LBA interval(s), max bytes written/read, max operations, duration, retry budget, max temperature and workload/pacing. Destructive mode off by default. Require confirmation and verified disposable media or explicitly authorized verified-backup workflow. No bypass of system-disk/lock/identity/backup guards.
- Coordinator checks scope against fresh identity at safe boundaries, overflow/sector alignment/size, remaining budgets and exclusive ownership. A media change or disconnection revokes authorization; no new handle on recycled path without local reauthorization. Never replay an ambiguous write. For nonresponsive drivers retain ownership until native IO drains.
- Safety/thermal stop is deterministic in the engine, independent of LLM, browser, or transport. Missing/stale temperature is not fabricated as safe; define hardware-specific conservative policy.
- Agent cannot authorize itself, change limits, grant another agent access, or mark incomplete measurements successful. If an agent disconnects, a locally selected fixed test can continue under engine safety policy; unscheduled agent experiments stop at a safe boundary or await local decision. No autonomous destructive resume after crash.

### 5.4 Example: historical SMART LBA error

1. Agent reads historical SMART log and identifies a suspect logical sector, preserving log provenance and address units. Reject ambiguous/unsupported LBA interpretation.
2. Local operator starts a read-only diagnostic session. Agent samples surrounding region, progressively narrows bounds, measures latency and reproducibility, compares reference regions and earlier tests. No sector contents leave the engine.
3. Agent records anomaly location, temperature, I/O status, retry events and hypotheses. Distinguish transport errors from media/mechanical evidence.
4. Only if local operator explicitly enables sacrificial writing to that exact area, write a known pattern then verify and compare SMART before/after. Do not treat remapping as physical repair or unchanged SMART as proof of health.
5. Produce a reproducible report with references to original measurement IDs, observed facts, hypotheses, confidence, uncertainties and test limits. Leave objective scoring to the existing versioned algorithm.

### 5.5 Agent journal and event-driven supervision

- Durable notebook: observations, hypotheses, evidence references, proposed experiments, decisions and outcome. Compact handoff summaries are replaceable; evidence is immutable.
- Agent can subscribe/poll only interesting events (stall, temperature threshold, anomaly, phase change, completion), reducing tokens and unnecessary queries. Engine captures complete data regardless of inference availability.
- Preserve journal across RC/model reconnects/restarts; no raw hardware operation is resumed by the model merely because a note says it was running.
- Separate measured facts, calculated statistics and agent interpretation in UI, API and certificates. Explicitly label AI commentary with provenance; no model required for ordinary DiskChecker operation.

## 6. Other storage media

### 6.1 Capability-first model

Distinguish physical reader/writer (transport, firmware, supported commands), currently inserted medium (type, capacity, writable/blank/finalized/write-protected state, media-generation token), and measurement session. Support hotplug/eject/change detection. A reader's serial is not a diskette/cartridge/disc identity. Never pretend that all media implement SMART, seek or random block writes.

| Media | Initial non-destructive tests | Optional explicitly authorized write / verify |
|---|---|---|
| USB flash drive | Full sequential read, throughput/stalls, size, sampled read latency | Full logical-capacity address-dependent pattern write/read; detect wraparound/aliasing or false capacity; report as destructive, not secure erase |
| Floppy disk (internal/USB) | Full readable-sector scan; CHS/LBA mapping where available; errors/retries, latency | Full supported address-space pattern write/verify; optional format as separate local operation only |
| ZIP cartridge | Full logical read, throughput, errors and latency | Full supported logical block write/verify if writable; no automatic low-level format |
| CD-ROM / DVD-ROM / BD-ROM | Readable data-sector scan, throughput/retries/errors; session/track map where exposed | None |
| CD-R / DVD±R / BD-R (write-once) | Read existing recorded data, blank/recorded status | Optional sacrificial blank-media recording with explicit permanent-use confirmation, finalization and readback; never promise erase or overwrite |
| CD-RW / DVD±RW / DVD-RAM / BD-RE | Recorded-region scan, status, retries and available diagnostic metrics | Explicit blank/format/record or block-write when supported; full recorded-content verification; no generic HDD sanitizer on optical media |

Capability discovery before enabling controls: readable/writable, write-once/rewritable, random-write vs sequential recording, sector sizes, addressing, capacity and track/session layout, erase/blank support, write protection, drive speed controls, SMART/health and quality metrics, reliable medium-change detection. Return unsupported with reason, not failed/zero.

### 6.2 Safety and interpretation

- Start every medium test read-only unless locally authorized. For RW show exact medium type, data-loss impact and whether write-once media will be permanently consumed. Lock tray/eject only where supported and restore normal behavior at end; never trap media after cancellation. Media removal invalidates the session. USB flash uses existing physical-target guard where reliable identity is available.
- Floppy/optical media may lack immutable IDs. Do not weaken existing HDD/SSD identity guard. Design and review a separate removable-media identity/lease strategy: positively confirmed reader, local medium insertion, supported change detection, held device handle where possible, media generation and fresh confirmation. If stable binding cannot be demonstrated, refuse destructive test. No unattended resume or destructive reconnect for anonymous media.
- Optical recording uses OS-supported recording interfaces or vetted compatible libraries/tools behind capability adapters. Do not use generic zero-fill raw block writes for sequential optical recording. Check permitted license, Windows/Linux device support, privileges, drive/format quirks and safe abort semantics with real sacrificial media before enabling. Data-only mode initially; audio/mixed-mode, copy-protected discs and proprietary/raw quality scans out of scope unless separately approved. No protection bypass.
- Optional CD/DVD/BD quality scans (C1/C2, PIE/PIF, LDC/BIS) only when drive/firmware and supported interface expose validated metrics. Correctable vs uncorrectable errors and retry behavior depend on technology. Report requested/actual speed, recording mode, finalized state, data region, and drive/media combination. Unrecorded optical area is not a failed read.
- Flash fake-capacity test: address-dependent deterministic patterns and full independent readback, not identical zeros everywhere; verify unique block identity and boundary conditions. Local destructive approval, clear warnings, no guarantee of physical NAND sanitization. USB disconnection/transport errors are distinct from bad media.
- For legacy disks offer a per-track/sector error map where address mapping is known; otherwise LBA map. Label floppy/ZIP results according to tested accessible regions, do not claim inaccessible physical sectors tested.
- Per-media grading profiles, independent from HDD/SSD grade thresholds; unsupported health attributes must not penalize. Preserve measured facts and method version, add media-specific certificate with reader + media capabilities, test coverage, write/read results, errors and limits. Optical success proves recorded payload readback, not long-term archival stability.
- Tests: synthetic block devices/files, fake recording adapters, media-change events, write protection, unknown identity, blank/finalized/read-only/write-once behavior, partial recording, failed verification, capacity aliasing, cancel/eject and unsupported metrics. Real media matrix on Windows/Linux is a separate maintainer-authorized gate.

## 7. Recommended additions and explicit priorities

P0 = foundation/release gate. P1 = proposed useful 2.0 scope; confirm before expanding implementation. P2 = 2.x candidate, not required for 2.0.

| Priority | Feature | Rationale |
|---|---|---|
| P0 | Shared operation state, event journal, identity/grants and media capabilities | One source of truth across all frontends and agents |
| P1 | Reference profiles by model, firmware, capacity and measurement method | Distinguish normal zonal steps from deviations; compare medians/quantiles, sample count and conditions; keep outliers visible |
| P1 | LBA anomaly atlas and overlay of repeat measurements | Correlate repeatable stalls, historical SMART LBAs, seek latency and transport events |
| P1 | Model-independent diagnostic notebook and reproducible experiment manifest | Resume analysis across agents without re-running hardware IO |
| P1 | Local alerts and completion notifications | Technician can leave workstation without losing visibility |
| P1 | Export bounded, anonymized measurement package (JSON manifest + numeric series + optional PDF) | RC analysis and reproducibility; explicit opt-in, checksums, versioning, no raw user contents |
| P2 | Multi-workstation laboratory dashboard | Several independent hosts, one owner per host; no cross-machine raw commands or central credential requirement |
| P2 | Optional community reference catalog | Explicit consent, anonymization review, versioned data, no default upload, no device/user tracking |
| P2 | Comparative scoring research and calibrated uncertainty | Separate condition, age, stability and risk; never silently alter previous grades |
| P2 | Additional device classes (tape, memory cards, specialized optical metrics) | After capability and hardware feasibility review |

Reference profiles are empirical, not factory specifications. Require sample count, hardware/adapter/pacing/test methodology, firmware, comparable units and actual coverage. Separate media fault, interface fault and measurement-system uncertainty. No health/lifetime guarantee or automatic scoring changes based on model inference.

## 8. Implementation stages and acceptance gates

Each stage: RED -> GREEN -> REFACTOR, small PR, exact-head full CI on Windows/Linux, record evidence in IMPLEMENTATION_STATUS.md; no real destructive tests by development agents. Keep ordinary local offline behavior intact.

| Stage | Deliverable | Acceptance |
|---|---|---|
| V2-00 | Entry audit after Avalonia/TUI 1.0 | Verify releases, open PRs, service inventory, safety architecture and SDK/licensing choices; maintainer accepts security design |
| V2-01 | Shared coordinator, session state, cancellation/ownership | Same fake test via both frontends gives same evidence; one physical owner; competing sessions denied; no orphan IO; legacy DB compatibility |
| V2-02 | Event journal/query API, bounded samples | Replay/gap recovery, monotonic byte counters, bounded slow subscribers, durable terminal state; fault injection for DB/network |
| V2-03 | Local web host, auth, SignalR live dashboard | Default disabled, reconnect and restart tests, stale markers, access-denial tests, no remote test-start route, measured overhead |
| V2-04 | Remote history/certificate/print and notifications | Exact session association, permissions, browser-local print, bounded export, CS/EN and accessibility acceptance |
| V2-05 | Read-only MCP, RC integration | Discovery, schema validation, bounded outputs, redaction tests, no privilege escalation or hardware IO on observer tools; real RC connection |
| V2-06 | Local diagnostic grants and agent notebook | Expiry/revocation, replay and forged grant tests, cancellation, budget and device-change denial; agent disconnect does not break test |
| V2-07 | Active diagnostic tools | Synthetic LBA/seek/pattern experiments; authorization boundary, no raw content, deterministic stop, evidence and audit; local real-device acceptance only |
| V2-08 | Media capability registry and USB flash/floppy/ZIP | Fake capability matrix, fake-capacity detection, legacy sector map, unsupported-feature UI, local hardware tests; fail closed |
| V2-09 | CD/DVD/Blu-ray adapters | Read-only first; capability-specific sacrificial write/verify, WORM vs RW, safe abort/eject, media-specific certificate, hardware matrix |
| V2-10 | Reference comparison, LBA atlas, anonymous export (P1) | Comparable metadata, uncertainty and sample count, privacy tests, reproducible output; no new scoring without approval |
| V2-11 | Security/performance/install/release audit | Threat model, authorization bypass/fuzz tests, reconnect under load, long soak, Windows/Linux hardware/installer checks, manual approval before release |

Stages may be parallelized only when contracts are stable and ownership/safety are preserved. No unsupported media or optional P1 feature may be presented as complete. If an interface cannot safely support write/verify, ship read-only for that medium with a documented limitation and obtain maintainer approval for any scope change.

## 9. Cross-cutting test matrix

- Unit: state transitions, legal ranges/overflow, identity, authorization, error taxonomy, pattern generation, counters, redaction, event replay.
- Integration: synthetic disks and fake media adapters, isolated SQLite upgrade/backup/restore, HTTP/MCP auth, SignalR drop/reconnect, stalled clients, agent restart, storage-full/persistence faults, concurrent access refusal, restore integrity.
- Security: token expiry/revocation, forged IDs, unauthorized group join, cross-session access, hostile Origin, path traversal, prompt injection in imported text, replayed commands, permission changes during operations, stale or replaced media, no arbitrary shell/raw payload. Confirm network gateway cannot become a privileged disk console.
- Performance: compare identical workload with no client vs browser+MCP subscribers; bounded memory/queue, disk telemetry not delayed by network. Run long soak with disconnects and export.
- Manual: Windows/Linux physical HDD/SSD, USB-SATA bridges, flash, floppy, ZIP and optical media as available; disposable/sacrificial write targets only. Confirm all guards, actual PDF, real browser/RC, localization and clean installs/upgrades. Record unavailable hardware as blocker, not pass.
- No release before maintainer approval. A successful mocked test or CI does not establish hardware support.

## 10. Decisions deferred until implementation

- Exact web client framework, host/process packaging, transport SDK and versions, authentication provider and pairing UX.
- Whether remote safe-stop should be enabled at all; default disabled pending maintainer acceptance.
- Supported optical recording backends, legacy interface adapters and availability of physical devices. No promises of blanket compatibility.
- Reference-data thresholds and additional scoring algorithms; community sharing and multi-host coordination are optional later.
- Exact rate/size limits and retention policy after profiling. Any relaxation of existing single-owner or physical authorization rules requires explicit approval.

## 11. Developer handoff

After both 1.0 releases, start at V2-00. Follow AGENTS.md; update root plan/status with exact evidence before changing tasks. Do not replay older completed work or start from speculative APIs. Keep separate CI for web/MCP and synthetic media adapters while preserving existing tests. No network service by default.

Technical references to recheck at implementation:
- [ASP.NET Core SignalR streaming](https://learn.microsoft.com/en-us/aspnet/core/signalr/streaming)
- [SignalR configuration and reconnect](https://learn.microsoft.com/en-us/aspnet/core/signalr/configuration)
- [SignalR security](https://learn.microsoft.com/en-us/aspnet/core/signalr/security)
- [MCP C# SDK transports](https://csharp.sdk.modelcontextprotocol.io/v2/concepts/transports/transports.html)
- [MCP specification](https://modelcontextprotocol.io/specification/)
