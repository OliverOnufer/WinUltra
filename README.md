# Ostrov

Sklenený Dynamic Island pre Windows 11. Hore na obrazovke je tenká svietiaca čiara. Keď na ňu prejdeš myšou, rozbalí sa na ostrovček s hudbou, rýchlym ovládaním, výkonom systému, históriou schránky, policou na súbory a časovačom.

Postavené na projekte [WinUltra](https://github.com/Gxmi2006/WinUltra) od Gamindu Sasmithu (licencia MIT). Ostrov je jeho slovenská verzia s vlastným názvom.

## Spustenie

Zostav ho (stačí Windows 11 a Windows SDK `10.0.26100.0`):

```powershell
.\Build.cmd
```

Vznikne jeden súbor `Ostrov.exe`. Animácie sa samy prispôsobia obnovovacej frekvencii monitora (60, 120, 144 Hz…), aj keď ostrovček presunieš na iný monitor.

Keď už Ostrov beží a chceš zostaviť skúšobnú kópiu inam, nastav najprv `OUT`:

```powershell
$env:OUT = "C:\Temp\OstrovTest.exe"; .\Build.cmd
```

## Ovládanie

| Čo | Ako |
| --- | --- |
| Otvoriť ostrovček | prejdi myšou na čiaru alebo stlač `Ctrl+Alt+Space` |
| Skryť alebo vrátiť ostrovček | `Ctrl+Alt+H` (alebo ikona na paneli úloh → Skryť ostrovček) |
| Prepnúť kartu | podrž myš na karte |
| História schránky | `Win+Shift+V` (ak je obsadená, tak `Ctrl+Alt+Shift+V`). Hneď môžeš písať a hľadať, Enter skopíruje prvú zhodu |
| Nastavenia, ukončenie | pravý klik na ikonu na paneli úloh |

Obe skratky si zmeníš v Nastaveniach → Skratky a monitor. Skrytý ostrovček ostane skrytý aj po reštarte.

Karty: **Hudba**, **Ovládanie**, **Systém**, **Schránka**, **Polica**, **Časovač**, **Claude**, **Dnes**.

## Schránka a polica

- **Hľadanie**: klikni do políčka Hľadať… a píš. Ostrovček si klávesnicu požičia len na ten čas, potom ju vráti oknu, v ktorom si bol.
- **Heslá a kľúče**: kópia, ktorá vyzerá ako heslo alebo API kľúč (`sk-…`, `ghp_…`, súkromný kľúč, náhodný reťazec), sa ukáže skrytá a po minúte z histórie zmizne. Pripnutím ju zachováš. Vypneš to v Nastaveniach → Všeobecné.
- **Polica**: pri súbore máš okrem cesty, zipu a zmenšenej kópie aj **Kopírovať súbor** (Ctrl+V ho vloží do Prieskumníka alebo četu), **Zdieľať** (okno Windows: Nearby Share, Outlook, Teams…) a **Otvoriť v…**.

## Google Kalendár a Úlohy

Karta **Dnes** ukáže dnešné a zajtrajšie udalosti zo všetkých kalendárov, ktoré máš v Google Kalendári zapnuté, a nedokončené úlohy z Google Tasks (najprv tie, čo meškajú alebo sú na dnes). Klik na udalosť ju otvorí v prehliadači, krúžok pred úlohou ju odškrtne. Pred udalosťou vyskočí pripomienka (predvolene 10 minút vopred a pri začiatku). Obnovuje sa každých 5 minút, počas hry nie.

Ostrov nemá vlastný Google účet, prihlasuješ sa svojím vlastným prístupom. Raz na začiatok (zadarmo, asi 5 minút):

1. V [Google Cloud Console](https://console.cloud.google.com/) vytvor projekt, napríklad „Ostrov“.
2. **APIs & Services → Library**: zapni **Google Calendar API** a **Google Tasks API**.
3. **Google Auth Platform → Branding**: vyplň App name, User support email a úplne dole Developer contact information (logo a odkazy nechaj prázdne). **Audience**: External a v **Test users** pridaj svoj Gmail. Aplikácia ostane v stave **Testing**. Na **Publish app** by Google chcel vlastnú webstránku a zásady ochrany súkromia. V stave Testing ťa Google asi raz za 7 dní odhlási: karta Dnes to oznámi a stačí znova kliknúť Prihlásiť sa cez Google. Hláška „Google túto aplikáciu neoveril“ pri prihlásení je pri vlastnom projekte v poriadku (Rozšírené → Pokračovať).
4. **Clients → Create client → Desktop app**. Client ID a Client secret vlož do Nastavenia → Google a klikni **Prihlásiť sa cez Google**.

Prístupy: čítanie kalendárov, čítanie a odškrtávanie úloh, tvoj e-mail (aby bolo vidno, kto je prihlásený). Client secret a prihlasovací token sú v `google.dat`, zašifrované cez Windows (DPAPI) len pre tvoj účet vo Windows. **Odhlásiť** token zmaže aj u Googlu.

## Hry

Kým máš vpredu hru, ostrovček zmizne a nevyskočí nič. Funguje to aj pre hry v okne. Hru spozná podľa priečinka, odkiaľ sa spustila (Steam, Epic, Xbox, Riot, EA, Ubisoft, GOG, Rockstar). Ďalšie hry pridáš v Nastaveniach → Hry. Počas hry sa nespúšťa ani zisťovanie limitov Clauda. Koniec časovača počas hry len zazvoní.

## Monitor

Nastavenia → Skratky a monitor, alebo ikona na paneli úloh → Monitor:

- **Na hlavnom monitore** (predvolené)
- **Ide za myšou**: ostrovček sa presunie na monitor, kde je kurzor
- **Na tomto monitore**: vyberieš konkrétny monitor

## Pomodoro

Tlačidlo **Focus** v Časovači spustí cyklus: focus → krátka pauza → focus → … a po každých štyroch blokoch dlhá pauza. Počas focusu nevyskakujú upozornenia. Karta ukazuje, koľko blokov si dnes odrobil, a pod stopkami graf za posledných 7 dní (`pomodoro.json`, drží 60 dní). Bežiaci časovač aj Pomodoro pokračujú aj po reštarte Ostrova alebo počítača. Ak časovač skončil, kým Ostrov nebežal, povie ti to. Dĺžky, automatické striedanie a rýchle tlačidlá nastavíš v Nastaveniach → Časovač.

## Claude

Karta **Claude** ukazuje dve veci:

- **Claude Code**: každá session s názvom projektu (git priečinok, napr. `Ostrov › src`) a ako dlho pracuje alebo čaká. Keď Claude čaká, vyskočí upozornenie a pilulka zostane oranžová, kým nezareaguješ. **Klik na session prepne do jej okna** (terminál, VS Code alebo appka Claude).
- **Limity plánu**: 5-hodinový a týždenný limit. Ostrov ich zisťuje tvojím skriptom `~/.claude/bin/claude-limits.py`, najviac raz za 5 minút (tlačidlo **Obnoviť** načíta hneď). Pri 80 % a 95 % vyskočí upozornenie aj s časom resetu. Keď prihlásenie vyprší, tlačidlo **Obnoviť prihlásenie** otvorí Claude Code v termináli, ten ho obnoví. Keď Anthropic dočasne obmedzí dopyty, Ostrov počká, koľko server povie.
- **Povolenia z ostrovčeka** (voliteľné, vypnuté): keď Claude chce spustiť príkaz a ty nie si v jeho okne, ostrovček ukáže príkaz a tlačidlá **Povoliť**, **Zamietnuť** a **Terminál**. Bez kliknutia sa po nastavenom čase (predvolene 45 s) spýta terminál ako obvykle. Zapneš to v Nastaveniach → Claude.

Na sledovanie Claude Code treba do `~/.claude/settings.json` pridať hooky. Najjednoduchšie: Nastavenia → Claude → **Kopírovať hooky do schránky** a vlož ich namiesto `"hooks"` v tom súbore. Tento blok obsahuje aj tvoj tajný kľúč pre povolenia z ostrovčeka (len hook `PermissionRequest` ho posiela a má timeout 120 s). Bez povolení stačí tento základ: Každá udalosť sa pošle na adresu dostupnú len v tomto počítači. Keď Ostrov nebeží, Claude Code pokračuje normálne.

```json
"hooks": {
  "SessionStart":      [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:47821/claude", "headers": { "X-Ostrov": "1" }, "timeout": 2 }] }],
  "UserPromptSubmit":  [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:47821/claude", "headers": { "X-Ostrov": "1" }, "timeout": 2 }] }],
  "PreToolUse":        [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:47821/claude", "headers": { "X-Ostrov": "1" }, "timeout": 2 }] }],
  "PermissionRequest": [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:47821/claude", "headers": { "X-Ostrov": "1" }, "timeout": 2 }] }],
  "Notification":      [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:47821/claude", "headers": { "X-Ostrov": "1" }, "timeout": 2 }] }],
  "Stop":              [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:47821/claude", "headers": { "X-Ostrov": "1" }, "timeout": 2 }] }],
  "StopFailure":       [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:47821/claude", "headers": { "X-Ostrov": "1" }, "timeout": 2 }] }],
  "SessionEnd":        [{ "hooks": [{ "type": "http", "url": "http://127.0.0.1:47821/claude", "headers": { "X-Ostrov": "1" }, "timeout": 2 }] }]
}
```

## Súkromie

Ostrov sám sa na internet nepripája a nepýta administrátorské práva. Výnimky sú dve a obe si zapínaš sám: prihlásenie do Google (karta Dnes, len na adresy Google) a voliteľná kontrola nových verzií (Nastavenia → Všeobecné, predvolene vypnutá): raz denne sa opýta GitHubu na najnovšie vydanie, tag alebo commit projektu a nič iné neposiela. Nastavenia (`settings.json`), pripnuté položky schránky, polica, Pomodoro (`pomodoro.json`), bežiaci časovač (`timer.json`) a chyby (`error.log`) sú v `%LOCALAPPDATA%\Ostrov`. Starý `settings.txt` sa pri prvom spustení prevedie a premenuje na `settings.txt.old`.

- Kým je zapnuté sledovanie Claude Code, Ostrov počúva na `127.0.0.1:47821`. Táto adresa je dostupná len v tomto počítači. Prijíma len požiadavky s hlavičkou `X-Ostrov`, takže mu webová stránka nič podstrčiť nevie. Odpoveď „povoliť“ alebo „zamietnuť“ dá len hooku, ktorý pošle aj tajný kľúč z `settings.json`, a len po tvojom kliknutí.
- Limity Clauda zisťuje tvoj skript `claude-limits.py`, nie Ostrov. Ostrov s tvojím prihlásením do Clauda nič nerobí.

## Súbory

```text
src/
  Ostrov.cs           štart, ikona na paneli úloh, nastavenia (settings.json)
  Setup.cs            okno nastavení a odkazy
  Island.cs           okno ostrovčeka, stavy a animácie, pilulka
  Popups.cs           pop-upy a upozornenia z Windows
  Tabs.cs             karty Hudba, Ovládanie, Systém
  Clipboard.cs        karta Schránka
  Shelf.cs            karta Polica
  Timer.cs            karta Časovač
  Claude.cs           karta Claude, hooky, povolenia, limity
  Extras.cs           skrývanie, hry, monitor, Pomodoro a jeho štatistika, obnova časovača
  ClipboardExtras.cs  hľadanie v schránke, heslá a kľúče, akcie police (kopírovať, zdieľať, otvoriť v)
  Updates.cs          voliteľná kontrola nových verzií
  Google.cs           prihlásenie do Google (OAuth s PKCE, google.dat cez DPAPI)
  Today.cs            karta Dnes: Google Kalendár, Google Tasks, pripomienky
  Devices.cs          kamera, mikrofón, hlasitosť, jas, nočné svetlo, CPU a GPU
  Native.cs           volania Windows a rozmazané pozadie
  UIParts.cs          ukladanie dát, error.log a malé prvky rozhrania
  SelfTest.cs         Ostrov.exe --selftest
Build.cmd     zostaví Ostrov.exe
MakeIcon.ps1  nakreslí Ostrov.ico
LICENSE       licencia MIT (pôvodný autor)
```
