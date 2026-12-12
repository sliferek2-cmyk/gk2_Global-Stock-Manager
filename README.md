# Global Stock Manager F6 — GK2

Wersja **0.1.0 alpha**. Mod BepInEx 5 / HarmonyX do Graveyard Keeper 2. Panel w grze: **F6** (zmiana skrótu w konfiguracji). Wyszukiwanie produktów, globalne limity, grupy jakości, automatyczne wstrzymywanie i wznawianie produkcji zombie. Nie usuwa nadwyżek i nie nakłada limitów na ręczne wytwarzanie. Zakres: świat gry, magazyny, ekwipunek i transport w zakresie rozpoznanym przez skaner. Tryb jednoosobowy.

## Instalacja

Zalecane: [GK2 Mod Manager](https://github.com/sliferek2-cmyk/gk2_GK2-Mod-Manager). Można także rozpakować repozytorium do `mody` w katalogu gry i uruchomić `Zbuduj-i-zainstaluj.cmd` (Windows). Zamknij grę, wykonaj kopię zapisów i zainstaluj wcześniej BepInEx 5/HarmonyX. Kompilacja lokalna z bibliotek gry, bez pobierania zależności i bez podmiany DLL gry. Docelowy plik: `BepInEx/plugins/GK2.GlobalStockManager/GK2.GlobalStockManager.dll`.

W grze wciśnij F6, znajdź produkt, wprowadź limit i zatwierdź: -1 = bez limitu, 0 = blokada, np. 300 = maksymalny zapas 300 sztuk. Dla dyni użyj grupy jakości. Limity są wspólne dla zapisów. Zmiana limitu nie usuwa zapasów. Produkcja może się zatrzymać przed limitem, jeśli kolejna partia się nie mieści.

## Zgodność i status

SHA-256 analizowanej biblioteki: `7f8170ceee77ca3750aae1532a989f696742ecccb16491090dffb3f52099dfa4` (katalog GK2 Mod Manager: 1.013.6.4038afd58a, GK2 Fixes). Instalator odmawia instalacji na nieznanej wersji. Potwierdzono statycznie sygnatury w bibliotece; **nie przeprowadzono kompilacji C# ani testu w grze**. To wersja testowa, a nietypowe stanowiska, dokładność globalnego skanowania i współpraca z innymi modami wymagają weryfikacji. W razie problemu prześlij `Install.log` i `BepInEx/LogOutput.log`. Wyłącz mod przez `General.Enabled=false` w konfiguracji lub usuń folder pluginu przy zamkniętej grze. Nie udostępniamy bibliotek gry.
