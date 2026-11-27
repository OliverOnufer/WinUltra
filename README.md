# Ostrov

Sklenený Dynamic Island pre Windows 11. Hore na obrazovke je tenká svietiaca čiara. Keď na ňu prejdeš myšou, rozbalí sa na ostrovček s hudbou, rýchlym ovládaním, výkonom systému, históriou schránky, policou na súbory a časovačom.

Postavené na projekte [WinUltra](https://github.com/Gxmi2006/WinUltra) od Gamindu Sasmithu (licencia MIT). Ostrov je jeho slovenská verzia s vlastným názvom.

## Spustenie

Zostav ho (stačí Windows 11 a Windows SDK `10.0.26100.0`):

```powershell
.\Build.cmd
```

Vzniknú tri súbory. Funkcie majú rovnaké, rozdiel je len v plynulosti animácií:

| Súbor | Animácie | Pre koho |
| --- | --- | --- |
| `Ostrov.exe` | 120 snímok/s | bežný počítač |
| `Ostrov-HighFPS.exe` | 144 snímok/s | displej so 144 Hz a viac |
| `Ostrov-LowFPS.exe` | 60 snímok/s | displej so 60 Hz alebo slabší počítač |

Spúšťaj vždy len jeden z nich.

## Ovládanie

| Čo | Ako |
| --- | --- |
| Otvoriť ostrovček | prejdi myšou na čiaru alebo stlač `Ctrl+Alt+Space` |
| Skryť alebo vrátiť ostrovček | `Ctrl+Alt+H` (alebo ikona na paneli úloh → Skryť ostrovček) |
| Prepnúť kartu | podrž myš na karte |
| História schránky | `Win+Shift+V` (ak je obsadená, tak `Ctrl+Alt+Shift+V`) |
| Nastavenia, ukončenie | pravý klik na ikonu na paneli úloh |

Obe skratky si zmeníš v Nastaveniach → Skratky a monitor. Skrytý ostrovček ostane skrytý aj po reštarte.

Karty: **Hudba**, **Ovládanie**, **Systém**, **Schránka**, **Polica**, **Časovač**, **Claude**.

## Hry

Kým máš vpredu hru, ostrovček zmizne a nevyskočí nič. Funguje to aj pre hry v okne. Hru spozná podľa priečinka, odkiaľ sa spustila (Steam, Epic, Xbox, Riot, EA, Ubisoft, GOG, Rockstar). Ďalšie hry pridáš v Nastaveniach → Hry. Počas hry sa nespúšťa ani zisťovanie limitov Clauda. Koniec časovača počas hry len zazvoní.

## Monitor

Nastavenia → Skratky a monitor, alebo ikona na paneli úloh → Monitor:

- **Na hlavnom monitore** (predvolené)
- **Ide za myšou**: ostrovček sa presunie na monitor, kde je kurzor
- **Na tomto monitore**: vyberieš konkrétny monitor

## Pomodoro

Tlačidlo **Focus** v Časovači spustí cyklus: focus → krátka pauza → focus → … a po každých štyroch blokoch dlhá pauza. Počas focusu nevyskakujú upozornenia. Karta ukazuje, koľko blokov si dnes odrobil. Dĺžky, automatické striedanie a rýchle tlačidlá nastavíš v Nastaveniach → Časovač.

## Claude

Karta **Claude** ukazuje dve veci:

- **Claude Code**: či každá session pracuje, čaká na tvoje povolenie alebo je hotová. Keď Claude čaká, vyskočí upozornenie a pilulka zostane oranžová, kým nezareaguješ.
- **Limity plánu**: 5-hodinový a týždenný limit. Ostrov ich zisťuje tvojím skriptom `~/.claude/bin/claude-limits.py`, najviac raz za 5 minút.

Na sledovanie Claude Code treba do `~/.claude/settings.json` pridať hooky. Každá udalosť sa pošle na adresu dostupnú len v tomto počítači. Keď Ostrov nebeží, Claude Code pokračuje normálne.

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

Ostrov sám sa na internet nepripája a nepýta administrátorské práva. Nastavenia, pripnuté položky schránky, polica a počítadlo Pomodora sú v `%LOCALAPPDATA%\Ostrov`.

- Kým je zapnuté sledovanie Claude Code, Ostrov počúva na `127.0.0.1:47821`. Táto adresa je dostupná len v tomto počítači. Prijíma len požiadavky s hlavičkou `X-Ostrov`, takže mu webová stránka nič podstrčiť nevie.
- Limity Clauda zisťuje tvoj skript `claude-limits.py`, nie Ostrov. Ostrov s tvojím prihlásením do Clauda nič nerobí.

## Súbory

```text
src/
  Ostrov.cs   štart, ikona na paneli úloh, nastavenia
  Extras.cs   skrývanie, hry, monitor, Pomodoro, karta Claude
  Island.cs   ostrovček, karty, upozornenia, schránka, polica, časovače
  Setup.cs    okno nastavení a odkazy
Build.cmd     zostaví všetky tri .exe
MakeIcon.ps1  nakreslí Ostrov.ico
LICENSE       licencia MIT (pôvodný autor)
```
