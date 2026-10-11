using System.Text.Json;

namespace StatMaster.Agent;

public sealed class AgentRuntimeOptions
{
    public string ServerHost { get; set; } = "127.0.0.1";
    public int ServerPort { get; set; } = 50001;
    public string AgentId { get; set; } = "AGENT-01";
    public string Token { get; set; } = "dev-token";
    public string? TlsTargetHost { get; set; }
    public int ReconnectDelaySeconds { get; set; } = 5;

                                    //load tutaj laduje to pierwsze laduje z cli jesli uruchomie z innym configiem
    public static AgentRuntimeOptions Load(string[] args)// loading arguments from the command line to override the configuration file 
    {
        var options = new AgentRuntimeOptions();//tworzymy instancje AgentRuntimeOptions jak nie ma argumentow to uzyjemy default values
        string configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");//path to the configuration file
        if (File.Exists(configPath))//jesli plik exists to parse it
        {
            using var document = JsonDocument.Parse(File.ReadAllText(configPath)); //robie tu obiekt documentc i czytam TEMPORARY!
            if (document.RootElement.TryGetProperty("Agent", out var agent)) //NAGLOWEK SEKCJI
            
            { //ZAPIS do options     //czytamy  //pod agent stringa serverhost i zapisujemy do options.ServerHost
                options.ServerHost = ReadString(agent, "ServerHost") ?? options.ServerHost; 
                
                options.ServerPort = ReadInt(agent, "ServerPort") ?? options.ServerPort;
                options.AgentId = ReadString(agent, "AgentId") ?? options.AgentId;
                options.Token = ReadString(agent, "Token") ?? options.Token;
                options.TlsTargetHost = ReadString(agent, "TlsTargetHost");
                options.ReconnectDelaySeconds = ReadInt(agent, "ReconnectDelaySeconds") ?? options.ReconnectDelaySeconds;
            }
        }

        options.ReconnectDelaySeconds = Math.Max(1, options.ReconnectDelaySeconds);
        options.TlsTargetHost = string.IsNullOrWhiteSpace(options.TlsTargetHost)
            ? options.ServerHost
            : options.TlsTargetHost;

        return options;
    }

    private static string? ReadString(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
            return null;

        var result = value.GetString();
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }

    private static int? ReadInt(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), out var parsed) => parsed,
            _ => null
        };
    }
}
