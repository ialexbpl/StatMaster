namespace StatMaster.Server;


//czyta aktywne metryki z DB i mapuje je na MetricModel.
public static class DbMetricCatalogReader
{
    public static List<MetricModel> ResolveEnabledItems(StatMasterDbContext db) //metoda do odczytu aktywnych metryk z DB
    {
        var rows = db.MetricDefinitions //pobieram wszystkie definicje metryk z DB
            .Where(x => x.Enabled) //filtruję enabled = true
            .OrderBy(x => x.Key) //sortuję po kluczu
            .ToList(); //zwracam listę MetricModel

        return rows//ZWRACAM OBIEKT Z LISTA METRYK
        //FILTRUJE 
            .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.UpdatedAtUtc).First())
            .OrderBy(x => x.Key)
            .Select(x => new MetricModel//tworze nowy obiekt MetricModel o strukturze ponizej tj model troche
            {
                Key = x.Key,
                Description = x.Description,
                ValueType = x.ValueType,
                Unit = x.Unit,
                Enabled = x.Enabled,
                Source = x.Source,
                Target = x.Target,
                IntervalSeconds = x.IntervalSeconds
            })
            .ToList();//wrzucam do nowej listy List<MetricModel> wypelnionej danymi z DB
    }
}