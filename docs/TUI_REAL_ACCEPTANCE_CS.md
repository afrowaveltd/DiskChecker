# TUI 1.0 — checklist reálného acceptance testování (CS)

Ruční kontrola po dokončení modernizace (nikdy nespouštět na produkčním disku s daty;
destruktivní část jen na potvrzeném vyřazeném disku a po dokončení běžícího testu).
Automatické testy pokrývají modely, chování tlačítek/fokusu, dialogy, guardy a perzistenci;
tento checklist ověřuje skutečný terminál, ovladače a reálné služby.

## 1. Start, prostředí a vzhled
- [ ] `dcheck` start → dashboard; druhý souběžný start odmítne lock (Avalonia/TUI).
- [ ] Dashboard: levý navigační sloupec, disk list, detail vybraného disku, živý panel
      měření (nebo „žádné aktivní měření“), akční lišta; žádné rozpadlé rámečky
      (zkontrolovat řádky `🛡️ Bezpečný destr.`, `⚙️ Nastavení`, `ℹ️ O aplikaci`).
- [ ] Resize úzký (<100 sloupců) / široký (≥100 sloupců): layout se přepne bez překryvů.
- [ ] Motivy Dark / Light / HighContrast (`F2` nebo Nastavení) + uložení po restartu.
- [ ] `NO_COLOR=1`, `TERM=dumb`, `DISKCHECKER_ASCII=1`: čitelný fallback bez Unicode
      artefaktů; ověřit na Windows Terminal, SSH a Linux terminálu.
- [ ] Jazyk CS / EN / AR: okamžitá změna v Nastavení, `(RTL)` značka u arabštiny,
      všechny nativní obrazovky bez `[[klíč]]`, datum/čísla dle locale.

## 2. Ovládání a navigace
- [ ] Všechny položky navigace (16) se otevřou myší, `Enter` i `Tab`+`Enter`; `Esc`/Zpět
      vrací na dashboard; v klasických obrazovkách vrací kořenový Back na dashboard.
- [ ] Command palette (`Ctrl+P`): filtr bez diakritiky, prázdný výsledek, otevření prvního.
- [ ] Dashboard `F5` obnoví disky, `F6` zaměří seznam disků, `F2` přepne motiv.
- [ ] Tlačítka v akčních lištách všech nativních obrazovek reagují na klik myší,
      `Tab`/`Space`/`Enter`; výchozí volba u potvrzení je vždy bezpečné Zrušit.
- [ ] Nativní dialogy (informace/varování/chyba/potvrzení) se zobrazí jako Terminal.Gui
      okna, ne jako Spectre panel přes obrazovku; po zavření je obrazovka čistá.

## 3. Nativní přehledy (read-only)
- [ ] **Výběr disku**: reálné disky, výběr synchronizuje dashboard, Refresh mimo UI,
      SMART zdraví/známka vybraného disku, otevření SMART přehledu, klasické akce.
- [ ] **SMART Check**: souhrn + atributy, trendy (počet snapshotů/rozsah/degradace nebo
      explicitní nedostupnost), krátký/rozšířený self-test s potvrzením, průběh/status,
      Abort, po dokončení čerstvá data; klasické akce pro log/raw/cache.
- [ ] **Karty disků / Historie / Certifikáty / Reporty / Analýza / Porovnání**:
      načtení reálných dat, filtr, výběr řádku + detail, prázdné/chybové stavy,
      Klasické akce předají řízení se zachovaným výběrem.
- [ ] **Záloha / Obnova**: reálné cílové svazky / nalezené zálohy, `Ano/Ne` vejde se,
      SHA-256 nebo `N/A`, žádný zápis v nativním režimu.
- [ ] **Nastavení**: okamžité uložení jazyka/motivu/jazyka certifikátů/logování,
      Reset/klasické nastavení beze ztráty funkcí.

## 4. Nativní měřicí obrazovky
- [ ] **Test povrchu**: rychlý 512 MB vzorek i plný read scan, živý sparkline, Stop/Esc
      zruší bezpečně, výsledek se uloží.
