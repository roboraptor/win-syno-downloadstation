namespace SynoDownloadStation.Services;

public static class SynologyErrorMapper
{
    public static string GetMessage(int errorCode, string context)
    {
        string? contextMessage = context switch
        {
            "Auth" => errorCode switch
            {
                400 => "Neplatné uživatelské jméno nebo heslo.",
                401 => "Uživatelský účet je na Synology zakázán.",
                402 => "Přístup byl odepřen.",
                403 => "Účet vyžaduje dvoufázové ověření (2FA/OTP), které tato verze aplikace nepodporuje.",
                404 => "Neplatný ověřovací kód (2FA/OTP).",
                406 => "Synology vyžaduje dvoufázové ověření (2FA/OTP) pro tento účet.",
                407 => "IP adresa byla na Synology zablokována kvůli opakovaným chybným přihlášením.",
                _ => null
            },
            "Task" => errorCode switch
            {
                400 => "Chyba při nahrávání souboru na Synology.",
                401 => "Dosažen maximální počet stahovacích úloh v Download Station.",
                402 => "Cílová složka neexistuje nebo k ní uživatel nemá oprávnění.",
                403 => "Cílová složka neexistuje nebo k ní uživatel nemá oprávnění.",
                406 => "V Download Station není nastavena výchozí cílová složka. Nastavte ji v DSM (Download Station → Nastavení → Umístění) nebo ji vyplňte v nastavení aplikace.",
                407 => "Neplatný soubor nebo odkaz ke stažení.",
                408 => "Požadovaný soubor neexistuje.",
                _ => null
            },
            "FileStation" => errorCode switch
            {
                105 => "Přihlášený účet nemá oprávnění k aplikaci File Station (povolte jej v DSM → Ovládací panel → Oprávnění aplikací), případně zadejte cestu ručně.",
                400 => "Neplatný parametr složky ve File Station.",
                401 => "Neznámá chyba File Station při načítání složek.",
                408 => "Zadaná složka na Synology neexistuje.",
                _ => null
            },
            _ => null
        };

        if (contextMessage is not null)
        {
            return contextMessage;
        }

        return errorCode switch
        {
            100 => "Neznámá chyba na straně Synology.",
            101 => "Neplatný parametr požadavku.",
            102 => "Požadované API neexistuje — ověřte, že je v DSM nainstalovaná a spuštěná aplikace Download Station.",
            103 => "Požadovaná metoda API neexistuje.",
            104 => "Nepodporovaná verze API na Synology.",
            105 => "Přihlášený účet nemá oprávnění k aplikaci Download Station (povolte jej v DSM → Ovládací panel → Oprávnění aplikací).",
            106 => "Relace na Synology vypršela.",
            107 => "Relace byla přerušena jiným přihlášením.",
            108 => "Nahrání souboru na Synology selhalo (chyba 108).",
            109 => "Síťové připojení je nestabilní nebo je Synology zaneprázdněno.",
            119 => "Relace na Synology není platná (SID nenalezeno).",
            _ => $"Synology vrátilo chybu (kód {errorCode}, kontext {context})."
        };
    }
}
