# Global Stock Manager F6 — GK2

**0.1.7 alpha — bezpieczny zbiór lnu i izolacja rolnictwa.** F6 rozpoznaje natywne pola `garden_linum_ready` i `garden_flax_ready`. Dla lnu sprawdza zapas głównego produktu przed przyjęciem zlecenia, nie blokuje go z powodu prognozowanych produktów ubocznych i nie przerywa już rozpoczętego zbioru przy każdym uderzeniu łopatą. Przy 1000/1000 lub STOP nie przyjmuje nowych zleceń; rozpoczęte partie mogą przekroczyć limit lnu (także kilka partii w toku) i limit nasion. Pozostałe limity i plony zachowują poprzednią politykę. W konfiguracji `[Agriculture] SafeFlaxHarvest = false` przywraca ścisły tryb dla lnu. Przycisk **Rolnictwo: LIMITY / GRA** w F6 pozwala wyłączyć wszystkie ograniczenia F6 dotyczące pracy ogrodnika bez usuwania zapisanych limitów i bez wyłączania reakcji na limity rzemieślników oraz rybaków. Domyślne `GardenLimits = true`. Log `F6 FlaxTest` wskazuje rzeczywiste przyjęcie przez F6 lub przepuszczenie natywnego uderzenia; nie oznacza potwierdzenia dostawy. Jeżeli nie ma takiego wpisu lub zbiór nie rusza w trybie GRA, trzeba zweryfikować natywne zlecenie i lokalne miejsce.

**0.1.6 alpha — diagnostyka blokad zbioru.** W konfiguracji BepInEx `pl.gk2.globalstockmanager.cfg` ustaw `[Diagnostics] HarvestBlocks = true`. W `LogOutput.log` wpis `F6 HarvestBlock` pokazuje rzeczywisty identyfikator pola, etap (zlecenie/zbiór), blokujący produkt lub grupę jakości, aktualny stan, sprawdzaną porcję i limit. Raport nie skanuje dodatkowo skrzyń, nie zmienia decyzji i jest ograniczony do jednego wpisu co 15 sekund na przyczynę. Domyślnie wyłączony. Jeśli np. stan lnu to 96/100, a maksymalny plon to 5, F6 prawidłowo odmówi 96+5>100. Także nasiona lub inny produkt uboczny mogą mieć własny osiągnięty limit, mimo że len go nie osiągnął. To przykład, nie pomiar plonu konkretnego pola. Jeśli F6 nie odmawia, sprawdź narzędzie, mistrzostwo, gotowe zlecenie, lokalne miejsce w magazynie i stan ogrodnika.


**0.1.5 alpha – sortowanie zapasów, rzeczywisty stan skrzyń i regulowany rozmiar F6.** BepInEx 5 / HarmonyX, Graveyard Keeper 2, Windows. Panel w grze: **F6**.

## Co się zmieniło

- Zapas jest liczony wyłącznie w skrzyniach (definicje gry z interakcją Chest), przez istniejący indeks świata GetWgoDataList. Nie przeglądamy wszystkich obiektów scen.
- Mechanizm kontroli produkcji liczy tylko produkty z ustawionym limitem oraz warianty jakości objęte wspólnym limitem. Od 0.1.4 otwarty panel F6 ma osobny licznik wszystkich rzeczy ze skrzyń.
- Każda skrzynia ma własną pamięć podręczną. Zdarzenia Inventory.NotifyItemsAdded / NotifyItemsRemoved oznaczają tylko zmienione skrzynie z limitowanym produktem. Zapas jest aktualizowany przed kolejną kontrolą limitu lub odświeżeniem panelu.
- Indeks skrzyń odświeżamy co 5 sekund, a ich zawartość co 3 sekundy jako zabezpieczenie przed zmianami bez zdarzenia. Nie wykonujemy pełnego skanowania świata po każdej partii.
- Nie liczymy ekwipunku gracza, bagażu zombie, przedmiotów na ziemi, stanowisk produkcyjnych ani zawartości toreb wewnątrz skrzyń. Nie rozpoznajemy osobnej flagi własności skrzyni: uwzględniamy skrzynie typu Chest dostępne w indeksie zapisanego świata.
- Produkcja bez limitu nie uruchamia liczenia zapasu ani przedwczesnego losowania wyrobu.

Ustaw np. 50 dla marchewki (carrot). Limit oznacza maksymalny zapas **w skrzyniach**, a nie sumę wytworzoną od początku gry. Gdy towar jest jeszcze niesiony przez zombie, może wystąpić przejściowa nadwyżka po dostarczeniu. Modyfikacja nie usuwa nadwyżek i nie blokuje produkcji ręcznej. -1 usuwa limit, 0 zatrzymuje produkcję.

## Aktualizacja i instalacja

