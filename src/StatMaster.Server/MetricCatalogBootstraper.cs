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



        //?? jaki byl zamysl ttego nie pamietam


        // OS is built-in (os.description). Do not keep a leftover custom.os.version schedule.
        
        var leftoverOsCustom = db.MetricDefinitions//pobieram wszystkie definicje metryk z DB do obiektu
            .Where(x => x.Key == "custom.os.version")//filtrujemy po kluczu custom.os.version
            .ToList();//zwracamy liste obiektow MetricDefinitionModel

        if (leftoverOsCustom.Count > 0)
            db.MetricDefinitions.RemoveRange(leftoverOsCustom);

        db.SaveChanges();//zapisujemy zmiany do bazy danych
    }
}