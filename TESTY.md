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
