
namespace StatMaster.Server;

public sealed class MetricQueryTimeout //klasa do konfiguracji timeoutu dla odpytywania metryk
{
    ////to takie fallback properties if not configured in the configuration file
    /// 
    /// get; init; Oznacza, że wartość właściwości można ustawić tylko podczas tworzenia obiektu (w inicjalizatorze obiektowym).
    public int TimeoutMsPerMetric { get; init; } = 5000;
    public int MaxRetries { get; init; } = 1;
    public int RetryDelayMs { get; init; } = 300;

//method to configure the timeout for querying metrics from the configuration file

//Metoda fabryczna static Nie potrzebujesz istniejącego obiektu do wywolani
                                        // IConfigurationWbudowany w .NET mechanizm czytania konfiguracji (czyta dane z pliku appsettings.json
    public static MetricQueryTimeout FromConfiguration(IConfiguration configuration)
    {
        return new MetricQueryTimeout //tworzy nowy obiekt z wczytanym configuration
        {
            //reading values then assign to properties then above we initialize
                                                        //to tez klucz:wartosc
            TimeoutMsPerMetric = configuration.GetValue("MetricQuery:TimeoutMsPerMetric", 5000),
            MaxRetries = configuration.GetValue("MetricQuery:MaxRetries", 1),
            RetryDelayMs = configuration.GetValue("MetricQuery:RetryDelayMs", 300)
        };
    }
}
