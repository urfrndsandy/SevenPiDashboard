// 7Pi chat diagnostics: signs in and connects to the chat hub exactly like the dashboard does,
// then reports what the server says about presence. The password is typed by the person running
// it and is never written to the log.
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;

const string ChatCertificateSha256Pin = "BA1CBD6276577FB3C391AC8CBA006D3047766694A5C5441B9CC1F2F59B3F461C";
const string PinnedHost = "10.10.1.153";
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var baseUri = new Uri(Environment.GetEnvironmentVariable("SEVENPI_CHAT_SERVICE_URL") ?? "https://10.10.1.153:5443/");
var logPath = Path.Combine(AppContext.BaseDirectory, $"chat-diagnostics-{Environment.MachineName}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
var log = new StreamWriter(logPath) { AutoFlush = true };

void Log(string message)
{
    var line = $"{DateTime.Now:HH:mm:ss.fff}  {message}";
    Console.WriteLine(line);
    log.WriteLine(line);
}

Log($"Machine {Environment.MachineName}, service {baseUri}");
Console.Write("Employee email / ID / name: ");
var userName = Console.ReadLine()?.Trim() ?? string.Empty;
Console.Write("Password: ");
var password = ReadPassword();
Log($"Signing in as '{userName}'");

using var http = new HttpClient(CreatePinnedHandler()) { BaseAddress = baseUri, Timeout = TimeSpan.FromSeconds(15) };
HubConnection? hub = null;
try
{
    Log("1. Health: " + await http.GetStringAsync("health"));

    using var loginResponse = await http.PostAsJsonAsync("api/auth/login", new { userName, password }, jsonOptions);
    var loginBody = await loginResponse.Content.ReadAsStringAsync();
    if (!loginResponse.IsSuccessStatusCode)
    {
        Log($"2. LOGIN FAILED: HTTP {(int)loginResponse.StatusCode} {loginBody}");
        return Finish(1);
    }

    using var loginJson = JsonDocument.Parse(loginBody);
    var token = loginJson.RootElement.GetProperty("accessToken").GetString()!;
    var me = loginJson.RootElement.GetProperty("user");
    var myId = me.GetProperty("employeeId").GetString();
    Log($"2. Login OK. Server says I am employeeId='{myId}' ({me.GetProperty("displayName").GetString()})");
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    await LogOnlineUsers("3. Before hub connect, server reports online");

    var hubUri = new Uri(baseUri, "hubs/chat");
    var snapshot = new TaskCompletionSource<string[]>();
    hub = new HubConnectionBuilder()
        .WithUrl(hubUri, options =>
        {
            options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            options.HttpMessageHandlerFactory = _ => CreatePinnedHandler();
            options.WebSocketConfiguration = socketOptions =>
                socketOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                    ValidatePin(hubUri.Host, certificate, errors, "websocket");
        })
        .WithAutomaticReconnect(new[] { TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) })
        .Build();
    hub.On<string[]>("PresenceSnapshot", ids =>
    {
        Log($"   <- PresenceSnapshot: {ids.Length} online [{string.Join(", ", ids)}]; includes me: {ids.Contains(myId)}");
        snapshot.TrySetResult(ids);
    });
    hub.On<string, bool>("PresenceChanged", (id, online) => Log($"   <- PresenceChanged: {id} -> {(online ? "online" : "offline")}"));
    hub.Reconnecting += error => { Log("   !! Hub reconnecting: " + error); return Task.CompletedTask; };
    hub.Reconnected += id => { Log("   Hub reconnected, connection " + id); return Task.CompletedTask; };
    hub.Closed += error => { Log("   !! Hub CLOSED: " + (error?.ToString() ?? "(no error)")); return Task.CompletedTask; };

    Log("4. Connecting to hub " + hubUri);
    await hub.StartAsync();
    Log($"   StartAsync completed. State={hub.State}, ConnectionId={hub.ConnectionId}");

    var gotSnapshot = await Task.WhenAny(snapshot.Task, Task.Delay(TimeSpan.FromSeconds(10))) == snapshot.Task;
    if (!gotSnapshot)
    {
        Log("   !! No PresenceSnapshot within 10 seconds (server did not finish registering this connection).");
    }

    Log($"5. Hub state after connect: {hub.State}");
    await LogOnlineUsers("6. After hub connect, server reports online (excluding me)");

    Log("7. Watching for 30 seconds. Ask a colleague to sign in or out of the dashboard now...");
    for (var i = 0; i < 6; i++)
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        Log($"   state={hub.State}");
    }

    await LogOnlineUsers("8. Final: server reports online");
    try { await http.PostAsync("api/auth/logout", null); } catch { }
    return Finish(0);
}
catch (Exception ex)
{
    Log("FAILED: " + ex);
    return Finish(1);
}

async Task LogOnlineUsers(string label)
{
    try
    {
        var users = await http.GetFromJsonAsync<List<JsonElement>>("api/chat/users?query=", jsonOptions) ?? new();
        var online = users.Where(u => u.GetProperty("isOnline").GetBoolean())
            .Select(u => $"{u.GetProperty("displayName").GetString()} ({u.GetProperty("employeeId").GetString()})")
            .ToList();
        Log($"{label}: {online.Count} of {users.Count} contacts{(online.Count > 0 ? ": " + string.Join(", ", online) : string.Empty)}");
    }
    catch (Exception ex)
    {
        Log($"{label}: could not read contacts: {ex.Message}");
    }
}

int Finish(int code)
{
    if (hub != null)
    {
        try { hub.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5)); } catch { }
    }

    Log("Log saved to " + logPath);
    log.Dispose();
    Console.WriteLine("Press Enter to close.");
    Console.ReadLine();
    return code;
}

HttpClientHandler CreatePinnedHandler() => new()
{
    ServerCertificateCustomValidationCallback = (request, certificate, _, errors) =>
        ValidatePin(request.RequestUri?.Host ?? string.Empty, certificate, errors, "https")
};

bool ValidatePin(string host, X509Certificate? certificate, SslPolicyErrors errors, string channel)
{
    // Same rules as ChatClientService.ValidatePinnedChatCertificate, but logs why a check fails.
    if (certificate == null) { Log($"   !! [{channel}] no server certificate"); return false; }
    if (!string.Equals(host, PinnedHost, StringComparison.OrdinalIgnoreCase)) { Log($"   !! [{channel}] host '{host}' is not {PinnedHost}"); return false; }
    if ((errors & (SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable)) != 0)
    {
        Log($"   !! [{channel}] certificate policy errors: {errors}");
        return false;
    }

    using var cert2 = new X509Certificate2(certificate);
    var pin = Convert.ToHexString(SHA256.HashData(cert2.RawData));
    var ok = pin.Equals(ChatCertificateSha256Pin, StringComparison.OrdinalIgnoreCase)
        && cert2.NotBefore.ToUniversalTime() <= DateTime.UtcNow && cert2.NotAfter.ToUniversalTime() > DateTime.UtcNow;
    if (!ok) Log($"   !! [{channel}] certificate pin/validity mismatch. Got {pin}, valid {cert2.NotBefore:u}..{cert2.NotAfter:u}");
    return ok;
}

static string ReadPassword()
{
    if (Console.IsInputRedirected)
    {
        return Console.ReadLine() ?? string.Empty;
    }

    var chars = new List<char>();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return new string(chars.ToArray()); }
        if (key.Key == ConsoleKey.Backspace) { if (chars.Count > 0) chars.RemoveAt(chars.Count - 1); continue; }
        if (!char.IsControl(key.KeyChar)) chars.Add(key.KeyChar);
    }
}
