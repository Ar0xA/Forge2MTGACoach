using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

enum ForgeHealth { Offline, NeedsGameLink, Online }

static class DesktopBrowser
{
    static readonly HttpClient client = new(new HttpClientHandler
        { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(2) };

    public static Uri Address(string value)
    {
        if (!Uri.TryCreate(value,UriKind.Absolute,out var url) || url.Scheme != "http" ||
            url.Host is not ("localhost" or "127.0.0.1") || url.UserInfo.Length != 0)
            throw new InvalidDataException("Enter the full HTTP address of your local Forge web game.");
        return url;
    }

    public static async Task<ForgeHealth> Online(string address, CancellationToken token)
    {
        try
        {
            var url = Address(address);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead,token);
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.Forbidden) return ForgeHealth.Offline;
            using var stream = await response.Content.ReadAsStreamAsync(token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(1500);
            byte[] prefix = new byte[8192];
            int count = await stream.ReadAtLeastAsync(prefix, prefix.Length, false, timeout.Token);
            if (!Encoding.UTF8.GetString(prefix,0,count).Contains("<title>Forge</title>",StringComparison.OrdinalIgnoreCase))
                return ForgeHealth.Offline;
            return response.IsSuccessStatusCode ? ForgeHealth.Online : ForgeHealth.NeedsGameLink;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { return ForgeHealth.Offline; }
    }

    static string Firefox()
    {
        if (OperatingSystem.IsLinux()) return "firefox";
        if (OperatingSystem.IsMacOS()) return "/Applications/Firefox.app/Contents/MacOS/firefox";
        foreach (var dir in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                     Environment.SpecialFolder.LocalApplicationData })
        {
            var path = Path.Combine(Environment.GetFolderPath(dir),"Mozilla Firefox","firefox.exe");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("Install Firefox to open Forge.");
    }

    // Only the dedicated profile and the tab created on launch receive the script.
    public static async Task<Process> Open(string address, CancellationToken cancellation)
    {
        var url = Address(address);
        var health = await Online(address,cancellation);
        if (health == ForgeHealth.NeedsGameLink)
            throw new IOException("Paste the complete link from your Forge web server, including its access token.");
        if (health == ForgeHealth.Offline)
            throw new IOException("Forge Web is offline. Start it and check the port.");
        using var resource = typeof(DesktopBrowser).Assembly.GetManifestResourceStream("ForgeBridge.js")
            ?? throw new IOException("Missing embedded Forge bridge.");
        using var reader = new StreamReader(resource);
        string script = await reader.ReadToEndAsync(cancellation);
        var profile = Directory.CreateTempSubdirectory("Forge2MTGACoach-");
        var info = new ProcessStartInfo(Firefox()) { UseShellExecute = false };
        foreach (var arg in new[] { "--no-remote","--profile",profile.FullName,"--remote-debugging-port","0","about:blank" })
            info.ArgumentList.Add(arg);
        Process? browser = null;
        try
        {
            browser = Process.Start(info) ?? throw new IOException("Firefox did not start.");
            _ = CleanProfile(browser,profile);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            var token = limit.Token;
            var endpoint = Path.Combine(profile.FullName,"WebDriverBiDiServer.json");
            int port = 0;
            while (port == 0)
            {
                if (browser.HasExited) throw new IOException($"Firefox exited with code {browser.ExitCode}.");
                await Task.Delay(100,token);
                try
                {
                    if (!File.Exists(endpoint)) continue;
                    using var data = JsonDocument.Parse(await File.ReadAllTextAsync(endpoint,token));
                    port = data.RootElement.GetProperty("ws_port").GetInt32();
                }
                catch (IOException) { }
                catch (JsonException) { }
            }

            using var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/session"),token);
            int next = 0;
            async Task<JsonElement> Command(string method, object args)
            {
                int id = ++next;
                var command = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = args });
                await socket.SendAsync(command,WebSocketMessageType.Text,true,token);
                byte[] buffer = new byte[8192];
                while (true)
                {
                    using var reply = new MemoryStream();
                    WebSocketReceiveResult part;
                    do
                    {
                        part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer),token);
                        if (part.MessageType == WebSocketMessageType.Close) throw new IOException("Firefox closed during startup.");
                        reply.Write(buffer,0,part.Count);
                    } while (!part.EndOfMessage);
                    using var response = JsonDocument.Parse(reply.ToArray());
                    var root = response.RootElement;
                    if (!root.TryGetProperty("id",out var key) || key.GetInt32() != id) continue;
                    if (root.TryGetProperty("error",out var error)) throw new IOException($"Firefox {method} failed. {error}");
                    return root.GetProperty("result").Clone();
                }
            }

            await Command("session.new",new { capabilities = new { } });
            var tree = await Command("browsingContext.getTree",new { maxDepth = 0 });
            string tab = tree.GetProperty("contexts")[0].GetProperty("context").GetString()!;
            string expectedOrigin = JsonSerializer.Serialize(url.GetLeftPart(UriPartial.Authority));
            string preload = "() => { if (location.origin !== " + expectedOrigin + ") return;\n" + script + "\n}";
            await Command("script.addPreloadScript",new { functionDeclaration = preload, contexts = new[] { tab } });
            await Command("browsingContext.navigate",new { context = tab, url = url.AbsoluteUri, wait = "interactive" });
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"Ready",token);
            return browser;
        }
        catch
        {
            if (browser == null) profile.Delete(true);
            else if (!browser.HasExited) browser.Kill(entireProcessTree:true);
            throw;
        }
    }

    static async Task CleanProfile(Process process,DirectoryInfo profile)
    {
        try
        {
            await process.WaitForExitAsync();
            profile.Delete(true);
        }
        catch (Exception ex) { Console.Error.WriteLine($"Firefox profile cleanup failed. {ex.Message}"); }
    }
}
