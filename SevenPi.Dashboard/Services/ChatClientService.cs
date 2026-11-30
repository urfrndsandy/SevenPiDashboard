using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net.Http.Headers;
using System.IO;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using SevenPi.Dashboard.Models;

namespace SevenPi.Dashboard.Services;

public sealed class ChatClientService : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string ChatCertificateSha256Pin = "BA1CBD6276577FB3C391AC8CBA006D3047766694A5C5441B9CC1F2F59B3F461C";
    private readonly HttpClient _httpClient;
    // Separate client for file transfers: the normal one gives up after 15 seconds.
    private readonly HttpClient _transferClient;
    private readonly SemaphoreSlim _hubStartLock = new(1, 1);
    private readonly SemaphoreSlim _hubInvokeLock = new(1, 1);
    private HubConnection? _hubConnection;
    private CancellationTokenSource? _hubMonitorCancellation;
    private Task? _hubMonitorTask;
    private string? _accessToken;
    private string? _loginUserName;
    private string? _loginPassword;
    private Exception? _lastHubFailure;
    private readonly object _presenceSync = new();
    private readonly HashSet<string> _onlineEmployeeIds = new(StringComparer.Ordinal);

    public ChatClientService()
    {
        var serviceUrl = Environment.GetEnvironmentVariable("SEVENPI_CHAT_SERVICE_URL");
        var baseUri = Uri.TryCreate(serviceUrl, UriKind.Absolute, out var configuredUri)
            ? configuredUri
            : new Uri("https://10.10.1.153:5443/");
        if (!baseUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The 7Pi Chat Service URL must use HTTPS.");
        }

        var handler = CreatePinnedHandler();
        _httpClient = new HttpClient(handler) { BaseAddress = baseUri, Timeout = TimeSpan.FromSeconds(15) };
        _transferClient = new HttpClient(CreatePinnedHandler()) { BaseAddress = baseUri, Timeout = TimeSpan.FromMinutes(10) };
    }

    public ChatUser? CurrentUser { get; private set; }
    public bool IsConnected => _hubConnection?.State == HubConnectionState.Connected;
    public bool IsUserOnline(string employeeId)
    {
        lock (_presenceSync)
        {
            return _onlineEmployeeIds.Contains(employeeId);
        }
    }

    public Task EnsureConnectedAsync(CancellationToken cancellationToken = default) => EnsureHubConnectedAsync(cancellationToken);

    public event Action<ChatMessage>? MessageReceived;
    public event Action<string>? ConversationChanged;
    public event Action<string, bool>? PresenceChanged;
    public event Action<IReadOnlyList<string>>? PresenceSnapshot;
    public event Action<ChatTyping>? TypingChanged;
    public event Action<ChatTyping>? TypingStopped;
    public event Action<ChatReadReceipt>? ReadReceipt;
    public event Action<ChatDeliveryReceipt>? DeliveryReceipt;
    public event Action<ChatBuzz>? BuzzReceived;
    public event Action<string?>? ConnectionStateChanged;

    public async Task AuthenticateAsync(string userName, string password, CancellationToken cancellationToken = default)
    {
        await LogoutAsync(cancellationToken);
        _loginUserName = userName;
        _loginPassword = password;
        try
        {
            await AuthenticateCoreAsync(userName, password, cancellationToken);
        }
        catch (Exception ex) when (ex is ChatSignInRejectedException || (ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            // Wrong password, disabled account, or caller gave up: do not retry in the background.
            await LogoutAsync(CancellationToken.None);
            throw;
        }
        catch
        {
            // The service is unreachable or still starting. Keep the credentials and let the
            // monitor keep signing in, so this user still shows up online once chat is back.
            StartHubMonitor();
            throw;
        }

        StartHubMonitor();
    }

    private async Task AuthenticateCoreAsync(string userName, string password, CancellationToken cancellationToken)
    {
        var response = await _httpClient.PostAsJsonAsync("api/auth/login", new { userName, password }, JsonOptions, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var error = await CreateApiExceptionAsync(response, "Chat sign-in failed.", cancellationToken);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Forbidden)
            {
                throw new ChatSignInRejectedException(
                    response.StatusCode == System.Net.HttpStatusCode.Unauthorized ? "The chat service did not accept your sign-in." : error.Message,
                    error);
            }

            throw error;
        }

        var login = await response.Content.ReadFromJsonAsync<ChatLoginResponse>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The chat service returned an empty sign-in response.");
        _accessToken = login.AccessToken;
        CurrentUser = login.User;
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        await ConnectHubAsync(cancellationToken);
    }

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        var monitorCancellation = _hubMonitorCancellation;
        var monitorTask = _hubMonitorTask;
        _hubMonitorCancellation = null;
        _hubMonitorTask = null;
        monitorCancellation?.Cancel();
        if (monitorTask != null)
        {
            try
            {
                await monitorTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        monitorCancellation?.Dispose();
        if (!string.IsNullOrWhiteSpace(_accessToken))
        {
            try
            {
                await _httpClient.PostAsync("api/auth/logout", null, cancellationToken);
            }
            catch
            {
            }
        }

        if (_hubConnection != null)
        {
            await _hubConnection.DisposeAsync();
            _hubConnection = null;
        }

        _accessToken = null;
        CurrentUser = null;
        _httpClient.DefaultRequestHeaders.Authorization = null;
        _loginUserName = null;
        _loginPassword = null;
        _lastHubFailure = null;
        lock (_presenceSync)
        {
            _onlineEmployeeIds.Clear();
        }
    }

    public async Task<IReadOnlyList<ChatConversation>> GetConversationsAsync(CancellationToken cancellationToken = default)
    {
        return await GetAsync<List<ChatConversation>>("api/chat/conversations", cancellationToken);
    }

    public async Task<IReadOnlyList<ChatUser>> SearchUsersAsync(string query, CancellationToken cancellationToken = default)
    {
        var path = "api/chat/users?query=" + Uri.EscapeDataString(query ?? string.Empty);
        return await GetAsync<List<ChatUser>>(path, cancellationToken);
    }

    public async Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(string conversationId, long? beforeMessageId = null, CancellationToken cancellationToken = default)
    {
        var path = $"api/chat/conversations/{Uri.EscapeDataString(conversationId)}/messages";
        if (beforeMessageId.HasValue)
        {
            path += "?beforeMessageId=" + beforeMessageId.Value;
        }

        return await GetAsync<List<ChatMessage>>(path, cancellationToken);
    }

    public async Task<string> CreateConversationAsync(bool isGroup, string? title, IReadOnlyList<string> memberIds, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsJsonAsync(
            "api/chat/conversations",
            new CreateChatConversation(isGroup, title, memberIds),
            JsonOptions,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, "Could not create the conversation.", cancellationToken);
        }

        var created = await response.Content.ReadFromJsonAsync<ChatCreatedConversation>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The chat service returned an empty conversation response.");
        return created.ConversationId;
    }

    public async Task<ChatReadReceipt> MarkReadAsync(string conversationId, long messageId, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.PostAsJsonAsync(
            $"api/chat/conversations/{Uri.EscapeDataString(conversationId)}/read",
            new { lastMessageId = messageId },
            JsonOptions,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, "Could not update the read status.", cancellationToken);
        }

        return await response.Content.ReadFromJsonAsync<ChatReadReceipt>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The chat service returned an empty read status.");
    }

    /// <summary>Uploads a file (or screenshot) with an optional caption as a new chat message.</summary>
    public async Task<ChatMessage> SendAttachmentAsync(
        string conversationId,
        string fileName,
        byte[] content,
        string contentType,
        string? caption,
        CancellationToken cancellationToken = default)
    {
        using var form = new MultipartFormDataContent();
        var filePart = new ByteArrayContent(content);
        filePart.Headers.ContentType = MediaTypeHeaderValue.TryParse(contentType, out var parsedType)
            ? parsedType
            : new MediaTypeHeaderValue("application/octet-stream");
        form.Add(filePart, "file", fileName);
        form.Add(new StringContent(caption ?? string.Empty), "caption");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/chat/conversations/{Uri.EscapeDataString(conversationId)}/attachments")
        {
            Content = form
        };
        using var response = await SendTransferAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, "Could not send the file.", cancellationToken);
        }

        return await response.Content.ReadFromJsonAsync<ChatMessage>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The chat service returned an empty response.");
    }

    public async Task<byte[]> DownloadAttachmentAsync(string attachmentId, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/chat/attachments/{Uri.EscapeDataString(attachmentId)}");
        using var response = await SendTransferAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, "Could not download the file.", cancellationToken);
        }

        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    private Task<HttpResponseMessage> SendTransferAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = _accessToken ?? throw new InvalidOperationException("Chat is not signed in yet. Try again in a moment.");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _transferClient.SendAsync(request, cancellationToken);
    }

    public Task SendMessageAsync(string conversationId, string body, CancellationToken cancellationToken = default) =>
        InvokeHubAsync("SendMessage", cancellationToken, conversationId, body);

    public Task StartTypingAsync(string conversationId, CancellationToken cancellationToken = default) =>
        InvokeHubAsync("StartTyping", cancellationToken, conversationId);

    /// <summary>Pops this chat up on the other members' screens (with a shake and a sound).</summary>
    public async Task<ChatBuzzResult> BuzzAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        ChatBuzzResult? result = null;
        await InvokeHubCoreAsync(async connection =>
            result = await connection.InvokeAsync<ChatBuzzResult>("Buzz", conversationId, cancellationToken), cancellationToken);
        return result ?? new ChatBuzzResult(0, 0);
    }

    public Task StopTypingAsync(string conversationId, CancellationToken cancellationToken = default) =>
        InvokeHubAsync("StopTyping", cancellationToken, conversationId);

    public async ValueTask DisposeAsync()
    {
        await LogoutAsync();
        _httpClient.Dispose();
        _transferClient.Dispose();
    }

    private async Task ConnectHubAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_accessToken))
        {
            throw new InvalidOperationException("Chat sign-in did not return an access token.");
        }

        var hubUri = new Uri(_httpClient.BaseAddress!, "hubs/chat");
        _hubConnection = BuildHubConnection(hubUri);
        await _hubConnection.StartAsync(cancellationToken);
        ConnectionStateChanged?.Invoke(null);
    }

    private HubConnection BuildHubConnection(Uri hubUri)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(hubUri, options =>
            {
                options.AccessTokenProvider = () => Task.FromResult<string?>(_accessToken);
                options.HttpMessageHandlerFactory = _ => CreatePinnedHandler();
                options.WebSocketConfiguration = socketOptions =>
                    socketOptions.RemoteCertificateValidationCallback = (_, certificate, _, policyErrors) =>
                        ValidatePinnedChatCertificate(hubUri.Host, certificate, policyErrors);
            })
            .WithAutomaticReconnect(new[] { TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) })
            .Build();

        connection.On<ChatMessage>("MessageReceived", message => MessageReceived?.Invoke(message));
        connection.On<string>("ConversationChanged", id => ConversationChanged?.Invoke(id));
        connection.On<string, bool>("PresenceChanged", (id, online) =>
        {
            lock (_presenceSync)
            {
                if (online)
                {
                    _onlineEmployeeIds.Add(id);
                }
                else
                {
                    _onlineEmployeeIds.Remove(id);
                }
            }

            PresenceChanged?.Invoke(id, online);
        });
        connection.On<string[]>("PresenceSnapshot", ids =>
        {
            lock (_presenceSync)
            {
                _onlineEmployeeIds.Clear();
                foreach (var id in ids)
                {
                    _onlineEmployeeIds.Add(id);
                }
            }

            PresenceSnapshot?.Invoke(ids);
        });
        connection.On<ChatTyping>("TypingChanged", typing => TypingChanged?.Invoke(typing));
        connection.On<ChatTyping>("TypingStopped", typing => TypingStopped?.Invoke(typing));
        connection.On<ChatReadReceipt>("ReadReceipt", receipt => ReadReceipt?.Invoke(receipt));
        connection.On<ChatDeliveryReceipt>("DeliveryReceipt", receipt => DeliveryReceipt?.Invoke(receipt));
        connection.On<ChatBuzz>("Buzz", buzz => BuzzReceived?.Invoke(buzz));
        connection.Reconnecting += error =>
        {
            ConnectionStateChanged?.Invoke("Reconnecting to chat…");
            return Task.CompletedTask;
        };
        connection.Reconnected += connectionId =>
        {
            ConnectionStateChanged?.Invoke(null);
            return Task.CompletedTask;
        };
        connection.Closed += error =>
        {
            _lastHubFailure = error;
            ConnectionStateChanged?.Invoke("Chat connection closed. Reconnecting…");
            return Task.CompletedTask;
        };
        return connection;
    }

    private void StartHubMonitor()
    {
        _hubMonitorCancellation?.Cancel();
        _hubMonitorCancellation?.Dispose();
        _hubMonitorCancellation = new CancellationTokenSource();
        _hubMonitorTask = MonitorHubConnectionAsync(_hubMonitorCancellation.Token);
    }

    private async Task MonitorHubConnectionAsync(CancellationToken cancellationToken)
    {
        // Runs for as long as the user is signed in to the dashboard. It must never stop just
        // because one reconnect or re-sign-in failed (for example while the chat service restarts),
        // otherwise this user silently drops out of everyone's online list.
        var consecutiveFailures = 0;
        while (true)
        {
            await Task.Delay(RetryDelay(consecutiveFailures), cancellationToken);
            if (string.IsNullOrWhiteSpace(_loginUserName) || string.IsNullOrEmpty(_loginPassword))
            {
                return;
            }

            try
            {
                if (string.IsNullOrWhiteSpace(_accessToken) || _hubConnection == null || CurrentUser == null)
                {
                    await RefreshExpiredSessionAsync(cancellationToken);
                }
                else if (!IsConnected)
                {
                    try
                    {
                        await EnsureHubConnectedAsync(cancellationToken);
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested
                        && (IsAuthenticationFailure(ex) || IsAuthenticationFailure(_lastHubFailure)))
                    {
                        // The service no longer knows our token (restart or expiry): sign in again.
                        await RefreshExpiredSessionAsync(cancellationToken);
                    }
                }

                consecutiveFailures = 0;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (ChatSignInRejectedException ex)
            {
                // Password changed or account disabled. Retrying would only trip the login lockout.
                CurrentUser = null;
                ConnectionStateChanged?.Invoke("Chat sign-in needs attention: " + ex.Message + " Sign out and back in.");
                return;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                ConnectionStateChanged?.Invoke("Reconnecting to chat… " + ex.Message);
            }
        }
    }

    private static TimeSpan RetryDelay(int consecutiveFailures) => consecutiveFailures switch
    {
        0 => TimeSpan.FromSeconds(5),
        1 => TimeSpan.FromSeconds(5),
        2 => TimeSpan.FromSeconds(10),
        3 => TimeSpan.FromSeconds(20),
        4 => TimeSpan.FromSeconds(30),
        _ => TimeSpan.FromSeconds(60)
    };

    private Task InvokeHubAsync(string methodName, CancellationToken cancellationToken, params object?[] arguments)
    {
        return InvokeHubCoreAsync(Invoke, cancellationToken);

        Task Invoke(HubConnection target) => methodName switch
        {
            "SendMessage" => target.InvokeAsync(methodName, (string)arguments[0]!, (string)arguments[1]!, cancellationToken),
            "StartTyping" or "StopTyping" => target.InvokeAsync(methodName, (string)arguments[0]!, cancellationToken),
            _ => throw new InvalidOperationException($"Unsupported chat hub method: {methodName}.")
        };
    }

    private async Task InvokeHubCoreAsync(Func<HubConnection, Task> invoke, CancellationToken cancellationToken)
    {
        await _hubInvokeLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureHubConnectedAsync(cancellationToken);
            var connection = _hubConnection ?? throw new InvalidOperationException("The chat connection is not available.");
            try
            {
                await invoke(connection);
            }
            catch (InvalidOperationException ex) when (IsInactiveConnectionError(ex))
            {
                await RecreateHubConnectionAsync(cancellationToken);
                var recoveredConnection = _hubConnection ?? throw new InvalidOperationException("The chat connection could not be restored.");
                await invoke(recoveredConnection);
            }
        }
        finally
        {
            _hubInvokeLock.Release();
        }
    }

    private async Task RecreateHubConnectionAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_accessToken))
        {
            throw new InvalidOperationException("Chat sign-in expired. Sign in again.");
        }

        await _hubStartLock.WaitAsync(cancellationToken);
        try
        {
            var oldConnection = _hubConnection;
            _hubConnection = null;
            if (oldConnection != null)
            {
                await oldConnection.DisposeAsync();
            }

            var hubUri = new Uri(_httpClient.BaseAddress!, "hubs/chat");
            var recoveredConnection = BuildHubConnection(hubUri);
            _hubConnection = recoveredConnection;
            await recoveredConnection.StartAsync(cancellationToken);
            ConnectionStateChanged?.Invoke(null);
        }
        finally
        {
            _hubStartLock.Release();
        }
    }

    private static bool IsInactiveConnectionError(InvalidOperationException exception) =>
        exception.Message.Contains("InvokeCoreAsync", StringComparison.OrdinalIgnoreCase)
        || exception.Message.Contains("connection is not active", StringComparison.OrdinalIgnoreCase);

    private async Task RefreshExpiredSessionAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_loginUserName) || string.IsNullOrEmpty(_loginPassword))
        {
            throw new InvalidOperationException("Chat session expired. Sign out and back in.");
        }

        await _hubStartLock.WaitAsync(cancellationToken);
        try
        {
            var oldConnection = _hubConnection;
            _hubConnection = null;
            if (oldConnection != null)
            {
                await oldConnection.DisposeAsync();
            }

            _accessToken = null;
            _httpClient.DefaultRequestHeaders.Authorization = null;
            _lastHubFailure = null;
            await AuthenticateCoreAsync(_loginUserName, _loginPassword, cancellationToken);
            ConnectionStateChanged?.Invoke(null);
        }
        finally
        {
            _hubStartLock.Release();
        }
    }

    private static bool IsAuthenticationFailure(Exception? exception)
    {
        var message = exception?.ToString() ?? string.Empty;
        return message.Contains("401", StringComparison.Ordinal)
            || message.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase)
            || message.Contains("session has expired", StringComparison.OrdinalIgnoreCase);
    }

    private async Task EnsureHubConnectedAsync(CancellationToken cancellationToken)
    {
        var connection = _hubConnection ?? throw new InvalidOperationException("The chat connection is not available. Sign in to chat again.");
        await _hubStartLock.WaitAsync(cancellationToken);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            Exception? lastError = null;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (connection.State == HubConnectionState.Connected)
                {
                    return;
                }

                if (connection.State == HubConnectionState.Disconnected)
                {
                    try
                    {
                        await connection.StartAsync(cancellationToken);
                        ConnectionStateChanged?.Invoke(null);
                        return;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                    }
                }

                ConnectionStateChanged?.Invoke("Reconnecting to chat…");
                await Task.Delay(TimeSpan.FromMilliseconds(350), cancellationToken);
            }

            throw new InvalidOperationException("The chat connection is still reconnecting. Try again in a moment.", lastError);
        }
        finally
        {
            _hubStartLock.Release();
        }
    }

    private static HttpClientHandler CreatePinnedHandler() => new()
    {
        ServerCertificateCustomValidationCallback = (request, certificate, _, policyErrors) =>
            ValidatePinnedChatCertificate(request.RequestUri?.Host ?? string.Empty, certificate, policyErrors)
    };

    private static bool ValidatePinnedChatCertificate(string host, X509Certificate? certificate, SslPolicyErrors policyErrors)
    {
        if (certificate == null
            || !string.Equals(host, "10.10.1.153", StringComparison.OrdinalIgnoreCase)
            || (policyErrors & (SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable)) != 0)
        {
            return false;
        }

        var certificate2 = certificate as X509Certificate2;
        var ownsCertificate = certificate2 == null;
        try
        {
            certificate2 ??= new X509Certificate2(certificate);
            if (certificate2.NotBefore.ToUniversalTime() > DateTime.UtcNow || certificate2.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
            {
                return false;
            }

            var expectedPin = Convert.FromHexString(ChatCertificateSha256Pin);
            var actualPin = SHA256.HashData(certificate2.RawData);
            return CryptographicOperations.FixedTimeEquals(expectedPin, actualPin);
        }
        catch (CryptographicException)
        {
            return false;
        }
        finally
        {
            if (ownsCertificate)
            {
                certificate2?.Dispose();
            }
        }
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(path, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, "The chat service request failed.", cancellationToken);
        }

        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The chat service returned an empty response.");
    }

    private static async Task<Exception> CreateApiExceptionAsync(HttpResponseMessage response, string fallback, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<ApiError>(JsonOptions, cancellationToken);
            if (!string.IsNullOrWhiteSpace(body?.Message))
            {
                return new InvalidOperationException(body.Message);
            }
        }
        catch
        {
        }

        return new HttpRequestException(fallback + " HTTP " + (int)response.StatusCode + ".");
    }

    private sealed record ApiError(string Message);
}

/// <summary>The chat service refused the credentials (as opposed to being unreachable).</summary>
public sealed class ChatSignInRejectedException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);
