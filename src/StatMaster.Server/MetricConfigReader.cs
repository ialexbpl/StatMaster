using Microsoft.Extensions.Configuration;

namespace StatMaster.Server;


/// IConfiguration to wbudowany interfejs w .NET, 
/// który dostarcza surowy mechanizm czytania par klucz-wartość (np. z appsettings.json
///ale nie zna Twojej logiki biznesowej.
/// Nie wie na przykład:Czym w Twojej domenie jest MetricModel.
/// I ze interesuje mnie tylko Enabled == true


//helper class to read the metric config from the configuration file
public static class MetricConfigReader 
{

    //Klasa statyczna – nie można tworzyć jej obiektów za pomocą new.
    // Służy wyłącznie jako zbiór czystych funkcji pomocniczych.
    public static List<MetricModel> ResolveEnabledItems(IConfiguration configuration)
    {
        var items = configuration //tworze obiekt z configuration
            .GetSection("MetricCatalog:Items")//bierzemy section MetricCatalog:Items
            .Get<List<MetricModel>>() ?? new List<MetricModel>(); 
            //^^ Automatycznie mapuje właściwości z pliku JSON na pola klasy MetricModel
            //?? Jeśli w pliku brakuje sekcji MetricCatalog:Items to robi pusta
        return items//zwracam obiekt z lista metryk

        //filtruje enabled = true
            .Where(i => i.Enabled) //filtruje enabled = true
            .GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase) //grupuje po kluczu jeden wpis na klucz
            //tu g to grupa i to jeden wpis z grupy
            .Select(g => g.First()) //bierze tylko pierwszy napotkany wpis z każdej grupy
            .ToList();//wrzuca do nowej listy List<MetricModel>
    }
    //wywolouje to wyzej 
    public static string[] ResolveEnabledKeys(IConfiguration configuration)
        => ResolveEnabledItems(configuration)
            .Select(i => i.Key) //Z  obiektw MetricModel wyciga same nazwy tekstowe kluczy
            .ToArray();//zwracam tablice kluczy metryk i przypisuje do string[]
}
///
/// !!!!!!!!!! WAZNE TA FILTROWANA LISTA COFIG  ENABLED = TRUE IDZIE ZAWSZE DO BOOTSTRAPPERA
/// !!!!!!!!!! ORAZ DO PROGRAM.CS I JEST WYKORZYSTANA W MOMENCIE GDY NIE MA METRYK W DB
/// 