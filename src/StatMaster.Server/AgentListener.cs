using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.EntityFrameworkCore;
using StatMaster.Protocol;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;

//ogolnie cancellation token jest opcjonalny w .net ale wymagany przez metody asynchroniczne zeby przerwac operacje jesli agent sie odłaczy i zwolnic watki i zasoby odrazu

namespace StatMaster.Server;

//sealed oznacza, że żadna inna klasa nie może po niej dziedziczyć
public sealed class AgentListener //class to listen for the agent and query the metric with certificate and expected token
{
    //referencje i wskazzniki
    private readonly int _port; //port to listen on
    private readonly MetricQueryService _queryService; //query service to query the metric /?///// ask what exactly isdone here are we defining variables or poinitng to a pllace or what
    private readonly X509Certificate2 _serverCertificate; //certificate to use for the server
    private readonly string _expectedToken; //expected token to use for the server
    private readonly IDbContextFactory<StatMasterDbContext> _dbFactory; //factory to create the database context
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _sessions = //bezpieczny słownik trzymający aktywne sesje agentów
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _rebootRequests =
        new(StringComparer.OrdinalIgnoreCase);
    //lock to prevent race condition when two threads try to replace the same session
    private readonly object _replaceLock = new(); //serializuje ReplaceSession: sprawdzenie + wpis jako jedna operacja

    public bool RequestReboot(string agentId)   //reboot api 
    {
        if (string.IsNullOrWhiteSpace(agentId) || !_sessions.ContainsKey(agentId))
            return false;

        _rebootRequests[agentId] = 1;
        Console.WriteLine($"[Server] Windows reboot queued for {agentId}");
        return true;
    }

    public bool ConsumeRebootRequest(string agentId)
    {
        return !string.IsNullOrWhiteSpace(agentId) && _rebootRequests.TryRemove(agentId, out _);
    }

    //konstruktor for storing the dependencies like tools we are using
    public AgentListener(
        int port,
        MetricQueryService queryService,
        X509Certificate2 serverCertificate,
        string expectedToken,
        IDbContextFactory<StatMasterDbContext> dbFactory)
    {
        _port = port;
        _queryService = queryService;
        _serverCertificate = serverCertificate;
        _expectedToken = expectedToken;
        _dbFactory = dbFactory;
    }
    //_____________________nasłuch i polaczenie________________________________

    //t oglowna petla nasluchujaca accept loop: kazde polaczenie dostaje wlasny watek OS (thread-per-connection)
    public async Task ListenAndServeAsync( //petla akceptująca połączenia od agentów
        Func<string, Stream, CancellationToken, Task> sessionHandler, //sessionHandler to lambda zwrotna która obsługuje sesję agenta funkcja zwraca taska listner ja trzyma w pamięci 
        CancellationToken cancellationToken = default)
    {
        using var listener = new TcpListener(IPAddress.Any, _port); 
        listener.Start();// tworzymy instancje listenera na wszystkich kartach (0.0.0.0) i port 50001

        Console.WriteLine($"[Server] Listening on 0.0.0.0:{_port}");
        Console.WriteLine("[Server] Waiting for agent connections...");

        try
        {
            while (!cancellationToken.IsCancellationRequested) //petla while działa dopóki nie zostanie anulowane cnp wylaczny serwer lub wyjatek
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cancellationToken); //wisi az ktos sie polaczy czeka bez obciążania procesora
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) //jesli srv jest zamykany to watek sie zakonczy
                {
                    break;
                }

                string remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown"; //pobiera adres ip agenta
                Console.WriteLine($"[Server] Agent connected: {remote}");

