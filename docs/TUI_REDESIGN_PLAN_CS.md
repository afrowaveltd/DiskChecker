# TUI 1.0 redesign — architecture, knihovny a plán (CS)

## Cíl

DiskChecker TUI není „menší edice“: musí používat stejné doménové, měřicí, bezpečnostní,
hodnoticí a perzistenční služby jako Avalonia a nabídnout moderní terminálový zážitek
(dashboard, navigace, dialogy, živé grafy, motivy, myš, resize, lokalizace, SSH/WT/Linux).

## Průzkum knihoven (stav k 2026-12-15)

| Knihovna | Licence | .NET / stav | Použití v DiskCheckeru |
|---|---|---|---|
| **Spectre.Console** 0.57.x (autoři Patrik Svensson, Phil Scott, Nils Andresen, Cédric Luthi) | MIT | netstandard2.0+, aktuální 0.57.2; už používáno v TUI | Rich statický výstup, tabulky, panely, grafy, neinteraktivní/SSH fallback, exportované texty. |
| **Terminal.Gui** 2.x (autor Miguel de Icaza a přispěvatelé, v2 tým) | MIT | 2.5/2.6 stable targetuje net10.0 (NuGet, 2026) | Doporučeno pro interaktivní full-screen shell: layout, resize, myš, buffered rendering bez blikání, klávesové zkratky, 16/256/truecolor. |

**Rozhodnutí:** cílový interaktivní shell a dashboard postavit na **Terminal.Gui 2.x**
(MIT, kompatibilní s .NET 10), Spectre.Console ponechat pro neinteraktivní/plain režim
a rychlé statické renderables (PDF/text reporty se generují mimo TUI). Licence jsou
permissive (MIT), autorství a odkazy na původní projekty budou viditelné v obrazovce
O aplikaci a v `THIRD-PARTY-NOTICES.md` (doplnit při zavedení balíčku).
Poznámka: Terminal.Gui ještě není v `.csproj` — první slice (motivy/fallback) je
nezávislý na knihovně; zavedení balíčku proběhne v samostatném commitu s licenční noticí.

## Architektura (cílový stav)

```
Měření (Core/Infrastructure, background vlákna)
   │  thread-safe snapshoty / ring buffery (jen zápis, žádné UI volání)
   ▼
Application služby (scoring, persistence, guards) ── stejné pro Avalonia i TUI
   ▼
TUI presentation layer
   ├─ TuiThemeManager (Dark / Light / HighContrast / Ansi16 / Monochrome + ASCII glyfy)
   ├─ Shell (Terminal.Gui Application, menu, status bar, command palette, myš/klávesy)
   ├─ Views: Dashboard, Disks, SMART, Surface, Seek, Safe/Absolute, History, Analysis, Settings
   ├─ Live charts: vlastní buffered ChartView čte ring buffer, downsampling při renderu,
   │              timeout/redraw timer neblokuje měřicí vlákna
   └─ Fallback: Spectre.Console plain/redirected režim (CI, pipe, omezené terminály)
```

Pravidla:
- Žádné volání `UiThread`/`GetResult()` z měřicího vlákna; progress callbacks pouze
  atomicky zapisují do snapshotu/ring bufferu.
- Žádná fiktivní data: chybějící teplota/latence/atribut se zobrazí jako `N/A`/`—`.
- Všechny destruktivní akce jdou přes stejné guardy a `SanitizationTargetIdentity`
  jako Avalonia/TUI dnes; helper/privilege separation řeší P0-08.
- Lokalizace: všechny nové texty v `cs.json`/`en.json`/`ar.json` (a dalších slovnících v
  `Locales/`, například budoucí další jazyk); `Locales/languages.json` dodává nativní název
  a `rtl` příznak, `LanguageCatalog` automaticky rozpozná dostupné slovníky (soubor s
  metadaty se jako jazyk nenabízí), takže přidání slovníku stačí k jeho zobrazení v menu
  obou verzí. Arabština je dodána jako kompletní `ar.json`; RTL jazyky dostanou v TUI
  značku `(RTL)` a metadata; mirroring layoutu necháváme na terminálovém emulátoru (bidi),
  viz plán Arabštiny AUD-P2-09 v `IMPLEMENTATION_PLAN.md` a ruční checklist
  `docs/LOCALIZATION_RTL_ACCEPTANCE_CS.md`. Fallback na klíč, nikdy na češtinu napevno.

## Fázovaný plán

