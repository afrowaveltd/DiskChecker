# Third-party notices

DiskChecker uses the following third-party libraries; their licenses and authorship are
listed here and in the application's About screen.

## Spectre.Console

- Version: 0.57.x
- License: MIT
- Authors: Patrik Svensson, Phil Scott, Nils Andresen, Cédric Luthi
- Project: https://github.com/spectreconsole/spectre.console
- Used by: DiskChecker.TUI (rich terminal rendering; also used by CLI tooling)

## Terminal.Gui

- Version: 2.2.2 (net10.0 target; selected because 2.6.0 pulls a vulnerable
  `System.Text.Json 11.0.0` advisory on the current feed)
- License: MIT
- Authors: Miguel de Icaza, Tig Kindel (@tig), @BDisp and contributors
- Project: https://github.com/gui-cs/Terminal.Gui
- Used by: DiskChecker.TUI interactive dashboard/shell (Terminal.Gui 2.x)

## Other packages

See the NuGet package references in each `.csproj` for the full dependency list
(Microsoft.Extensions.*, EF Core, SkiaSharp, QuestPDF, MailKit and others).
