# Synology Download Station Client (Windows)

Minimalistická nativní Windows aplikace (C# / .NET 7 WPF) pro rychlé spouštění stahování na Synology NAS (Download Station) přes odkaz (`magnet:`, `http://`, `https://`, `ftp://`) nebo soubor `.torrent`.

<img width="507" height="871" alt="image" src="https://github.com/user-attachments/assets/5cebc340-d1d1-4e69-8991-3144420e47ed" />

## Funkce
- Běží po spuštění tiše v **oznamovací oblasti (System Tray)** se stavovou ikonou ve stylu Synology Download Station: oranžová šipka v pozadí je vždy statická, přední šipka ukazuje stav (**zelená** = vše dokončeno, **červená** = nepřipojeno / nelze se připojit, **modrá animovaná shora dolů** = probíhá stahování).
- Tooltip na ikoně v Tray zobrazuje u aktivních stahování další řádky se zkráceným názvem (max 20 znaků), procenty, počtem seedů (`S:<počet>`) a ETA (nativní Win32 limit 127 znaků).
- V nastavení lze zapnout volbu **Zobrazit aktuálně stahované v okně**, která nad pole pro odkaz přidá posouvatelný seznam všech aktivních stahování bez omezení počtu.
- Jediná běžící instance — při opětovném spuštění se jen otevře stávající okno (případný `.torrent`/odkaz z parametru se předvyplní).
- Levý klik na ikonu v Tray otevře okno; pravý klik nabízí **Otevřít**, **Nastavení** a **Ukončit**.
- Tlačítko zavření (`X`), klávesa `Esc` i minimalizace skryjí okno zpět do Tray (úplné ukončení přes menu **Ukončit** v Tray).
- Podpora moderního DSM 7 (`SYNO.DownloadStation2.Task` + `X-SYNO-TOKEN`) i staršího API (`SYNO.DownloadStation.Task`).
- Rychlé vložení odkazu (tlačítko **Vložit**, `Enter` pro odeslání).
- Výběr nebo **drag & drop** souboru `.torrent` kamkoliv do okna.
- **Oblíbené cílové složky (Favorites)** v nastavení (ručně nebo procházením složek přímo na NAS přes File Station) a rychlý výběr při stahování včetně automatické historie až **2** posledních vlastních cest.
- Bezpečné uložení hesla přes Windows DPAPI (`%AppData%\SynoDownloadStation\settings.json`).
- Podpora lokálních adres i self-signed HTTPS certifikátů.
- Hlavní projekt nemá žádné externí NuGet závislosti.

## Požadavky
- Windows 10/11
- .NET 7 SDK (pro sestavení) nebo .NET 7 Desktop Runtime (pro spuštění framework-dependent `.exe`)

## Nastavení Synology DSM
1. V **Centru balíčků** ověřte, že je nainstalovaná a spuštěná **Download Station**.
2. V **Ovládací panel → Oprávnění aplikací** (nebo u konkrétního uživatele) povolte přístup k **Download Station**.
3. V **Download Station → Nastavení → Umístění** nastavte výchozí cílovou složku (nebo ji vyplňte přímo v nastavení této aplikace).
4. Účet nesmí mít vynucené 2FA/OTP ověření (tato jednoduchá verze 2FA nepodporuje).

## Sestavení, testy a publikace

```powershell
# Sestavení celého řešení
dotnet build SynoDownloadStation.sln

# Spuštění jednotkových testů
dotnet test SynoDownloadStation.sln

# Publikace jako jeden spustitelný soubor (.exe)
dotnet publish src/SynoDownloadStation/SynoDownloadStation.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

Výsledný soubor najdete v `publish\SynoDownloadStation.exe`.
