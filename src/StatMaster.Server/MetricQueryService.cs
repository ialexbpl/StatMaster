using System.Text;
using StatMaster.Protocol;

namespace StatMaster.Server;

public sealed class MetricQueryService
{
    private readonly MetricQueryTimeout _options; //dependency injection czyli robie obiekt/instancja _options i wstrzykuje mu timeout

    public MetricQueryService(MetricQueryTimeout options)
    {
        _options = options;
    }

    //method to query the metric for the given key
    //metric means the data we are collecting and storing in the registry
    public async Task<string> QueryMetricAsync(Stream stream, string key, CancellationToken cancellationToken = default)//spin up a task do wykonania odpytania metryki
    {
        int attempts = Math.Max(1, _options.MaxRetries + 1); 

    for (int attempt = 1; attempt <= attempts; attempt++)//pętla po liczbie prób
        {
            try
            {   //var tworzy obiekty ktore same dispose siebie po wykonaniu bloku try
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); //Łączy nadrzędny token anulowania sesji z nowym, lokalnym tokenem.
                timeoutCts.CancelAfter(_options.TimeoutMsPerMetric);//cancel the task after the timeout from opt

                byte[] askPayload = Encoding.UTF8.GetBytes(key);//konwertujemy klucz na raw bytes

                //pakuje w ramke iwysylamy zapytanie do agenta 
                await FrameCodec.SendFrameAsync(stream, MessageType.AskForMetric, askPayload, timeoutCts.Token);

                Console.WriteLine($"[Server] AskForMetric sent: {key} (attempt {attempt}/{attempts})");
                //logujemy wyslanie zapytania

                //czekamy na odpowiedz z agenta
                ProtocolFrame response = await FrameCodec.ReceiveFrameAsync(stream, timeoutCts.Token);

                
                //poczas gdz odp jest typu takiego to.. 
                while (response.Type == MessageType.Heartbeat) //pętla heartbeat
                {  //odczytaj payload z odpowiedzi
                    string heartbeatAgentId = Encoding.UTF8.GetString(response.Payload);//payload tu idzie od agenta chyba id bedzie
                    
                    Console.WriteLine($"[Server] Heartbeat received from '{heartbeatAgentId}'.");

                    response = await FrameCodec.ReceiveFrameAsync(stream, timeoutCts.Token);//checking if we got something else than heartbeat to get out of loop
                }

                //jesli odp nie jest typu ResponseMetric to rzucamy wyjatek

                if (response.Type != MessageType.ResponseMetric)
                {
                    throw new InvalidOperationException($"Unexpected frame type: {response.Type}");
                }

                return Encoding.UTF8.GetString(response.Payload);//Zwraca odkodowaną z UTF-8 stringa z payload
            }

            //jesli timeout to rzucamy wyjatek I WYLACZENIE TEZ NP CTRL C
                                                //Wyjątek poleciał, ale to NIE serwer kazał się zamknąć
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (attempt >= attempts)//jesli przekroczylismy max liczbe prob to rzucamy wyjatek
                    throw new TimeoutException($"Metric query timeout for key '{key}' after {attempts} attempt(s).");

                Console.WriteLine($"[Server] Timeout for key '{key}', retrying...");

                await Task.Delay(_options.RetryDelayMs, cancellationToken);//if we have more attempts turn on delay were doing the for again 
            }



            catch (Exception ex) when (attempt < attempts)// jak za duzo probe to rzucamy wyjatek
            {
                Console.WriteLine($"[Server] Query failed for key '{key}' (attempt {attempt}/{attempts}): {ex.Message}");
                await Task.Delay(_options.RetryDelayMs, cancellationToken);//if we have more attempts turn on delay 
            }
        }



        throw new InvalidOperationException($"Metric query failed for key '{key}' after all attempts.");
    }



    //query multiple metrics in one session/stream to pętla po kluczach i wysylam po kolei zapytania ona korzysta z metody QueryMetricAsync
                //were executing a operation TASK
    public async Task<Dictionary<string, string>> QueryMetricsAsync( //zwraca slownik z kluczami i odpowiedziami z metryk
        Stream stream,
        IEnumerable<string> keys, //kolekcja kluczy do pobrania
        CancellationToken cancellationToken = default)
    {                               //slownik klucz,odpwiedz
        var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); //tworzy slownik z kluczami i odpowiedziami z metryk i porownuje bez wzgledu na wielkosc liter

        foreach (var key in keys) //iteracja po kluczach
        {    //zapisuje w response
            string response = await QueryMetricAsync(stream, key, cancellationToken); //odpytujemy metryki wysyla batch kluczy do queryService iczekamy AWAIT!
            results[key] = response; //tutaj jest ta zmienna z kluczem i odpowiedzia z metryki i ona idzie do slownika results
        }

        return results; //results sa po to bo uzywa tego ta metoda SaveSampleAsync itd
         //MetricResponsePrinter.Print(responses)
    }
}

// Responsibility of file: protocol request/response exchange with timeout/retry policy.