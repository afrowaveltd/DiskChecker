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
- Lokalizace: všechny nové texty v `cs.json`/`en.json` (později RTL-ready klíče a
  směrové layout API); fallback na klíč, nikdy na češtinu napevno.

## Fázovaný plán

1. **F0 — základ (částečně hotovo):** motivy Dark/Light/HighContrast + ANSI16/monochrome
   + Unicode/ASCII fallback (`TuiThemeManager`, `TuiTheme` dynamické barvy, testy
   `TuiThemeTests`); dokumentace a průzkum knihoven. Zbývá: napojení přepínání motivu
   do Settings/About, `THIRD-PARTY-NOTICES.md`, zavedení Terminal.Gui 2.x + licence.
2. **F1 — shell & navigace:** Terminal.Gui aplikace, horní lišta, levé menu (klávesy
   i myš), stavový řádek s kontextem/verzí, zpět/escape, command palette, resize
   breakpointy (80×24 minimum, široký terminál dvousloupcový dashboard), plynulé buffered
   překreslování; zachovat všechny `ScreenIds` a `StartScreen` přepínače.
3. **F2 — dashboard:** živý přehled vybraného disku (identita, SMART stav, teplota,
   právě běžící test, rychlost čtení/zápisu, latence, průběh, ETA) ze skutečných
   services; prázdný stav bez fiktivních hodnot; živé grafy s ring bufferem.
4. **F3 — obrazovky:** SMART tabulka + historie trendů, výsledky surface/seek,
   destrukční/safe workflow s potvrzením identity, certifikáty/reporty, nastavení
   včetně motivu/jazyka; dialogy a progress komponenty.
5. **F4 — fallback & QA:** `NO_COLOR`, `TERM=dumb`, `DISKCHECKER_ASCII=1`, redirected
   stdin/stdout (stávající TUI testy), SSH, Windows Terminal, Linux terminály; screenshot
   acceptance; lokalizace cs/en; klávesové zkratky a myš.

## Akceptační kritéria

- Všechny existující TUI testy a funkce zůstanou zelené; nové testy pro motivy,
  capability fallback, layout breakpointy a non-blocking progress.
- Stejné výsledky hodnocení a persistence jako Avalonia (sdílené Application služby).
- Žádné blokování měřicích vláken UI dispatchem; ověřeno concurrency testem.
- Viditelné licence/odkazy použitých knihoven a `THIRD-PARTY-NOTICES.md`.
- Žádné fiktivní naměřené hodnoty; neznámá hodnota je `N/A`.