                StartSessionThread(client, remote, sessionHandler, cancellationToken); //uruchamia watek dla danego agenta i zrzuca tam polaczenie i petla moze leciec dalej
            }   //nizej mamy ta metode i podajemy watkowi argumenty ktorych potrzbuej do obsługi sesji agenta 
        }
        finally
        {
            listener.Stop(); //zamykamy listener na koncu metody zebu zamknac nasluch po to zeby zwolnic port 
        }
    }

    private void StartSessionThread( //tworzy nowy watek dla danego agenta i zrzuca tam polaczenie i petla moze leciec dalej
        TcpClient client, //gniazdo jeden agent
        string remote, //adres ip agenta
        Func<string, Stream, CancellationToken, Task> sessionHandler, //oddajemy do watku sessionHandler z program.cs
        CancellationToken cancellationToken) //token anulowania sesji ctrl+c
    {
        var thread = new Thread(() =>
        {                            //pdoajemy handlera tylko dalej
            HandleSessionAsync(client, sessionHandler, cancellationToken).GetAwaiter().GetResult(); 
                                                                        //blokuje ten nowo utworzony wątek, dopóki cała asynchroniczna metoda HandleSessionAsync nie zostanie wykonana
        })
        {
            IsBackground = true,
            Name = $"agent-session-{remote}"
        };

        Console.WriteLine($"[Server] Session thread started: {thread.Name} (id={thread.ManagedThreadId})");
        thread.Start(); //rozpoczynamy watek tego agenta
    }

    private async Task HandleSessionAsync(
        TcpClient client,
        Func<string, Stream, CancellationToken, Task> sessionHandler,
        CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                await using var netStream = client.GetStream(); //pobiera strumien danych z gniazda clienta
                await using var sslStream = new SslStream(netStream, false, (_, _, _, _) => true); //tworzy nowy ssl stream z net streama naklada ssl na surowy strumien danych

//__________________________authentication_____________________________________

                    // wykonujemy kryptograficzy uscisk dloni  
                await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _serverCertificate, //przedstawiamy certyfikat serwera
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, //negocjujemy wersje ssl
                    ClientCertificateRequired = false
                },
                cancellationToken);

                Console.WriteLine("[Server] TLS established.");

                ProtocolFrame helloFrame = await FrameCodec.ReceiveFrameAsync(sslStream, cancellationToken); //odbieramy pierwsza ramke hello od agenta
                if (helloFrame.Type != MessageType.Hello) //jesli ramka nie jest hello to rzucamy wyjatek
                {
                    throw new InvalidOperationException($"Expected Hello, got: {helloFrame.Type}"); //rzucamy wyjatek jesli ramka nie jest hello
                }

                string helloText = Encoding.UTF8.GetString(helloFrame.Payload); //konwertujemy ramke hello na tekst
                
                Console.WriteLine($"[Server] Hello received: {helloText}");
                string[] parts = helloText.Split('|'); //dzielimy tekst na części po | tylko do debugu

                if (parts.Length != 2) //jesli nie ma 2 części to rzucamy wyjatek
                {
                    throw new InvalidOperationException("Invalid Hello format. Expected: agentId|token");
                }

                string agentId = parts[0]; //pobiera agentId z ramki hello
                string token = parts[1]; //pobiera token z ramki hello
                if (!string.Equals(token, _expectedToken, StringComparison.Ordinal)) //porownujemy token z oczekiwanym tokenem
                {
                    throw new UnauthorizedAccessException("Hello token is invalid."); //rzucamy wyjatek jesli token jest nieprawidłowy i intruz wylatujeeeeee! narazieeeee!
                }

                string? remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString(); //pobiera adres ip agenta z gniazda clienta i konwertuje na string
                await UpsertAgentIpAsync(agentId, remoteIp, cancellationToken); //aktualizujemy adres ip agenta w bazie danych

                Console.WriteLine($"[Server] Hello accepted. agentId={agentId}"); //logujemy ze sesja zostala akceptowana

//_______________cancelation token source inside handle session async_____________________________________

                //serce cyklu zycia sesji agenta i sprzatanie zasobow
                using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); //Tworzy powiązany token anulowania reaguje na zam srv i reczne przerwanie
                ReplaceSession(agentId, sessionCts); //zastapiamy stara sesje nowa wstawiamy sessioncts do slownika _sessions pod kluczem adenta jesli agent taki jzu wislial to go usuwa

                try
                {     //To jest zwykłe wywołanie funkcji, jak foo(a, b, c).
                    await sessionHandler(agentId, sslStream, sessionCts.Token); //wywolujemy delegata lambdy
                          //w tym miejscu watek pracuje i zeka dopoki komunikacja sie nie skonczy 
                }
                finally
                {
                    RemoveSession(agentId, sessionCts); //finally zawsze usuwa sesje ze slownika _sessions eliminuje dublowanie sesji
                }
            }
//mutex for preventing double sessions idea
 
            catch (OperationCanceledException)
            {
                // shutdown albo nowa sesja tego samego AgentId zastapila stara
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Server] Session ended: {ex.Message}");
            }
        }
    }
            //motoda pomocniccza zapobiega podwojne polaczenia jednego agneta 
   private void ReplaceSession(string agentId, CancellationTokenSource sessionCts)
    {
        CancellationTokenSource? previous;
        lock (_replaceLock) //tylko jeden watek naraz moze podmieniac sesje
        {
            _sessions.TryRemove(agentId, out previous);
            _sessions[agentId] = sessionCts;
        }

        if (previous is not null) //Cancel poza lockiem: callbacki starej sesji nie dzialaja pod zamkiem
        {
            Console.WriteLine($"[Server] Replacing existing session for {agentId}");
            try { previous.Cancel(); }
            catch (ObjectDisposedException) { } //stara sesja skonczyla sie sama i zwolnila CTS
        }
    }
    //motoda pomocniczazakonczenie sesji agenta
   private void RemoveSession(string agentId, CancellationTokenSource sessionCts) //usuwa wpis tylko jesli pod kluczem nadal jest TA sama sesja
{           //sprawdzenie klucz+wartosc i usuniecie w jednej atomowej operacji ConcurrentDictionary
    _sessions.TryRemove(new KeyValuePair<string, CancellationTokenSource>(agentId, sessionCts));
}

    private async Task UpsertAgentIpAsync(string agentId, string? ip, CancellationToken cancellationToken) //aktualizacja adresu ip agenta w bazie danych
    {
        if (string.IsNullOrWhiteSpace(agentId) || string.IsNullOrWhiteSpace(ip))
            return;

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);//otwiera dedykowana sesje z db
        var target = await db.AgentTargets.FirstOrDefaultAsync(x => x.AgentId == agentId, cancellationToken); //target represents a database connecton were checking does agent already exists in db

        if (target is null) //if agent does not exist in db, we add it
        {
            db.AgentTargets.Add(new AgentTargetModel//addin here as a new target
            {
                AgentId = agentId,
                DisplayName = agentId,
                HostOrIp = ip,
                Enabled = true,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
        }
        else if (!string.Equals(target.HostOrIp, ip, StringComparison.OrdinalIgnoreCase))
        {
            target.HostOrIp = ip;
            target.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}//Responsibility of file: accept connections and hand each TLS session to a dedicated OS thread.
