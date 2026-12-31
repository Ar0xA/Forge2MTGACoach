using System.Net;
using System.Text;
using System.Text.Json;

sealed class BrowserBridge : IDisposable
{
    const string endpoint = "http://127.0.0.1:36744/forge/";
    readonly HttpListener server = new();
    readonly int port;
    readonly CoachOutput output;
    readonly Task listener;
    readonly CancellationTokenSource shutdown = new();
    readonly WebGame game = new();
    readonly string player;
    string? last;
    long lastAccepted = long.MinValue;
    int refresh;
    public void RefreshForCoach() => Interlocked.Exchange(ref refresh,1);
    string? session;
    DateTime seen;
    readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
    public string Name => Connected && (last != null || Error != null) ? game.LocalName : "";
    public string? Error { get; private set; }
    public string Details => Connected && last != null ? game.Details : "";
    public bool Connected => DateTime.UtcNow - seen < TimeSpan.FromSeconds(6);
    public string Status => !Connected ? "Waiting for Forge browser" : last == null ? "Connected • waiting for a match"
        : $"Live   •   {game.Records} updates   •   {game.Unmapped} cards awaiting lookup";

    public BrowserBridge(string origin, string path, string player)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var url) || url.Scheme != "http" ||
            (url.Host != "localhost" && url.Host != "127.0.0.1") || url.UserInfo.Length != 0)
            throw new InvalidDataException("Use the local Forge URL, for example http://localhost:36743");
        port = url.Port;
        this.player = player;
        server.Prefixes.Add(endpoint);
        try
        {
            server.Start();
            output = new CoachOutput(path);
            listener = Listen();
        }
        catch { server.Close(); throw; }
    }

    async Task Listen()
    {
        while (server.IsListening)
        {
            try
            {
                var ctx = await server.GetContextAsync().ConfigureAwait(false);
                using var response = ctx.Response;
                var request = ctx.Request;
                string? origin = request.Headers["Origin"];
                if (!Uri.TryCreate(origin,UriKind.Absolute,out var uri) || uri.Scheme != "http" ||
                    uri.Port != port || uri.Host is not ("localhost" or "127.0.0.1") ||
                    request.HttpMethod != "POST" || request.Url?.AbsolutePath != "/forge/" ||
                    request.RemoteEndPoint == null || !IPAddress.IsLoopback(request.RemoteEndPoint.Address))
                {
                    response.StatusCode = 403;
                    continue;
                }
                response.Headers["Access-Control-Allow-Origin"] = origin;
                if (request.ContentLength64 is < 1 or > 4194304)
                {
                    response.StatusCode = 413;
                    continue;
                }
                try
                {
                    byte[] data = new byte[request.ContentLength64];
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
                    timeout.CancelAfter(3000);
                    try { await request.InputStream.ReadExactlyAsync(data, timeout.Token).ConfigureAwait(false); }
                    catch (IOException)
                    {
                        Error = "Browser disconnected during an update. Waiting for the next snapshot.";
                        response.StatusCode = 400;
                        continue;
                    }
                    var state = JsonSerializer.Deserialize<BrowserState>(data, options);
                    if (state == null || !Guid.TryParse(state.Session, out _)) throw new InvalidDataException("Invalid web session.");
                    if (Connected && last != null && session != state.Session && !state.Waiting)
                    {
                        response.StatusCode = 409;
                        Error = "Multiple Forge tabs detected. Keep one game tab open.";
                        continue;
                    }
                    if (state.Waiting && session != null && session != state.Session && Connected && last != null) continue;
                    if (session == state.Session && !state.Waiting && state.Seq < lastAccepted)
                    {
                        response.StatusCode = 409;
                        continue;
                    }
                    if (session != state.Session) lastAccepted = long.MinValue;
                    if (!Connected || state.Waiting) last = null;
                    session = state.Session;
                    seen = DateTime.UtcNow;
                    Error = null;
                    if (state.Waiting) { last = null; session = null; }
                    else
                    {
                        string payload = Encoding.UTF8.GetString(data);
                        if (Interlocked.Exchange(ref refresh,0) != 0 || last != payload)
                        {
                            if (game.Convert(state, player) is string record) output.Append(record);
                            lastAccepted = state.Seq;
                            last = payload;
                        }
                    }
                    response.StatusCode = 204;
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or OverflowException or OperationCanceledException)
                {
                    Error = $"Could not read Forge state. {ex.Message}";
                    response.StatusCode = 400;
                }
            }
            catch (Exception) when (!server.IsListening) { return; }
            catch (HttpListenerException ex) { Error = ex.Message; }
            catch (Exception ex) { Error = ex.Message; throw; }
        }
    }

    public void Check()
    {
        if (listener.IsCompleted) listener.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        shutdown.Cancel();
        server.Close();
        try { listener.GetAwaiter().GetResult(); }
        finally { shutdown.Dispose(); output.Dispose(); }
    }
}
