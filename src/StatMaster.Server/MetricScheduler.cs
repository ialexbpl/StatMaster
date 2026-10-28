using System.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace StatMaster.Server;


//klasa dla harmonogramu zap to agenta ktory bedzie odpytywac metryki w okreslonych odstepach czasu
public sealed class MetricScheduler
{
    public const string RebootKey = "system.reboot";
    private static readonly TimeSpan ConfigRefreshInterval = TimeSpan.FromSeconds(10); //co ile przeladowujemy katalog metryk z DB
    private static readonly TimeSpan MaxIdleWait = TimeSpan.FromSeconds(1); //najdluzszy sen petli, zeby restart z panelu nie czekal dluzej niz 1 s
    private readonly MetricQueryService _queryService; //dependency injection czyli robie obiekt/instancja _queryService i wstrzykuje mu metode QueryMetricAsync
    private readonly IDbContextFactory<StatMasterDbContext> _dbFactory;
    private readonly AgentListener _listener;

        //kostruktor dla dependencies
    public MetricScheduler(
        MetricQueryService queryService,
        IDbContextFactory<StatMasterDbContext> dbFactory,
        AgentListener listener)
    {
       //WSTRZYKUJEMY queryService do _queryService a to jest wlasnie ta instancja METRICQUERYSERVICE z timeoutem
        _queryService = queryService;
        _dbFactory = dbFactory;
        _listener = listener;
    }

 //PAIETAJMY SCHEDULER PRACUEJ DLA JEDNEGO AGENTA NA JEGO WATKU

    public async Task RunAsync( //metoda do uruchamiania harmonogramu
        string agentId,
        Stream stream, //strumien tls podpiety do agenta
        IReadOnlyList<MetricModel> items, //lista metryk
        CancellationToken cancellationToken = default) //token anulowania sesji ctrl+c
    {
        var groups = BuildGroups(items); //WERE BUILDING A GROUP OF METRICS FOR EACH INTERVAL but this is a variable

        var clock = Stopwatch.StartNew(); //zegar monotoniczny: liczy czas od startu sesji, zmiana godziny w Windows go nie rusza
        var nextRun = groups.Keys.ToDictionary(k => k, _ => TimeSpan.Zero);//slownik terminow nastepnej rundy (czas od startu sesji)
        var nextConfigRefreshAt = TimeSpan.Zero; //kiedy nastepny raz przeladowac konfiguracje

        while (!cancellationToken.IsCancellationRequested) //dopoki sesja nie jest anulowana
        {
            TimeSpan elapsed = clock.Elapsed; //ile minelo od startu sesji - tym odmierzamy interwaly
            DateTimeOffset now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(2)); //prawdziwa godzina CEST tylko do zapisu probek
            if (elapsed >= nextConfigRefreshAt)
            {
                var refreshed = ReloadItems(items); //pobieramy liste metryk z bazy danych
                var rebuilt = BuildGroups(refreshed); //budujemy grupy metryk dla każdego odstepu czasu
                if (rebuilt.Count > 0)
                {
                    foreach (int interval in rebuilt.Keys)
                    {
                        if (!nextRun.ContainsKey(interval)) //jesli nie ma klucza w slowniku to dodajemy go
                            nextRun[interval] = elapsed;//nowa grupa odpytywana od razu
                    }

                    foreach (int stale in nextRun.Keys.Except(rebuilt.Keys).ToList())//usuwamy klucz ktory zniknal z grupy
                        nextRun.Remove(stale);//usuwamy klucz z slownika

                    groups = rebuilt;
                }

                nextConfigRefreshAt = elapsed + ConfigRefreshInterval; //co 10 sekund przeladowanie konfiguracji
            }

            bool anyExecuted = false; //czy wykonalismy jakies zapytania flaga czy wykonalismy jakies zapytania 

        //METRYKA REBOOT do restartu systemu
            if (_listener.ConsumeRebootRequest(agentId)) //odpytujemy slownik agenta czy ma zadanie restartu
            {
                string rebootRaw = await _queryService.QueryMetricAsync(stream, RebootKey, cancellationToken);
                Console.WriteLine($"[Server] Reboot response ({agentId}): {rebootRaw}"); //logujemy odpowiedz z metryki reboot
                anyExecuted = true; //ustawiamy flaga na true
            }


                // tuttaj juz pytami metyki wg scheduler
            foreach (var group in groups) //pętla po grupach metryk
            {
                int intervalSeconds = group.Key; //pobieramy odstep czasu
                string[] keys = group.Value; //pobieramy tablice kluczy metryk


                if (elapsed < nextRun[intervalSeconds]) //termin grupy jeszcze nie nadszedl
                    continue; //to przejdz do nastepnej grupy

             //making a variable response from which i get responses from queryService 
                var responses = await _queryService.QueryMetricsAsync(stream, keys, cancellationToken); //odpytujemy metryki wysyla batch kluczy do queryService kreci petle
                MetricResponsePrinter.Print(responses); //wypisujemy odpowiedzi z responsprinterka

                await SaveSamplesAsync(agentId, responses, now, cancellationToken); //zapisujemy probki metryk do SQLite (czas CEST)

                nextRun[intervalSeconds] = elapsed + TimeSpan.FromSeconds(intervalSeconds); //termin nastepnej rundy tej grupy
                anyExecuted = true;
            }

            if (!anyExecuted)
                await Task.Delay(GetIdleWait(nextRun, nextConfigRefreshAt, clock.Elapsed), cancellationToken); //spimy do najblizszego terminu (max 1 s)
                //Jeśli w danym obrocie pętli żaden interwał nie nadszedł i nie było polecenia restartu (!anyExecuted),
                //pętla while bez opóźnienia wykonałaby miliony pustych obrotów na sekundę (tzw. busy-waiting / wirująca pętla), 
                // zużywając 100% jednego rdzenia procesora.
        }
    }

    //ile spac: do najblizszego terminu grupy albo odswiezenia konfiguracji, nie dluzej niz MaxIdleWait
    private static TimeSpan GetIdleWait(IReadOnlyDictionary<int, TimeSpan> nextRun, TimeSpan nextConfigRefreshAt, TimeSpan elapsed)
    {
        TimeSpan earliest = nextConfigRefreshAt;
        foreach (TimeSpan due in nextRun.Values)
        {
            if (due < earliest)
                earliest = due;
        }

        TimeSpan wait = earliest - elapsed;
        if (wait <= TimeSpan.Zero)
            return TimeSpan.Zero;
        return wait < MaxIdleWait ? wait : MaxIdleWait;
    }

    //metoda do zapisywania próbek metryk do bazy danych
     private async Task SaveSamplesAsync(
        string agentId,
        IReadOnlyDictionary<string, string> responses,
        DateTimeOffset capturedAtUtc,
        CancellationToken cancellationToken)
    {
        var samples = new List<MetricSampleModel>(responses.Count);//Inicjalizuje listę o ustalonej z góry pojemności responses.Count
        foreach (var kv in responses) //iterujemy po parach klucz i surowa odpowiedz z metryki
        {
            string key = kv.Key;//pobieramy klucz z metryki
            string raw = kv.Value ?? string.Empty;//pobieramy surowa odpowiedz z metryki
            (bool isError, string? valueText, string? errorText) = ParseRawResponse(raw);//rozbijamu na blad, odpowiedz i tekst bledu
            samples.Add(new MetricSampleModel//tworzymy nowy obiekt MetricSampleModel o strukturze ponizej tj model troche
            {
                AgentId = agentId,
                MetricKey = key,           //wypełniamy obiekt danymi z metryki
                RawResponse = raw,
                ValueText = valueText,
                ErrorText = errorText,
                IsError = isError,
                CapturedAtUtc = capturedAtUtc
            });
        }//koniec petli foreach
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken); //tworzymy nowe polaczenie do bazy danych
        db.MetricSamples.AddRange(samples); //dodajemy próbki metryk do bazy danych
        await db.SaveChangesAsync(cancellationToken); //zapisujemy zmiany do bazy danych
    }