Użyj [GK2 Mod Manager](https://github.com/sliferek2-cmyk/gk2_GK2-Mod-Manager). Zamknij grę i GOG Galaxy. Zachowaj kopię zapisów. Jeśli masz wersję 0.1.0–0.1.4, użyj przycisku Aktualizuj wybrany mod w aktualnym menedżerze; automatycznie zarchiwizuje stary DLL poza BepInEx. Nie usuwaj konfiguracji w BepInEx/config, w tym pliku pl.gk2.globalstockmanager.limits.tsv: zachowuje limity. Nie zostawiaj obu DLL w BepInEx.

Można też rozpakować repozytorium do folderu mody i uruchomić Zbuduj-i-zainstaluj.cmd. Lokalna kompilacja, bez pobierania zależności i bez podmiany DLL gry. Wymaga BepInEx 5/HarmonyX. SHA-256 gry: 7f8170ceee77ca3750aae1532a989f696742ecccb16491090dffb3f52099dfa4 (1.013.6, GK2 Fixes).

## Status testów

Sygnatury nowych API potwierdzone w dostarczonym Assembly-CSharp.dll. Kod nie został skompilowany ani uruchomiony w Unity w środowisku roboczym. Wersja alpha: należy sprawdzić FPS i zachowanie limitów na kopii zapisu. Diagnostyka: Install.log oraz BepInEx/LogOutput.log. Wyłącz mod przez General.Enabled=false lub usuń folder pluginu przy zamkniętej grze.

## Interfejs F6 (0.1.3)

Po lewej wyszukiwarka, filtry i lista produktów (ustawione limity na początku); po prawej szczegóły wybranej pozycji: zapas w skrzyniach, limit, pasek zapełnienia oraz edycja. Szybkie wartości 50, 100, 300, 500, 1000 i STOP (0) wpisują liczbę do pola; zatwierdź przyciskiem Zapisz limit. Usuń limit tej pozycji usuwa tylko jej własny limit; wspólny limit jakości może nadal obowiązywać. Filtr Tylko w zapasie korzysta teraz z pełnego tymczasowego zapasu skrzyń, niezależnie od limitów. Lista jest buforowana i przeliczana po zmianie filtrów (przy filtrze zapasu okresowo co sekundę). Panel skaluje się do rozmiaru ekranu. Nie dodano skanowania świata ani żadnych nowych hooków gry. Kod produkcji i cache 0.1.1 pozostał niezmieniony. Zastosowano numer 0.1.3, aby odróżnić wydanie od wcześniejszej nieoficjalnej paczki 0.1.2 opartej na 0.1.0. Nie instaluj tamtej paczki. Nowy panel wymaga kompilacji i testu Unity na Windows.

## F6 0.1.4 – wszystkie posiadane produkty i rozmiar okna

- **Wszystkie** pokazuje tylko dodatni zapas w indeksowanych skrzyniach, również bez limitu. Grupy jakości można rozwinąć przełącznikiem Osobne jakości. **Z limitem** pokazuje zapisane limity, także przy zerowym zapasie. **Katalog** pozwala ustawić limit dla jeszcze nieposiadanej rzeczy.
- Podczas otwartego F6 oddzielny tymczasowy licznik UI sumuje wszystkie bezpośrednie stosy w skrzyniach, co 3 sekundy lub po Odśwież. Nie liczy zawartości zagnieżdżonych toreb, ładunku zombie, ekwipunku gracza ani przedmiotów na ziemi. Po zamknięciu F6 licznik jest zwalniany; mechanizm produkcji dalej liczy tylko limitowane ID. Indeks skrzyń jest wspólny, nie dodano pełnego skanowania świata ani hooków gry. Rozpoznawanie skrzyń według typu Chest pozostaje bez zmian (brak osobnej flagi własności).
- Przeciągnij prawy dolny róg, użyj − / + albo Reset. Rozmiar okna i czcionek zmienia się proporcjonalnie, w granicach ekranu. Preferowany rozmiar jest zapisany jako Panel.WindowScale w istniejącej konfiguracji BepInEx. Nie trzeba zmieniać ustawień ręcznie.
- Aktualizacja starszej wersji przez aktualnego GK2 Mod Managera archiwizuje stary DLL poza BepInEx i pozostawia konfigurację. Kod kontroli produkcji i hooki 0.1.3 pozostają bez zmian, z wyjątkiem zachowania indeksu skrzyń podczas otwartego panelu bez aktywnych limitów. Kompilacja C# i test wyglądu/FPS w grze są nadal wymagane.

## F6 0.1.5 – sortowanie produktów

Nad listą produktów znajdują się cztery przyciski: **Ilość ↓** (od największego zapasu), **Ilość ↑** (od najmniejszego zapasu), **A–Z**, **Z–A**. Domyślnie A–Z, wybrana kolejność zapisywana w Panel.SortOrder. Sortowanie obowiązuje we wszystkich trzech zakładkach i z każdym filtrem, bez faworyzowania pozycji z limitem. Porównywana jest aktualna liczba sztuk w skrzyniach, nie ustawiony limit; remisy ilości rozstrzyga nazwa A–Z i ID, nieodczytane ilości są na końcu. Po zmianie sortowania lista wraca na pierwszą stronę. Po zmianie zapasu sortowanie ilościowe aktualizuje się przy zwykłym odświeżaniu cache (co 3 s), bez dodatkowego skanowania. Kod produkcji i jego cache oraz skalowanie okna 0.1.4 pozostają bez zmian. Aktualizacja z 0.1.4 przez aktualny GK2 Mod Manager archiwizuje stary DLL i zachowuje limity. Kompilacja C# i test rozgrywki pozostają do wykonania na Windows.
