using System.Text;
using StatMaster.Protocol;

namespace StatMaster.Agent;


/// Obsługuje pojedyncze żądania sieciowe o metryki przychodzące z serwera na poziomie protokołu binarnego.

public sealed class MetricRequestHandler
{
    // Wstrzyknięta zależność do rejestru metryk (wykonawcy pomiarów w systemie).
    private readonly MetricRegistry _metricRegistry;

    // Konstruktor realizujący wzorzec Dependency Injection (Constructor Injection).
    public MetricRequestHandler(MetricRegistry metricRegistry)
    {
        _metricRegistry = metricRegistry;
    }

    /// Przetwarza odebraną ramkę protokołu, odczytuje żądaną metrykę i odsyła wynik do serwera.

    public async Task HandleAsync(ProtocolFrame request, Stream stream, CancellationToken cancellationToken = default)
    {
        string responseText; // Bufor na sformatowaną odpowiedź tekstową ("OK|..." lub "ERR|...").

        // Walidacja kontraktu protokołu: handler akceptuje wyłącznie zapytania typu AskForMetric.
        if (request.Type != MessageType.AskForMetric)
        {
            responseText = $"ERR|unexpected-type:{request.Type}";
        }
        else
        {
            // Deserializacja nazwy metryki z ładunku bajtowego (UTF-8).
            string key = Encoding.UTF8.GetString(request.Payload);
            Console.WriteLine($"[Agent] AskForMetric: {key}");

            // Delegacja wykonania pomiaru do rejestru metryk wbudowanych lub skryptowych.
            responseText = _metricRegistry.Collect(key);
        }

        // Serializacja tekstu odpowiedzi do postaci binarnej UTF-8.
        byte[] responsePayload = Encoding.UTF8.GetBytes(responseText);

        // Zapakowanie danych w ramkę protokołu ResponseMetric i asynchroniczna wysyłka przez strumień (np. SslStream).
        await FrameCodec.SendFrameAsync(stream, MessageType.ResponseMetric, responsePayload, cancellationToken);
        Console.WriteLine($"[Agent] ResponseMetric: {responseText}");
    }
}