- [ ] **Seek Test**: doporučení dle SMART, typ testu, průběh/ETA/graf, Stop, uložení
      a certifikát, klasické akce.
- [ ] **Plný test povrchu (zápis nul + ověření)**: nativní potvrzení (výchozí Zrušit),
      kontrola identity, `🔋 Aktivováno řízení napájení` (nebo jasné varování),
      průběh/Stop, po úspěchu nativní nabídka GPT oddílu; po skončení obnovené napájení.
      Jen na vyřazeném disku.

- **Nativní absolutní destruktivní test:** start/stop, průběh 8 fází + sparkline, výsledkový
  panel (známka, skóre, oba průchody sanitizace, tři seek vzory, teplota, certifikát + PDF),
  tlačítka Výsledky / Certifikát / Klasické akce / Zpět; nativní potvrzení s výchozím Zrušit
  a nativní varování; kontrola identity cíle před každou destruktivní fází; napájení aktivní
  (`🔋 Aktivováno řízení napájení`) a po skončení/zrušení obnovené; volitelná příprava GPT
  přes nativní dialogy; certifikát se uloží a otevře se z něj detail.
  Jen na vyřazeném disku.

## 5. Klasické destruktivní workflow (guardy + napájení)
- **Bezpečný destruktivní test:** režimy Záloha+Obnova / Pouze záloha, **formát obrazu RAW
  nebo VHDx** (volba Změnit formát obrazu), cíl na jiném fyzickém disku (stejný disk musí
  být odmítnut), potvrzení s formátem, záloha + SHA-256 ověření, destruktivní test, obnova
  a ověření; po úspěchu je záloha vidět v modulu Obnova a lze ji obnovit do souboru;
  při selhání/zrušení proběhne automatická obnova; u VHDx ověřit hlavičku i payload.
- [ ] **Odolnost proti zmizení disku / USB můstku:** při přerušení USB během Surface/Seek/
  Safe/Destructive testu nebo zálohy musí aplikace zobrazit lokalizované doporučení
  (rozpoznat odpojení zařízení vs. CRC/timeout USB můstku vs. oprávnění/busy), nepokračovat
  v testu jako by byl dokončen a u bezpečného testu zachovat záložní obraz + nabídnout
  nouzovou obnovu po znovupřipojení. Ověřit i zálohu z fyzického Windows disku
  (`\\.\PhysicalDriveN`) a ověření obnovy na fyzický disk po obnově.
- [ ] **Bezpečný destr. (klasický modul Obnova):** objevování záloh (Raw/VHDx i bezpečnostní),
  obnova do souboru; **fyzický cíl jen z detekovaných disků** – systémový a malý disk musí být
  odmítnut, potvrzení ukazuje model/cestu/sériové číslo/velikost, identita cíle se ověřuje
  před a po zápisu, před zápisem se ověří SHA-256 obrazu, po zápisu read-back SHA-256;
  vyzkoušet i záměrné odmítnutí (poškozený obraz, ručně zadaný `/dev/...` bez identity).
- [ ] **Bezpečný destr. klasicky** (tlačítko Klasické akce z nativní obrazovky): 8 fází,
      potvrzení, kontrola identity před každou fází, napájení aktivní po celou dobu,
      výsledky + certifikát, volitelná příprava disku (fallback mimo nativní UI).
- [ ] Záměrně ověřit chybovou cestu (např. odmítnutý inhibitor nebo přerušení):
      test nesmí tiše selhat bez detailu a napájení musí být obnoveno.

## 6. Lokalizace a dokumentace
- [ ] Nové texty self-testů/trendů/dialogů ve všech jazycích (cs/en/ar) bez `[[`.
- [ ] `THIRD-PARTY-NOTICES.md` a O aplikaci obsahují Spectre.Console a Terminal.Gui odkazy.
- [ ] Výsledky zapsat do `IMPLEMENTATION_STATUS.md` (co ověřeno, na jaké sestavě/disku,
      co zbývá); ruční RTL acceptance viz `docs/LOCALIZATION_RTL_ACCEPTANCE_CS.md`.
