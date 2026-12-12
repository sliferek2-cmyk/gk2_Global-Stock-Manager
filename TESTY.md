# Weryfikacja statyczna wersji 0.1.0 alpha

SHA-256 Assembly-CSharp.dll: 7f8170ceee77ca3750aae1532a989f696742ecccb16491090dffb3f52099dfa4

Sprawdzone sygnatury z biblioteki użytkownika:
- CraftComponent::GetStartCraftStatus — CraftStatus (CraftElementBase, MultiInventory)
- CraftComponent::PreFinishUpdate — void (float)
- PlantOrder::CanBeTakenBy — bool (ZombieWgoData)
- GatherOrder::CanBeTakenBy — bool (ZombieWgoData)
- ZombieHPActivity::UseTool — void (Item, int)
- ZombieWgoData::FisherFinishFishing — void ()

W poprzedniej paczce sprawdzono 19 krytycznych pól/właściwości, pomocnicze metody i wartości CraftStatus. Dziewięć przypadków modelu limitów w Pythonie zakończyło się pozytywnie (model logiki, nie uruchomienie C#). Kod źródłowy opublikowano bez zmian: Git blob d1f3c59595a90105a53c74405114073ffce5e1f1.

Nie przeprowadzono kompilacji, testu BepInEx, interfejsu Unity ani rozgrywki. Instalator dostosowano do menedżera (wyszukiwanie katalogu nadrzędnego gry, obowiązkowy SHA, nazwa docelowej biblioteki). Test instalacji na Windows pozostaje konieczny.

## Testy po instalacji na kopii zapisu
1. Wczytaj grę jednoosobową, F6, znajdź dynię; ustaw wspólny limit jakości.
2. Sprawdź kilka magazynów i przynajmniej dwóch zombie ogrodników. Przy zapełnieniu limitu kontroluj blokadę, po zmniejszeniu zapasu sprawdź wznowienie.
3. Sprawdź zwykłe stanowisko, limit 0, -1 oraz ręczną produkcję.
4. Zapisz grę, uruchom ponownie i sprawdź trwałość ustawień oraz LogOutput.log.
5. Przy błędach wyłącz mod przez General.Enabled=false i prześlij logi.
