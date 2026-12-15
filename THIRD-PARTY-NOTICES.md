# Third-party notices

DiskChecker uses the following third-party libraries; their licenses and authorship are
listed here and in the application's About screen.

## Spectre.Console

- Version: 0.57.x
- License: MIT
- Authors: Patrik Svensson, Phil Scott, Nils Andresen, Cédric Luthi
- Project: https://github.com/spectreconsole/spectre.console
- Used by: DiskChecker.TUI (rich terminal rendering; also used by CLI tooling)

## Planned for TUI 1.0 (not yet referenced)

- Terminal.Gui 2.x — MIT — Miguel de Icaza and contributors / Terminal.Gui v2 authors —
  https://github.com/gui-cs/Terminal.Gui — planned interactive shell engine per
  `docs/TUI_REDESIGN_PLAN_CS.md`; a notice will be finalized when the package is added.

## Other packages

See the NuGet package references in each `.csproj` for the full dependency list
(Microsoft.Extensions.*, EF Core, SkiaSharp, QuestPDF, MailKit and others).
