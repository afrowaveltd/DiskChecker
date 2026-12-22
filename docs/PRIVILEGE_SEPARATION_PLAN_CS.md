# Linux privilege separation plan (DiskChecker 1.x)

## Problém

Avalonia GUI se na Linuxu spouští jako root (`Program.cs` vyžaduje euid 0), protože
potřebuje přímý přístup k blokovým zařízením. Jako root ale běží celé UI, PDF renderer,
parsery obrázků, SMTP stack i databázové připojení. Případná zranitelnost v kterékoli
z těchto částí má okamžitě root práva.

## Cílový stav

1. **Neprivilegované GUI** běží jako přihlášený uživatel (i pod Wayland/X11).
2. **Úzký privilegovaný helper** `diskchecker-helper` (D-Bus služba aktivovaná polkitem,
   případně setuid wrapper s minimálním API) provádí pouze:
   - výčet blokových zařízení a jejich identity (serial, kapacita, model, mount/swap stav),
   - exkluzivní otevření celého disku a zápis/ověření nul s proudem pokroku,
   - odpojení svazků / swapoff / vytvoření GPT / formát (samostatná potvrzená operace),
   - předání handle nebo FD dvojice přes SCM_RIGHTS (GUI nikdy nedostane root shell).
3. Helper **sám** ověřuje identitu cíle (cesta + serial + kapacita + fresh SMART/identita
   handle) před každým destruktivním krokem a při neshodě/nejistotě odmítne operaci.
4. Helper nepřijímá od GUI žádné shellové příkazy ani cesty k execování; operace jsou
   pevně dané RPC metody s validovanými parametry.
5. Zálohy, exporty a logy nikdy neobsahují přihlašovací údaje (vynuceno testy).

## Etapy

1. **Dokumentace a oddělení kódu (bez změny chování)** – přesunout raw I/O a sanitizaci
   do samostatné assembly `DiskChecker.Platform.Linux` bez závislosti na UI.
2. **Helper proces** – minimální D-Bus služba s polkit policy (`org.diskchecker.helper`),
   whitelist metod, timeouty a logování bez tajemství; integrační testy proti loopback
   souborovému bloku (nikdy proti fyzickému disku).
3. **Klient v GUI/TUI** – nahradit přímé volání `LinuxDiskSanitizationService` a
   `LinuxDiskDetectionService` IPC klientem; `Program.cs` už nevyžaduje euid 0.
4. **Fallback pro 1.x** – pokud helper není nainstalovaný, aplikace nabídne pouze
   read-only režim (SMART, reporty) a destruktivní operace odmítne s návodem k instalaci;
   nikdy se nevrátí k „spusť celé GUI jako root“.
5. **Balíčky** – DEB/RPM/AppImage doplní helper + polkit pravidlo; instalátor ověří verzi
   a podepsaný binární soubor.

## Bezpečnostní požadavky na helper

- Žádné volání `/bin/bash -c`, žádné skládání shellových příkazů; vše přes `ArgumentList`
  nebo přímé syscally.
- Před zápisem ověřit exkluzivitu (`O_EXCL`, kontrola `/proc/self/mountinfo` a `/proc/swaps`)
  a shodu identity s potvrzeným cílem; jinak vrátit chybu.
- Po timeoutu nativní I/O nedovolit uvolnění bufferu/handle, dokud operace nedoběhne
  (viz `SeekIoLease`).
- Všechny destruktivní metody vyžadují explicitní potvrzení z GUI včetně identity disku;
  helper si potvrzení sám znovu ověří proti živému zařízení.

## Poznámka k současnému stavu

Do dokončení etap 1–3 zůstává `Program.cs` spuštěný jako root; tento dluh je veden
v `docs/AUDIT_2026-12-15_CS.md` (AUD-P0-08) a v `IMPLEMENTATION_PLAN.md`. Již opravené
části: `SUDO_USER` se neinterpoluje do shellu (čte se `/etc/passwd` v procesu) a zálohy
neobsahují SMTP heslo ani databázové connection stringy.
