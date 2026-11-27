using Microsoft.Extensions.Configuration;

namespace StatMaster.Server;

public static class MetricCatalogBootstrapper
{
    public static void SeedFromAppsettingsIfEmpty(StatMasterDbContext db, IConfiguration configuration)
    {
        var items = MetricConfigReader.ResolveEnabledItems(configuration);//bierzemy liste metryk z configu
        
        var existingByKey = db.MetricDefinitions//pobieram wszystkie definicje metryk z DB
            .ToDictionary(x => x.Key, StringComparer.OrdinalIgnoreCase);//tworze slownik z kluczami i definicjami metryk

        foreach (var item in items)//dla kazdej metryki z metricconfigreader
        
        {//jesli nie idtnieje to dodaje do row
            if (!existingByKey.TryGetValue(item.Key, out var row))//sprawdzam czy klucz istnieje w slowniku

            {//jak nie to tworze nowa definicje metryki tj model troche z item podanym od configreadera
                db.MetricDefinitions.Add(new MetricDefinitionModel
                {       //item to wartosc z configreadera czyli z appsetings
                    Key = item.Key,
                    Description = item.Description,
                    ValueType = item.ValueType,
                    Unit = item.Unit,
                    Enabled = item.Enabled,
                    Source = item.Source,
                    Target = item.Target,
                    IntervalSeconds = item.IntervalSeconds,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                });
                continue;
            }

            row.Description = item.Description;//aktualizuje
            row.ValueType = item.ValueType;
            row.Unit = item.Unit;
            row.Source = item.Source;
            row.Target = item.Target;

            // Script schedule is owned by DB/UI. Do not reset Enabled/IntervalSeconds from JSON.
            //jesli source nie jest script to aktualizuje enabled i intervalseconds
            if (!string.Equals(item.Source, "script", StringComparison.OrdinalIgnoreCase))//jesli source nie jest script
            {
                row.Enabled = item.Enabled;//aktualizuje enabled
                row.IntervalSeconds = item.IntervalSeconds;//aktualizuje intervalseconds
            }
            row.UpdatedAtUtc = DateTimeOffset.UtcNow;//aktualizuje updatedatutc
        }  //bo to custom

        // === SYNC USUWANIA ===
        // Problem: petla wyzej tylko DODAJE / UPDATE. Jak wywalisz klucz z appsettings,
        // stary wiersz zostaje w MetricDefinitions i scheduler dalej go pyta (np. unknown-key).
        // Dlatego: lista kluczy z JSON = zrodlo prawdy "co wolno miec w katalogu DB".

        // Czytamy CALA sekcje Items (nie ResolveEnabledItems!) —
        // ResolveEnabledItems filtruje Enabled=true; tu potrzebujemy tez wylaczonych w JSON,
        // zeby Enabled=false w configu NIE kasowalo wiersza z DB.
        var allCatalogItems = configuration
            .GetSection("MetricCatalog:Items") // ta sama sekcja co seed
            .Get<List<MetricModel>>() // mapowanie JSON -> MetricModel
            ?? new List<MetricModel>(); // brak sekcji = pusta lista (wtedy skasuje wszystko z DB)

        // Zbior dozwolonych kluczy (case-insensitive jak reszta katalogu).
        var catalogKeys = allCatalogItems
            .Select(i => i.Key) // same stringi Key
            .ToHashSet(StringComparer.OrdinalIgnoreCase); // szybkie Contains, bez rozrozniania wielkości liter

        // Wiersze w DB, ktorych klucza NIE MA juz w appsettings = leftovery (valdyslaw, custom.os.version, ...).
        var leftovers = db.MetricDefinitions
            .Where(x => !catalogKeys.Contains(x.Key)) // nie ma w seedzie → do wywalenia
            .ToList(); // materializacja przed RemoveRange

        // Kasujemy tylko definicje katalogu. MetricSamples (historia) zostaja — nie ma FK, UI i tak nie pokaze klucza bez definicji w schedule.
        if (leftovers.Count > 0)
            db.MetricDefinitions.RemoveRange(leftovers);

        db.SaveChanges();//zapisujemy zmiany do bazy danych (upsert + ewentualne delete)
    }
}