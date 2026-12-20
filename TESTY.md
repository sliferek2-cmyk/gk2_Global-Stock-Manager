# Testy regresyjne 0.1.1

## Weryfikacja statyczna API gry (SHA-256 7f8170ceee77ca3750aae1532a989f696742ecccb16491090dffb3f52099dfa4)

- WorldData.GetWgoDataList(string) -> List<WgoData>; używa pamięci podręcznej obiektów według ID.
- GameBalance.wgoDefs -> List<WGODef>; WGODef.interactionType zawiera Chest, a inventorySize jest polem int.
- WgoData.Inventory -> Inventory; Inventory.Data -> Item; Item.Inventory -> List<Item>; Item.Count -> int.
- Inventory.NotifyItemsAdded(List<Item>) i NotifyItemsRemoved(List<Item>) -> void.
- Dotychczasowe 6 punktów zaczepienia produkcji zachowane. Usunięto trzy globalne invalidacje po zakończeniu produkcji.

## Testy w grze wymagane po aktualizacji
1. Włącz 0.1.1 z zachowanym limitem carrot = 50, bez panelu F6. Porównaj FPS z 0.1.0 i bez moda.
2. F6: licznik skrzyń zamiast 1445 obiektów, liczba ID = 1 dla pojedynczego limitu (więcej dla grup jakości).
3. Dodaj/wyjmij marchew ze skrzyni: zapas i blokada mają się zmienić. Zmiana innych przedmiotów nie powinna wymuszać ponownego liczenia.
4. Marchewka u zombie, na ziemi lub w ekwipunku gracza nie wpływa na licznik. Po dostarczeniu do skrzyni zapas rośnie.
5. Zbuduj i zdemontuj skrzynię; indeks ma się odświeżyć w ciągu 5 s przy aktywnej kontroli/panelu.
6. Zmień limit na grupę jakości, usuń limit (-1), ustaw 0, przełącz zapis i sprawdź zachowanie ręcznej produkcji.
7. Kontroluj LogOutput.log. Brak kompilacji i testów Unity w środowisku roboczym; nie deklarujemy zmierzonej poprawy FPS.

## Testy nowego panelu F6 0.1.3 (do wykonania w grze)

1. Otwórz i zamknij F6, sprawdź rozdzielczości 1280x720 oraz 1920x1080 i możliwość wyboru produktu.
2. Wyszukaj carrot; wybierz produkt; sprawdź zachowany limit, liczbę skrzyń i zapas. Szybka wartość nie zapisuje się bez Zapisz limit.
3. Przełącz Wszystkie/Z limitem, osobne jakości, Tylko w zapasie; sprawdź pustą listę i strony.
4. Zapisz limit 50, STOP (0), następnie usuń limit. Włącz i wyłącz limity globalne. Sprawdź zapis po ponownym uruchomieniu.
5. Zweryfikuj, że limit grupy jakości nadal działa i że produkty bez monitorowanego zapasu mają znak — zamiast fałszywego zera.
6. Porównaj FPS przy zamkniętym i otwartym F6. Nie przeprowadzono kompilacji ani testu renderowania Unity; zachowano funkcje kontroli produkcji i cache 0.1.1.

## 0.1.4 – testy do wykonania w grze

1. Usuń limity, włóż do dwóch skrzyń po 20 i 30 marchewek, otwórz F6. Wszystkie: marchewka 50, także bez limitu. Przedmioty z ekwipunku gracza/zombie nie zmieniają zapasu.
2. Dodaj nowy typ produktu, wyjmij cały stos innego. Lista odświeża się po maksymalnie 3 s od odczytu indeksu (nowa skrzynia: indeks co 5 s plus do 3 s snapshotu); przycisk Odśwież wymusza oba odczyty.
3. Ustaw limit na produkt z katalogu, którego jeszcze nie masz. Ma być widoczny w Z limitem z ilością 0, a nie w Wszystkie. Przełącz grupy jakości, wyszukiwarkę, strony i filtr zapasu.
4. Zmień rozmiar okna uchwytem, +/− oraz Reset, przy 1280x720 i 1920x1080. Zamknij i ponownie uruchom grę: rozmiar zachowany, kontrolki dostępne, okno mieści się na ekranie. Sprawdź F6 podczas przeciągania.
5. Porównaj FPS przy otwartym i zamkniętym F6. Po zamknięciu nie powinien działać pełny licznik UI. Sprawdź limit carrot=50, zużycie i wznowienie produkcji.
6. Aktualizacja 0.1.3 -> 0.1.4 z menedżera, konfiguracja i limity zachowane. Weryfikacja statyczna kodu; bez kompilacji Unity i pomiaru FPS w środowisku roboczym.