1. **F0 — základ (hotovo, částečně):** motivy Dark/Light/HighContrast + ANSI16/monochrome
   + Unicode/ASCII fallback (`TuiThemeManager`, `TuiTheme` dynamické barvy, testy
   `TuiThemeTests`); dokumentace a průzkum knihoven. **Motiv v Settings (hotovo):**
   `ISettingsService.GetTuiThemeAsync`/`SetTuiThemeAsync` (auto/dark/light/contrast,
   normalizace, persist `TuiTheme` v settings.json, reset na auto); TUI Settings nabízí
   výběr motivu, Save/Reset ihned aplikuje `TuiThemeManager`; dashboard tlačítko Motiv
   volbu uloží; start TUI aplikuje uložený motiv před prvním framem (`auto` respektuje
   `DISKCHECKER_THEME`); testy `SettingsServiceTests`, `SettingsScreenTests`,
   `TuiThemeTests`. Zbývá: kompletní RTL hooky.
2. **F1 — shell & navigace (první slice hotový; F2 první slice hotový):** Terminal.Gui 2.2.2 (MIT, net10.0;
   2.6.0 zamítnuto kvůli zranitelnému `System.Text.Json 11.0.0`) přidán jako výchozí
   interaktivní dashboard (`TuiGuiDashboard`): reálný seznam disků z `ITuiDiskCache`,
   levé navigační menu všech existujících obrazovek, tlačítka Otevřít/Obnovit/Motiv/Ukončit,
   status řádek, dvousloupcový/úzký layout breakpoint (100 sloupců), barevné schéma
   z `TuiThemeManager` (včetně high-contrast/monochrome), `--classic` a `--screen` fallback,
   single-flight `TuiDiskCache`, testy `TuiDashboardTests`. Vybraná obrazovka se otevře
   existujícím `TuiShell` (inkrementální migrace). **F2 detail panel:** výběr disku v seznamu
   zobrazí reálná metadata (název, cesta, kapacita, rozhraní, serial, firmware, SMART ano/ne,
   svazky, příznaky) s `N/A` pro chybějící hodnoty; pro disky s podporou SMART se asynchronně
   načte reálné SMART shrnutí (teplota, zdraví přes sdílený `SafeDestructiveScoring`, hodiny
   běhu) bez blokování UI; nedostupná data se zobrazí jako `SMART data: unavailable`.
   **Živé grafy (hotovo 2026-12-17):** `TuiMeasurementActivityTracker` drží bounded ring buffery rychlosti a latence (120 vzorků, `null` mezery), dashboard vykresluje dvouřádkový sparkline panel (`TuiDashboardModel.FormatActivityCharts`, Unicode/ASCII, `N/A` bez reálného vzorku) aktualizovaný 1× za sekundu bez UI volání z měřicího vlákna; `TuiHost` registruje `ISmartaProvider` jako singleton (sdílená SMART cache).    **Navigace odsudkudkoli (2026-12-17):** všechny klasické obrazovky včetně `BackupScreen`, `RestoreScreen` a `SettingsScreen` nabízejí položku `Navigace` (`ScreenResult.Menu`), hardcoded `☰ Navigace`/ukončovací texty jsou lokalizované; dashboard nabízí všech 16 primárních obrazovek s vyhledáváním (Ctrl+P) a každá nativní obrazovka má Zpět/Esc do dashboardu; testy `TuiNavigationMenuTests`, `TuiNavigationCoverageTests`. Zbývá: vizuální acceptance v SSH/Windows Terminal/Linux terminálech, volitelně nativní destruktivní workflow (zatím záměrně klasicky s potvrzeními). **Klávesové zkratky:** F5 obnoví disky, Esc ukončí dashboard,
   Ctrl+P zaměří hledání obrazovek (mapování testováno v `TuiDashboardTests`).
   **Command palette / filtr navigace:** `TuiCommandPalette.Filter` je čistý, bez diakritiky
   a case-insensitive filtr podle názvu nebo ID obrazovky; dashboard má nad navigací
   `TextField` (Enter otevře první výsledek, Open respektuje filtr, prázdný výsledek
   zobrazí lokalizovanou hlášku). Testy v `TuiDashboardTests` (13/13). **Návrat do dashboardu:** při spuštění z
   dashboardu vrací `Back` na kořenové klasické obrazovce zpět do dashboardu (sentinelový
   exit kód `TuiShell.ReturnToDashboardExitCode`, `Program` smyčka dashboard ↔ shell);
   klasické spuštění `--classic`/`--screen` beze změny.   **Live data foundation:** bounded
   `TuiLiveSeries` (thread-safe ring buffer, `null` chybějící vzorky, downsampling) a
   `TuiSparkline` (Unicode/ASCII, mezery pro chybějící data, `N/A` bez reálného vzorku)
   připravené pro živé grafy F2/F3; testy `TuiLiveChartTests`. **ASCII fallback dashboardu:**
   `TuiDashboardFormats` volí `·`/`●`/`—` nebo ASCII `|`/`*`/`-` podle `TuiThemeManager.SupportsUnicode`
   (řádky disků, detail, status, titulek); test `AsciiFallbackUsesPlainDashboardGlyphs...`.
   **F3 první nativní obrazovky:** `TuiGuiAbout` (Terminal.Gui) s reálnými systémovými
   informacemi, licencemi a varováním; `TuiAboutModel.BuildLines` je čistý a testovaný
   (`TuiAboutNativeTests`); otevírá se z dashboardu a vrací se do dashboardu, klasická
   `--screen about`/`--classic` zůstává. **Nativní SMART přehled:** `TuiGuiSmartOverview`
   načítá reálná SMART data vybraného disku asynchronně (10 s timeout, generation guard),
   zobrazuje souhrn a atributy seřazené podle ID; chybějící hodnoty jsou `N/A`, žádná data
   `SMART data: unavailable`; tlačítko „Další akce (klasický režim)" předá řízení klasické
   SMART obrazovce (žádná ztráta funkcí), Zpět/Esc vrací do dashboardu; dashboard
   synchronizuje vybraný disk do `context.Selection` (`SynchronizeSelection`, stejný disk
   zachová vybranou kartu). Testy `TuiSmartOverviewTests` (3/3), `TuiDashboardTests` (15/15).
   **Nativní rychlé nastavení:** `TuiGuiSettings` umí měnit jazyk, motiv, jazyk certifikátů
   a logování s okamžitým uložením a aplikací; pokročilá nastavení (databáze, zálohy,
   e-maily) předává tlačítkem klasickému Settings (žádná ztráta funkcí); Zpět/Esc vrací
   do dashboardu; `TuiSettingsOverviewModel` čistě cyklí a formátuje hodnoty; testy
   `TuiSettingsNativeTests` (2/2).
   **Nativní přehled reportů:** `TuiGuiReports` asynchronně načítá reálné uložené testy
   z databáze (karty + sessions), filtruje podle modelu/sériového čísla/typu/známky/data,
   zobrazuje řádky a KPI detail vybraného testu (chybějící teploty `N/A`, žádné nulové
   náhrady); tlačítko „Klasické akce" předá řízení klasickému Report (plný report,
   certifikát PDF, smazání), Zpět/Esc vrací do dashboardu; `TuiReportsModel` čistě filtruje
   a formátuje; testy `TuiReportsNativeTests` (3/3), celá TUI sada 345/345.
   **Nativní seek test s živým měřením:** `TuiGuiSeek` spouští reálný `SeekTestService`
   s doporučením podle SMART (příliš opotřebený disk se v nativním režimu nespustí, jen
   klasický s potvrzením), měřicí callback pouze zapisuje do thread-safe
   `TuiSeekProgressState` a bounded `TuiLiveSeries`, UI čte snapshot přes Terminal.Gui
   timeout (žádné UI volání z měřicího vlákna), živý sparkline `TuiSparkline` (ASCII/Unicode,
   mezery pro chyby), průběh/ETA a výsledkové metriky; Stop/Esc za běhu měření bezpečně
   zruší, dokončený výsledek se uloží a vystaví certifikát přes sdílenou
   `SeekResultPersistenceService` (používá i klasická SeekTestScreen), tlačítko
   „Klasické akce" předá vlastní vzory/detail klasickému Seek; testy `TuiSeekNativeTests`
   (4/4), `SeekTestScreenTests` (11/11), celá TUI sada 349/349.
   **Nativní read-only test povrchu:** `TuiGuiSurface` nabízí jen nedestruktivní sekvenční
   čtení (celý disk nebo rychlý 512MB vzorek) s živým throughput sparkline přes bounded
   `TuiLiveSeries` a thread-safe `TuiSurfaceProgressState` (progress reporter nikdy nevolá
   UI; Terminal.Gui timer čte snapshot), průběh/ETA a výsledkové metriky; Stop/Esc za běhu
   bezpečně zruší, dokončený výsledek se uloží přes sdílenou `SurfaceResultPersistenceService`
   (používá i klasická SurfaceTestScreen), `FullDiskRead` se značí jen při skutečném
   dokončeném čtení celé kapacity; destruktivní zápis+ověření a sanitizace zůstávají
   záměrně jen v klasickém režimu s potvrzeními (tlačítko Klasické akce). Testy
   `TuiSurfaceNativeTests` (4/4), `SurfaceTestScreenTests` (7/7), celá TUI sada 353/353.
   **Nativní prohlížeč certifikátů:** `TuiGuiCertificates` asynchronně načítá reálné karty
   a certifikáty z databáze, filtruje podle modelu/sériového čísla/čísla certifikátu/známky,
   zobrazuje řádky (Unicode/ASCII oddělovače) a detail vybraného certifikátu (číslo, disk,
   test/známka/skóre, vygenerováno, doba/chyby, doporučení, poznámky); PDF export,
   technický posudek a otevření karty disku zůstávají přes tlačítko Klasické akce v
   klasickém prohlížeči; Zpět/Esc vrací do dashboardu; `TuiCertificatesModel` čistě filtruje
   a formátuje; testy `TuiCertificatesNativeTests` (4/4), celá TUI sada 357/357.
   **Nativní karty disků:** `TuiGuiCards` asynchronně načítá reálné karty z databáze,
   filtruje podle modelu/sériového čísla/poznámek/známky, zobrazuje řádky včetně značky
   archivovaná/zamčená a detail (model, sériové číslo, cesta, kapacita, typ/rozhraní,
   známka/skóre, počet testů, vytvořeno, poslední test, archivace, důvod, poznámky);
   chybějící data jsou `N/A`, vybraná karta se synchronizuje do `context.Selection`;
   archivace/obnovení, poznámky, detail karty, certifikát a slučování duplicit zůstávají
   v klasickém režimu přes tlačítko Klasické akce; `TuiCardsModel` čistě filtruje a
   formátuje; testy `TuiCardsNativeTests` (4/4), celá TUI sada 361/361.
   **Nativní historie testů:** `TuiGuiHistory` asynchronně načítá reálné reporty z
   `TestHistoryService` (při absenci reportů legacy historii z `HistoryService`), filtruje
   podle disku/sériového čísla/typu/známky/data, zobrazuje řádky a detail (datum, disk, typ,
   hodnocení, stav, chyby, trvání, sériové číslo, poznámky); chybějící hodnoty jsou `N/A`;
   detail/certifikát, mazání a vymazání historie zůstávají v klasickém režimu přes tlačítko
   Klasické akce; `TuiHistoryModel` čistě filtruje a formátuje; testy `TuiHistoryNativeTests`
   (4/4), celá TUI sada 368/368.
   **Nativní read-only přehled záloh pro obnovu:** `TuiGuiRestore` skenuje připojené svazky
   (`TuiImageBackupService.ScanBackups`) mimo UI vlákno, filtruje podle modelu/zdrojového
   disku/data/režimu/složky, zobrazuje řádky a detail (model, zdrojový disk, datum, režim,
   velikost, části, nečitelné bajty, SHA-256 nebo `N/A`, dostupnost obrazu, složka zálohy);
   nativní režim nikdy nezapisuje na disk — skutečná obnova a ruční manifest zůstávají v
   klasickém Restore s dvojím potvrzením a ověřením přes tlačítko Klasické akce;
   `TuiRestoreModel` čistě filtruje a formátuje; testy `TuiRestoreNativeTests` (4/4),
   celá TUI sada 372/372.
   **Nativní porovnání dvou disků:** `TuiGuiComparison` načítá reálné testované karty
   z databáze (aktivní, TestCount > 0), filtruje podle modelu/sériového čísla/známky,
   umožňuje zvolit Disk 1 a Disk 2 (stejný disk odmítne), volá sdílené
   `IDiskComparisonService.CompareAsync` i `ComparePerformanceAsync` a zobrazuje pořadí
   (známka, skóre, zápis/čtení jen při skutečném měření, jinak `N/A`, chyby, doporučení)
   a výkonové porovnání; nativní režim je read-only, více disků (2–5) a klasický detailní
   výkon zůstávají přes tlačítko Klasické akce; `TuiComparisonModel` čistě filtruje a
   formátuje; testy `TuiComparisonNativeTests` (4/4), celá TUI sada 376/376.
   **Nativní analýza měření:** `TuiGuiAnalysis` asynchronně načítá reálné uložené měření
   (`ITestAnalysisDataService`), filtruje podle disku/sériového čísla/typu/známky,
   zobrazuje řádky a detail: disk/sériové číslo, typ/známku/skóre/trvání, počty telemetrie/
   anomálií/stallů/seek vzorků, SMART souhrn a trendy (`SmartTrendService`), top anomálie
   (fáze, rozsah %, průměr/max rychlost, odchylka, závažnost, typ defektu) a top stally
   (fáze, rozsah %, trvání, bajty); chybějící data jsou výslovně nedostupná/`N/A`; grafy,
   zoom a detail událostí zůstávají v klasickém Analysis přes tlačítko Klasické akce;
   `TuiAnalysisModel` čistě filtruje a formátuje; testy `TuiAnalysisNativeTests` (4/4),
   celá TUI sada 380/380.
   **Nativní read-only přehled připravenosti zálohy:** `TuiGuiBackup` načítá zdrojový disk
   a zapisovatelné cílové svazky mimo UI vlákno, přepíná režim Raw/VHDx, počítá potřebné
   místo, volné místo a systémovou rezervu, výslovně ukáže `Ano/Ne` zda se vejde a
   připravenost/varování; nativní režim nic nezapisuje, skutečná záloha (včetně souborové
   s výběrem složek, potvrzení a průběhu) zůstává v klasickém Backup přes tlačítko
   Klasické akce; `TuiBackupModel` čistě formátuje; testy `TuiBackupNativeTests` (4/4),
   celá TUI sada 384/384.
   **Nativní výběr disku + oprava tlačítek (hotovo 2026-12-21):** `TuiGuiDiskSelection`
   (Terminal.Gui) nahrazuje klasickou obrazovku po výběru „Výběr disku“ v dashboardu: načítá
   reálné disky z `ITuiDiskCache`, řádky/detail formátuje čistý `TuiDiskSelectionModel`
   (skutečné fieldy, `N/A` pro chybějící data), vybraný disk synchronizuje do sdíleného
   `TuiSelection`, asynchronně (10 s timeout + generation guard) doplní SMART zdraví a
   známku/skóre vybraného disku, obnovuje seznam mimo UI vlákno a nabízí nativní přechod do
   SMART přehledu i klasický handoff pro zámek/historii. **Oprava nefunkčních tlačítek:**
   v Terminal.Gui 2.2.2 `Button.IsDefault` u sourozence přesměruje `Command.Accept`
   tlačítka, které není výchozí, na default view a spolkne jeho `Accepted`; navíc `FrameView` s
   `TabStop = NoStop` skrývá děti z Tab řetězce (GetFocusChain čte jen přímé potomky).
   `TuiGuiLayout.ConfigureFrame` nyní používá `TabBehavior.TabStop` a
   `TuiGuiLayout.AddActionButtons` přidává tlačítka bez `IsDefault`; všechny nativní obrazovky
   jdou přes tento helper (`TuiGuiLayoutTests` 2/2, celá TUI sada 418/418).
   **Rámečky navigace, výkonové guardy a nativní dialogy (hotovo 2026-12-22):**
   * Rozpadlý rámeček hlavní navigace způsobily lokalizované popisky s emoji variant
     selectorem U+FE0F (`🛡️`, `⚙️`, `ℹ️`): Terminal.Gui 2.2.2 je měří na 1 buňku, ale
     terminál je vykreslí na 2, takže řádkový padding přeskočí o buňku do levého rámečku
     obsahu. `TuiGuiText.ForTerminal` odstraní U+FE0F z textů předávaných Terminal.Gui
     (navigation labels, tlačítka přes `AddActionButtons`, titulky About/Settings).
   * TUI destruktivní workflow dříve vůbec nespouštělo `IPowerManagementService` (na rozdíl
     od Avalonia), takže dlouhý test mohl selhat uspáním. `TuiPowerSession` sdílí
     `PowerSessionGuard` start/stop včetně lokalizovaných varování; `AbsoluteDestructiveScreen`,
     `SafeDestructiveScreen` a nativní `TuiGuiSurface` drží relaci aktivní a obnoví ji i při
     selhání/zrušení.
   * Nativní obrazovky nesmí volat Spectre `context.Dialogs` během běhu Terminal.Gui driveru;
     `TuiGuiDialogs` obaluje nativní `MessageBox` (Continue/Cancel s Cancel jako výchozím,
     danger schéma, výběr FS tlačítky) a `TuiPartitionPrompts` umožňuje nativní potvrzení
     i post-test nabídce GPT oddílu. SMART přehled nově zobrazuje reálnou uloženou historii
     trendů (`SmartTrendService`, karta přes `TuiDiskCardLookup`, snapshoty/rozsah/degradace
     nebo explicitní nedostupnost). Testy: `TuiDashboardTests` (+2), `TuiGuiDialogsTests` (3/3),
     `PostTestPartitionSafetyTests` (+2), `AbsoluteDestructiveScreenTests` (+3),
     `SafeDestructiveScreenTests` (+2), `TuiSmartOverviewTests` (+3), celá TUI sada
     **433/433**, build 0/0.
   **SMART self-testy v nativním přehledu (hotovo 2026-12-22):** `TuiGuiSmartOverview`
   nabízí Krátký/Rozšířený self-test a Přerušit s nativním potvrzením, odmítnutím systémového
   disku, asynchronním spuštěním přes `SmartCheckService`, pollingem stavu mimo UI vlákno
   (`AddTimeout` + `app.Invoke`, žádné UI volání z workeru), zobrazením posledního výsledku
   z logu (lokalizované typy/stavy) a čerstvým načtením SMART dat po dokončení/abortu.
   Nové klíče cs/en/ar `Tui.Smart.Overview.SelfTest*` (4239 klíčů); testy
   `TuiSmartOverviewTests` (+2, celkem 8/8), `LocalizationCoverageTests` zelené, plná TUI
   sada **435/435**, build 0/0. Ruční acceptance checklist pro závěrečnou společnou revizi:
   `docs/TUI_REAL_ACCEPTANCE_CS.md`.
   **Nativní absolutní destruktivní test (hotovo 2026-12-22):** `TuiGuiAbsoluteDestructive`
   je nyní plnohodnotná nativní obrazovka (start/stop, průběh 8 fází, sparkline, výsledkový
   panel s známkou/skóre/sanitizacemi/seeky/teplotou/certifikátem, tlačítka Výsledky,
   Certifikát, Klasické akce, Zpět). Sdílí stejný ověřený workflow s klasickou obrazovkou
   (`AbsoluteDestructiveScreen` nově nabízí interní `ResetRunState`, `CreateRunProgress`,
   `ExecutePhasesAsync`, `CompleteRunAsync`): 2× zero-fill+verify, 3 seek vzory, SMART
   před/po, uložení session/certifikátu a volitelná příprava GPT oddílu. Bezpečnost odpovídá
   plnému sanitizačnímu testu: systémový disk odmítnut, identita cíle svázána před potvrzením
   a fail-closed ověřována před každou sanitizací i seek fází, potvrzení jako nebezpečné
   s výchozím Zrušit, napájení přes `TuiPowerSession` (varování nativním dialogem, obnova
   vždy), partition prompt přes nativní `TuiPartitionPrompts` (UI vlákno přes `app.Invoke`),
   žádné Spectre dialogy. Klasická obrazovka zůstává dostupná přes „Klasické akce“. Nové
   cs/en/ar klíče `Tui.AbsoluteDestructive.*` (4314 klíčů); testy
   `AbsoluteDestructiveNativeTests` (3/3), stávající `AbsoluteDestructiveScreenTests`
   a `PostTestPartitionSafetyTests` beze změn, plná TUI sada **438/438**, build 0/0.
   **Bezpečný test + modul záloha/obnova (audit a sjednocení, hotovo 2026-12-22):**
   `SafeDestructiveScreen` nově nabízí **RAW i pevný VHDx obraz** (volba formátu, sdílený
   `TuiVhdxImageUtility`) a zapisuje manifest kompatibilní s modulem zálohování/obnovy
   (`Mode`, `DataStartOffset`, `VirtualDiskBytes`, `MountableImage`, `Sha256`, `UnreadableBytes`),
   takže bezpečnostní zálohy jsou `TuiImageBackupService` objevitelné (`ReadBackup`/`ScanBackups`)
   a obnovitelné modulem; staré raw manifesty zůstávají kompatibilní. Přidán `TuiBackupDestinationSafety`:
   fyzický zdroj nesmí zálohovat na svazek stejného fyzického disku (Windows disk extents,
   Linux lsblk, neznámé mapování fail-closed) – vynuceno při objevování cílů, před potvrzením
   i v obou zálohovacích službách. Obrazy i manifesty se před ověřením/destruktivní fází
   fyzicky flushují (`Flush(flushToDisk:true)`), VHDx se validuje hlavičkou/offsetem/velikostí
   před otevřením cíle, obnova na běžný soubor zkracuje přebývající bajty, částečně nečitelná
   záloha už nemůže mít v certifikátu `DataVerified=true`. Přidány testy nad syntetickým
   MBR virtuálním diskem s EFI (FAT32) a NTFS oddíly: RAW i VHDx round-trip modulu, plný
   bezpečný test včetně nouzové obnovy a BackupOnly, tamper VHDx payloadu před cílovým I/O,
   volba formátu a odmítnutí stejného disku jako cíle. Soubory:
   `tests/DiskChecker.Tui.Tests/SafeVirtualDiskRoundTripTests.cs` (8 testů),
   `BackupDestinationSafetyTests.cs` (4 testy), plná TUI sada **450/450**, build 0/0.
   **Guardovaná obnova na fyzický disk + integritní kontrola (hotovo 2026-12-22):**
   `TuiImageBackupService.RestoreAsync` podporuje obnovu na fyzický disk pouze s potvrzeným
   `TargetDisk` z detekce a `VerifyTarget` callbackem; ručně zadaná cesta `/dev/...` nebo
   `PhysicalDrive...` bez identity dál končí `NotSupportedException`. Před otevřením cíle se
   ověří SHA-256 celého payloadu obrazu, vyžaduje se manifestový checksum a bezeztrátový obraz
   (`UnreadableBytes == 0`), odmítne se systémový disk, malý cíl, neplatná VHDx geometrie či
   neshoda cesty; identita cíle se znovu ověří před zápisem i po něm před read-backem;
   zápis jde přes `DiskStreamIoWatchdog`, write-through, flush na disk a po zápisu se celý
   cílový region znovu zahashuje a porovná. Klasická `RestoreScreen` nabízí fyzické cíle jen
   z detekovaných disků, zachytí `PhysicalTargetIdentity` před potvrzeními, zobrazí model,
   cestu, sériové číslo a velikost, odmítne systémový/malý disk a použije `PhysicalTargetGuard`.
   Testy `RestoreDeviceIntegrityTests` (12): guardovaný zápis + read-back + dvojí ověření
   identity, VHDx na zařízení, chybějící guard, systémový disk, malý cíl, částečný obraz bez
   checksumu, změna identity před zápisem, poškozený obraz před cílovým I/O, read-back
   neshoda, obrazovka fyzické obnovy, odmítnutí systémového/malého disku, ručně zadaný
   block device bez identity. Plná TUI sada **462/462**, build 0/0, commit `bab531b`.
   **Diagnóza selhání a odolnost proti zmizení disku / USB můstku (audit hotovo 2026-12-22):**
   `DiskFailureClassifier` (Core) rozlišuje `DeviceDisappeared`, `DeviceNotReady`,
   `UsbBridgeCommunication`, `IoTimeout`, `MediaReadError`, `DataIntegrity`, `AccessDenied`,
   `DeviceBusy`, `OpenFailed`, `InvalidOperation` a pravděpodobnou stranu (`Device` /
   `UsbBridgeOrCable` / `HostOrPermission`) včetně lokalizovaných doporučení
   `DiskFailure.Advice.*` (cs/en/ar 4340 klíčů). `SeekTestExecutor` zachytává nativní
   chybu čtení (Win32 kód / Linux errno), okamžitě ukončí test při zmizení disku, not-ready,
   odepření přístupu nebo busy a po 3 po sobě jdoucích timeoutech/USB chybách, místo aby
   dokončil tisíce seeků; neotevření zařízení už není „dokončený“ výsledek se samými chybami;
   výsledek nese `FailureKind/Side/Code/AdviceKey`. Nativní i klasický seek v TUI zobrazí
   chybu zařízení s doporučením místo záměny za zrušení uživatelem. `SurfaceReadScanner`
   nikdy neoznačí `FullDiskRead` po předčasném konci nebo I/O chybě, klasifikuje je a čtení
   běží přes `DiskStreamIoWatchdog` s timeout diagnózou; `TuiSurfaceTestRunner` odmítne
   nulové zařízení, klasifikuje předčasný konec/zápis/ověření (s příznakem USB), přenáší
   diagnózu do `SurfaceTestResult` a používá watchdog pro čtení/zápis/flush; obě TUI
   obrazovky přidávají doporučení. `AbsoluteDestructiveScreen` i `SafeDestructiveScreen`
   přeruší workflow při abortovaném seek výsledku (dříve fázi označily jako hotovou a
   pokračovaly; Safe spustí nouzovou obnovu), přidávají diagnózu k chybám, diagnostikují
   chybové detaily sanitizace a Absolute lokalizuje recovery stavy. Záloha/obnova: opraveny
   dvě chyby Windows device cest (`File.Exists`/`FileInfo` odmítly `\\.\PhysicalDriveN`) v
   `TuiSafeWorkflowService.VerifyRestoreAsync` a `TuiImageBackupService.RunImageAsync`;
   záloha při zmizení disku nebo zkráceném zdroji okamžitě selže s diagnózou místo
   doplnění až 64 bloků nul a obvinění disku; obrazovky Backup/Restore přidávají doporučení.
   Repozitář: chybějící `TestSessions_TemperatureSamples` při čerstvém `EnsureCreated`
   vrací povrchové teploty místo pádu. Settings: load/save race vyřešen awaitem úvodního
   načtení. Testy: `DiskFailureClassifierTests` (8), `SeekTestExecutorDiagnosticsTests` (11),
   rozšířené `SurfaceReadScannerTests`, `TuiSurfaceNativeTests`, `TuiSeekNativeTests`,
   `AbsoluteDestructiveScreenTests`, `SafeDestructiveScreenTests`,
   `SafeVirtualDiskRoundTripTests`, `BackupDevicePathTests` (2); TUI sada **473/473**,
   build 0/0, commity `43eff7f`, `301601a`, `e946e5f`.
   **Živý panel měření na dashboardu:** `TuiMeasurementActivityTracker` je thread-safe
   mailbox (krátký lock, žádné UI volání z měřicího callbacku), do kterého nativní Seek a
   Surface zapisují typ testu, disk, průběh, fázi, rychlost a latenci; `TuiDashboardModel.FormatActivity`
   formátuje `Živé měření: …` s `N/A` pro chybějící hodnoty a `žádné aktivní měření` bez
   běhu; dashboard panel 1× za sekundu aktualizuje přes `Application.AddTimeout`; tracker se
   čistí při dokončení/zrušení/chybě; testy `TuiMeasurementActivityTests` (3/3), celá TUI
   sada 388/388.
