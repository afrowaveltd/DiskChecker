# Localization, RTL a vizuální acceptance (CS)

Ruční acceptance pro jazykové mutace, RTL (Arabština) a terminálové fallbacky. Automatické
testy pokrývají katalog, překladovou úplnost, placeholdery, `FlowDirection` logiku a
formátování; níže uvedené body vyžadují skutečné okno / terminál a proto se doplňují ručně
(podepsané datum, prostředí, výsledek).

## 1. Avalonia (GUI)

Předpoklad: `Locales/ar.json` i `Locales/languages.json` jsou ve výstupní složce.

| # | Krok | Očekávaný výsledek | Stav |
|---|------|--------------------|------|
| A1 | Spustit aplikaci, otevřít menu jazyka v hlavičce | Nabídka obsahuje `Česky`, `English`, `العربية (RTL)` (a další slovníky přítomné v `Locales/`) | ☐ |
| A2 | Zvolit `العربية (RTL)` | Hlavní okno se přepne na `FlowDirection=RightToLeft`, texty jsou arabsky, žádné `[[klíč]]` | ☐ |
| A3 | Otevřít Nastavení | Sekce/řádky se zrcadlí zprava doleva, ovládací prvky zůstávají použitelné, toolbar a seznam jazyků čitelné | ☐ |
| A4 | Otevřít dialog (potvrzení / info / input) v arabštině | Dialog je RTL, tlačítka a text nejsou oříznuté, Enter/Esc fungují | ☐ |
| A5 | Přepnout zpět na `Česky`, poté `English` | Okno i dialogy se vrátí do LTR, texty se změní bez restartu | ☐ |
| A6 | Zkontrolovat Reports / Certificates / PDF náhled v arabštině | Žádné `[[` klíče, čísla a jednotky jsou čitelné, datum neobsahuje české měsíce | ☐ |
| A7 | Zkontrolovat vzhled při 100 %, 125 %, 150 % škálování | Žádné překryté nebo uříznuté arabské texty, minimální šířka okna respektována | ☐ |

## 2. TUI – nativní Terminal.Gui režim

| # | Krok | Očekávaný výsledek | Stav |
|---|------|--------------------|------|
| T1 | Spustit `dcheck` v Windows Terminal (UTF-8, TrueColor) | Dashboard naběhne, bez artefaktů; v Nastavení je `العربية (RTL)` s nativním názvem | ☐ |
| T2 | Zvolit Arabštinu v nativním rychlém nastavení i v klasickém Nastavení | Texty se přepnou na arabštinu, nabídka zachová nativní názvy a značku `(RTL)` | ☐ |
| T3 | Projít dashboard, karty, SMART, reporty, historii, certifikáty, analýzu, porovnání, zálohu, obnovu, seek, surface, About | Žádné `[[klíč]]`, žádné české zbytky v arabském režimu (kromě nativních názvů), hodnoty `N/A`/`—` podle skutečnosti | ☐ |
| T4 | Zkontrolovat zarovnání arabských řádků a tabulek | Emulátor aplikuje bidi; sloupce nejsou rozbité, čísla a jednotky zůstávají LTR; TUI layout nezrcadlí násilně | ☐ |
| T5 | Přepnout na `cs`, `en`, zpět `ar` | Změna se projeví bez restartu nebo po znovuotevření obrazovky; nastavení se uloží | ☐ |

### Fallbacky

| # | Krok | Očekávaný výsledek | Stav |
|---|------|--------------------|------|
| F1 | `DISKCHECKER_ASCII=1` + Arabština | ASCII oddělovače `|`/`*`, žádné Unicode glyfy, text arabsky (nebo dokumentovaný fallback) | ☐ |
| F2 | `NO_COLOR=1` | Bez barev, čitelná hierarchie, zvýraznění výběru zůstává | ☐ |
| F3 | `TERM=dumb` nebo přesměrované stdin/stdout | Klasický/neinteraktivní fallback bez pádu, návod v `docs/TUI_GUIDE_CS.md` | ☐ |
| F4 | Úzký terminál (< 60 sloupců) | Srozumitelná zpráva / minimální šířka, žádný pád | ☐ |

## 3. SSH a Linux terminály

| # | Krok | Očekávaný výsledek | Stav |
|---|------|--------------------|------|
| L1 | SSH do Linuxu, `LANG=C.UTF-8` nebo `cs_CZ.UTF-8`, `LC_ALL` nastaveno | TUI naběhne, Unicode/ASCII dle terminálu, arabské texty bez `[[` | ☐ |
| L2 | SSH s `TERM=xterm-256color` bez TrueColor | Paleta se přizpůsobí (ANSI16), čitelnost zachována | ☐ |
| L3 | Přímý Linux terminál (GNOME Console / Konsole) s arabštinou | Bidi shaping v pořádku, bez rozbitých sloupců | ☐ |
| L4 | `DISKCHECKER_THEME=light` / `dark` / `auto` | Motiv se aplikuje, text zůstává kontrastní i v arabštině | ☐ |

## 4. Poznámky

- TUI záměrně **nezrcadlí** vlastní layout (řádky/odstavce); spoléhá na bidi shaping
  terminálového emulátoru. Případné omezení emulátoru (např. `TERM=dumb`) je popsáno v
  `docs/TUI_GUIDE_CS.md`.
- Automatické testy: `LanguageCatalogTests`, `TuiLocaleServiceTests`,
  `TuiSettingsNativeTests`, `LocalizationCoverageTests`, `ArabicLocaleTests`,
  `EnglishLocaleLeakageTests`.
- Výsledky ruční acceptance doplňte do `IMPLEMENTATION_STATUS.md` (datum, prostředí,
  terminál/verze, screenshot nebo poznámka).
