# Global Stock Manager F6 — GK2

**0.1.1 alpha – optymalizacja zapasów.** BepInEx 5 / HarmonyX, Graveyard Keeper 2, Windows. Panel w grze: **F6**.

## Co się zmieniło

- Zapas jest liczony wyłącznie w skrzyniach (definicje gry z interakcją Chest), przez istniejący indeks świata GetWgoDataList. Nie przeglądamy wszystkich obiektów scen.
- Liczone są tylko produkty z ustawionym limitem oraz warianty jakości objęte wspólnym limitem. Pozostałe produkty pozostają w wyszukiwarce, bez liczników zapasu.
- Każda skrzynia ma własną pamięć podręczną. Zdarzenia Inventory.NotifyItemsAdded / NotifyItemsRemoved oznaczają tylko zmienione skrzynie z limitowanym produktem. Zapas jest aktualizowany przed kolejną kontrolą limitu lub odświeżeniem panelu.
- Indeks skrzyń odświeżamy co 5 sekund, a ich zawartość co 3 sekundy jako zabezpieczenie przed zmianami bez zdarzenia. Nie wykonujemy pełnego skanowania świata po każdej partii.
- Nie liczymy ekwipunku gracza, bagażu zombie, przedmiotów na ziemi, stanowisk produkcyjnych ani zawartości toreb wewnątrz skrzyń. Nie rozpoznajemy osobnej flagi własności skrzyni: uwzględniamy skrzynie typu Chest dostępne w indeksie zapisanego świata.
- Produkcja bez limitu nie uruchamia liczenia zapasu ani przedwczesnego losowania wyrobu.

Ustaw np. 50 dla marchewki (carrot). Limit oznacza maksymalny zapas **w skrzyniach**, a nie sumę wytworzoną od początku gry. Gdy towar jest jeszcze niesiony przez zombie, może wystąpić przejściowa nadwyżka po dostarczeniu. Modyfikacja nie usuwa nadwyżek i nie blokuje produkcji ręcznej. -1 usuwa limit, 0 zatrzymuje produkcję.

## Aktualizacja i instalacja

Użyj [GK2 Mod Manager](https://github.com/sliferek2-cmyk/gk2_GK2-Mod-Manager). Zamknij grę i GOG Galaxy. Zachowaj kopię zapisów. Jeśli masz 0.1.0, przenieś folder BepInEx/plugins/GK2.GlobalStockManager poza BepInEx (np. do mody/_kopie_pluginow/GK2.GlobalStockManager-0.1.0), a następnie zainstaluj 0.1.1 z aktualnego menedżera. Nie usuwaj konfiguracji w BepInEx/config, w tym pliku pl.gk2.globalstockmanager.limits.tsv: zachowuje limity. Nie zostawiaj obu DLL w BepInEx.

Można też rozpakować repozytorium do folderu mody i uruchomić Zbuduj-i-zainstaluj.cmd. Lokalna kompilacja, bez pobierania zależności i bez podmiany DLL gry. Wymaga BepInEx 5/HarmonyX. SHA-256 gry: 7f8170ceee77ca3750aae1532a989f696742ecccb16491090dffb3f52099dfa4 (1.013.6, GK2 Fixes).

## Status testów

Sygnatury nowych API potwierdzone w dostarczonym Assembly-CSharp.dll. Kod nie został skompilowany ani uruchomiony w Unity w środowisku roboczym. Wersja alpha: należy sprawdzić FPS i zachowanie limitów na kopii zapisu. Diagnostyka: Install.log oraz BepInEx/LogOutput.log. Wyłącz mod przez General.Enabled=false lub usuń folder pluginu przy zamkniętej grze.