//tu mam dobry przyklad po co jest await Dzięki await:
//wątek nie jest blokowany,
//serwer może obsługiwać inne requesty,
//operacja może zostać anulowana.

    
    private static (bool IsError, string? ValueText, string? ErrorText) ParseRawResponse(string raw) //metoda do parsowania surowej odpowiedzi z metryki
    {
        if (raw.StartsWith("OK|", StringComparison.OrdinalIgnoreCase))
            return (false, raw.Length > 3 ? raw[3..] : string.Empty, null); //jesli odpowiedz zaczyna sie od OK| to zwracamy false, odpowiedz i null
        if (raw.StartsWith("ERR|", StringComparison.OrdinalIgnoreCase))
            return (true, null, raw.Length > 4 ? raw[4..] : string.Empty); //jesli odpowiedz zaczyna sie od ERR| to zwracamy true, null i odpowiedz
        // fallback: traktuj jako value (stare/niestandardowe odpowiedzi)
        return (false, raw, null);
    }

//metoda do budowania grup metryk dla interwal laczymy zapytania w batche
    private static Dictionary<int, string[]> BuildGroups(IReadOnlyList<MetricModel> source)  //Typ zwracany Dictionary<int, string[]>:
    {
        return source                                                       //stringcomparison pozwala nam zapomniec o wielkosci liter
            .Where(x => x.Enabled && !string.Equals(x.Key, RebootKey, StringComparison.OrdinalIgnoreCase))//tylko enables =true i nie reboot key
            //wrzucamy rzeczy do wirtualnego kulebelka ktory bedzie mial klucz i wartosc
            .GroupBy(i => Math.Max(1, i.IntervalSeconds))//grupujemy metryki po interwale i chronimy sie przed 0
            .ToDictionary(g => g.Key, g => g.Select(x => x.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());//konwertujemy do slownika  klucz|a wartosc to nawy metryk
    }        //bierzemy klucz grupy np 5s i wartosc slownika a x wyciaga jej nazwe i dodaje do tablicy 

    private List<MetricModel> ReloadItems(IReadOnlyList<MetricModel> fallbackItems) //metoda do ponownej ladowania listy metryk z bazy danych
    {
        try
        {
            using var db = _dbFactory.CreateDbContext(); //tworzymy nowe polaczenie do bazy danych
            var fromDb = DbMetricCatalogReader.ResolveEnabledItems(db); //odczytujemy liste metryk z bazy danych
            return fromDb.Count == 0 ? fallbackItems.ToList() : fromDb; //jesli lista jest pusta to zwracamy liste fallbackItems czyli do tego co bylo
            //zeby srv nie wywalilo sie
        }
        catch
        {
            return fallbackItems.ToList(); //jesli blad to zwracamy liste fallbackItems
        }
    }
}
    