## 0.1.5 – testy sortowania w grze (do wykonania)

1. W skrzyniach umieść 50 marchewek, 184 dynie, 76 cebul i 450 kamieni; nie ustawiaj żadnych limitów. Wszystkie: Ilość ↓ daje 450,184,76,50; Ilość ↑ daje 50,76,184,450. A–Z i Z–A według wyświetlanych nazw.
2. Ustaw limit na marchewkę i kamień; kolejność nadal wynika z wybranego sortowania, a nie limitów. Przełącz Z limitem, Katalog, Tylko w zapasie i Osobne jakości. W Katalogu brakujące przedmioty o znanym stanie 0 są na początku przy Ilość ↑; nieodczytane stany są na końcu.
3. Zmień liczbę marchewek bez opróżnienia stosu; przy sortowaniu ilościowym kolejność ma się zmienić w kolejnym cyklu odświeżenia cache (około 3 s) lub po Odśwież. Przy równych stanach kolejność A–Z, następnie ID.
4. Zmień sortowanie na dalszej stronie: lista wraca na pierwszą stronę. Sprawdź 7 wierszy, przewijanie, zmianę rozmiaru okna i zapis preferencji po ponownym uruchomieniu.
5. Zamknij F6, porównaj FPS; kontrola produkcji nie korzysta z sortowania ani dodatkowych odczytów skrzyń. Weryfikacja statyczna: niezmienione funkcje produkcji i hooki; bez kompilacji Unity.

## 0.1.6 – ustalanie rzeczywistej przyczyny odmowy zbioru

Włącz HarvestBlocks w cfg na kopii zapisu. Doprowadź len do stanu poniżej limitu, ale z niedoborem miejsca w limicie na cały potencjalny plon; następnie przygotuj wolny limit lnu i pełny limit produktu ubocznego, np. nasion. Sprawdź wpisy F6 HarvestBlock, identyfikator pola, etap, przyczynę i liczby. Żaden zbiór ani limit nie ma się zmienić w stosunku do 0.1.5. Powtarzające się identyczne odmowy nie powinny spamować logu. Wyłącz opcję po diagnozie. Testy automatyczne w tests/HarvestLimitTests.cs pokrywają decyzję na podstawie sumowanego forecastu i throttling, nie natywny plon w Unity.

## 0.1.7 – len / odseparowanie rolnictwa

1. Na kopii zapisu ustaw len 0/1000, nasiona 934 bez limitu, pozostałe limity jak w aktualnej konfiguracji. W trybie **Rolnictwo: LIMITY** oczekuj `F6 FlaxTest` z `wynik=dozwolone` kiedy natywne zlecenie jest dostępne i `wynik=gra-natywna` podczas uderzeń. Potwierdź faktyczny zbiór oraz rozładunek; sam log nie dowodzi dostawy.
2. Sprawdź również nasiona z osiągniętym osobnym limitem. Nie blokują lnu w trybie SafeFlaxHarvest, ale mogą przekroczyć limit.
3. Przy stanie lnu 999/1000 pozwól zakończyć jedną partię. Wstrzymaj inne źródła lnu, sprawdź skończony zbiór i odmowę kolejnych zleceń po osiągnięciu 1000. Odejmij len; zbiór powinien wznowić się. STOP 0 odrzuca nowe zlecenia. Zlecenia w toku mogą zakończyć się mimo osiągnięcia limitu.
4. Zmień **Rolnictwo: GRA**. F6 nie kontroluje siewu, zbioru i receptur ogrodników; limity rzemieślników i rybaków nadal działają. Przywróć ustawienie po teście; nie usuwaj limitów.
5. Ustaw `SafeFlaxHarvest = false` przy zamkniętej grze, sprawdź powrót ścisłej kontroli zbioru. Z innych pól testuj marchew z osiągniętym limitem: zachowanie 0.1.6 powinno być niezmienione.
6. Uruchom testy automatyczne z `.github/workflows/harvest-limit-tests.yml`. Model nie uruchamia Unity ani nawigacji; E2E rzeczywistego zapisu wymaga gry.
