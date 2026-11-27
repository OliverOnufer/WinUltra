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
| Prepnúť kartu | podrž myš na karte |
| História schránky | `Win+Shift+V` (ak je obsadená, tak `Ctrl+Alt+Shift+V`) |
| Nastavenia, ukončenie | pravý klik na ikonu na paneli úloh |

Karty: **Hudba**, **Ovládanie**, **Systém**, **Schránka**, **Polica**, **Časovač**.

Pri hre alebo videu na celú obrazovku sa ostrovček sám skryje.

## Súkromie

Žiadna sieť, žiadne administrátorské práva. Nastavenia, pripnuté položky schránky a polica sú v `%LOCALAPPDATA%\Ostrov`.

## Súbory

```text
src/
  Ostrov.cs   štart, ikona na paneli úloh, nastavenia
  Island.cs   ostrovček, karty, upozornenia, schránka, polica, časovače
  Setup.cs    okno nastavení a odkazy
Build.cmd     zostaví všetky tri .exe
MakeIcon.ps1  nakreslí Ostrov.ico
LICENSE       licencia MIT (pôvodný autor)
```