3. **F2 — dashboard:** živý přehled vybraného disku (identita, SMART stav, teplota,
   právě běžící test, rychlost čtení/zápisu, latence, průběh, ETA) ze skutečných
   services; prázdný stav bez fiktivních hodnot; živé grafy s ring bufferem.
4. **F3 — obrazovky:** SMART tabulka + historie trendů, výsledky surface/seek,
   destrukční/safe workflow s potvrzením identity, certifikáty/reporty, nastavení
   včetně motivu/jazyka; dialogy a progress komponenty.
5. **F4 — fallback & QA:** `NO_COLOR`, `TERM=dumb`, `DISKCHECKER_ASCII=1`, redirected
   stdin/stdout (stávající TUI testy), SSH, Windows Terminal, Linux terminály; screenshot
   acceptance; lokalizace cs/en a dynamické jazyky z `Locales/*.json` + `languages.json`
   (nativní názvy, RTL značka `(RTL)`); plán Arabštiny a RTL acceptance = AUD-P2-09;
   klávesové zkratky a myš. **Stav 2026-12-21:** myš/klávesy: opraveno směrování kliknutí
   na vedlejší tlačítka (žádné `IsDefault` mezi sourozenci) a Tab dosažení tlačítek ve
   framech; testy `TuiGuiLayoutTests` 2/2. Manuální vizuální acceptance (SSH/Windows
   Terminal/Linux, RTL) zůstává otevřená.

## Akceptační kritéria

- Všechny existující TUI testy a funkce zůstanou zelené; nové testy pro motivy,
  capability fallback, layout breakpointy a non-blocking progress.
- Stejné výsledky hodnocení a persistence jako Avalonia (sdílené Application služby).
- Žádné blokování měřicích vláken UI dispatchem; ověřeno concurrency testem.
- Viditelné licence/odkazy použitých knihoven a `THIRD-PARTY-NOTICES.md`.
- Žádné fiktivní naměřené hodnoty; neznámá hodnota je `N/A`.
