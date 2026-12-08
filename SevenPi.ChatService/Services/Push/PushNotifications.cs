using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using MySql.Data.MySqlClient;

namespace SevenPi.ChatService.Services.Push;

// Mobile push notifications through Firebase Cloud Messaging (HTTP v1).
// Payloads are data-only (a type and ids, never message or mail text): the phone fetches the
// content over HTTPS from our own servers, so nothing readable passes through Google.
// Push is off until Push:Fcm:ServiceAccountFile points to the Firebase service-account JSON.
// Keep this file identical (apart from the namespace) in the chat service and the web dashboard.

public sealed class PushOptions
{
    /// <summary>Path to the Firebase service-account JSON (keep it outside the web root, readable only by the service account).</summary>
    public string ServiceAccountFile { get; set; } = string.Empty;
}

public sealed record PushJob(IReadOnlyCollection<string> EmployeeIds, IReadOnlyDictionary<string, string> Data);

/// <summary>Minimal FCM HTTP v1 client: OAuth token from the service account (RS256 JWT), then messages:send.</summary>
public sealed class FcmSender
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly string _serviceAccountFile;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private ServiceAccount? _account;
    private string? _accessToken;
    private DateTimeOffset _accessTokenExpires;

    public FcmSender(string serviceAccountFile, ILogger logger)
    {
        _serviceAccountFile = serviceAccountFile;
        _logger = logger;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_serviceAccountFile) && File.Exists(_serviceAccountFile);

    public enum Result { Sent, TokenInvalid, Failed }

    public async Task<Result> SendAsync(string deviceToken, IReadOnlyDictionary<string, string> data, CancellationToken cancellationToken)
    {
        var account = LoadAccount();
        var accessToken = await GetAccessTokenAsync(account, cancellationToken);
        var body = JsonSerializer.Serialize(new
        {
            message = new
            {
                token = deviceToken,
                data,
                android = new { priority = "HIGH", ttl = "86400s" }
            }
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://fcm.googleapis.com/v1/projects/{account.ProjectId}/messages:send")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode) return Result.Sent;

        var error = await response.Content.ReadAsStringAsync(cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound ||
            error.Contains("UNREGISTERED", StringComparison.Ordinal) ||
            (response.StatusCode == HttpStatusCode.BadRequest && error.Contains("registration token", StringComparison.OrdinalIgnoreCase)))
            return Result.TokenInvalid;

        _logger.LogWarning("FCM send failed with HTTP {Status}.", (int)response.StatusCode);
        return Result.Failed;
    }

    private ServiceAccount LoadAccount()
    {
        if (_account != null) return _account;
        using var document = JsonDocument.Parse(File.ReadAllText(_serviceAccountFile));
        var root = document.RootElement;
        _account = new ServiceAccount(
            root.GetProperty("project_id").GetString() ?? throw new InvalidOperationException("project_id is missing."),
            root.GetProperty("client_email").GetString() ?? throw new InvalidOperationException("client_email is missing."),
            root.GetProperty("private_key").GetString() ?? throw new InvalidOperationException("private_key is missing."),
            root.TryGetProperty("token_uri", out var uri) ? uri.GetString() ?? "https://oauth2.googleapis.com/token" : "https://oauth2.googleapis.com/token");
        return _account;
    }

    private async Task<string> GetAccessTokenAsync(ServiceAccount account, CancellationToken cancellationToken)
    {
        if (_accessToken != null && DateTimeOffset.UtcNow < _accessTokenExpires) return _accessToken;
        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (_accessToken != null && DateTimeOffset.UtcNow < _accessTokenExpires) return _accessToken;

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
            var claims = B64(JsonSerializer.SerializeToUtf8Bytes(new
            {
                iss = account.ClientEmail,
                scope = "https://www.googleapis.com/auth/firebase.messaging",
                aud = account.TokenUri,
                iat = now,
                exp = now + 3600
            }));
            using var rsa = RSA.Create();
            rsa.ImportFromPem(account.PrivateKey);
            var signature = B64(rsa.SignData(Encoding.ASCII.GetBytes(header + "." + claims), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

            using var response = await Http.PostAsync(account.TokenUri, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = header + "." + claims + "." + signature
            }), cancellationToken);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            _accessToken = document.RootElement.GetProperty("access_token").GetString();
            var lifetime = document.RootElement.TryGetProperty("expires_in", out var expires) ? expires.GetInt32() : 3600;
            _accessTokenExpires = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, lifetime - 300));
            return _accessToken ?? throw new InvalidOperationException("No access token returned.");
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private sealed record ServiceAccount(string ProjectId, string ClientEmail, string PrivateKey, string TokenUri);
}

/// <summary>
/// Stores phones' FCM tokens per employee and sends queued pushes in the background, so a chat
/// message or API call never waits for Google. The device table is created on first use; if that
/// fails (e.g. missing CREATE permission) push is simply unavailable and everything else keeps working.
/// </summary>
public sealed class PushNotificationService : BackgroundService
{
    private readonly Func<string> _connectionString;
    private readonly string _table;
    private readonly FcmSender _sender;
    private readonly ILogger<PushNotificationService> _logger;
    private readonly Channel<PushJob> _queue = Channel.CreateBounded<PushJob>(new BoundedChannelOptions(5000) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private volatile bool _schemaReady;

    public PushNotificationService(Func<string> connectionString, string table, string serviceAccountFile, ILogger<PushNotificationService> logger)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(table, "^[A-Za-z0-9_]+$")) throw new ArgumentException("Invalid table name.", nameof(table));
        _connectionString = connectionString;
        _table = table;
        _logger = logger;
        _sender = new FcmSender(serviceAccountFile, logger);
    }

    public bool IsEnabled => _sender.IsConfigured;

    /// <summary>Queues a data-only push to every registered phone of these employees (no-op when push is off).</summary>
    public void Enqueue(IEnumerable<string> employeeIds, IReadOnlyDictionary<string, string> data)
    {
        if (!IsEnabled) return;
        var ids = employeeIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length > 0) _queue.Writer.TryWrite(new PushJob(ids, data));
    }

    public async Task RegisterAsync(string employeeId, string token, string platform, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var connection = new MySqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand($@"
INSERT INTO {_table} (device_token, employee_id, platform, updated_at_utc)
VALUES (@token, @employeeId, @platform, UTC_TIMESTAMP())
ON DUPLICATE KEY UPDATE employee_id = VALUES(employee_id), platform = VALUES(platform), updated_at_utc = UTC_TIMESTAMP();", connection);
        command.Parameters.AddWithValue("@token", token);
        command.Parameters.AddWithValue("@employeeId", employeeId);
        command.Parameters.AddWithValue("@platform", platform);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task UnregisterAsync(string employeeId, string token, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var connection = new MySqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand($"DELETE FROM {_table} WHERE device_token = @token AND employee_id = @employeeId;", connection);
        command.Parameters.AddWithValue("@token", token);
        command.Parameters.AddWithValue("@employeeId", employeeId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                foreach (var token in await LoadTokensAsync(job.EmployeeIds, stoppingToken))
                {
                    var result = await _sender.SendAsync(token, job.Data, stoppingToken);
                    if (result == FcmSender.Result.TokenInvalid) await DeleteTokenAsync(token, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Push notification could not be sent ({ErrorType}).", ex.GetType().Name);
            }
        }
    }

    private async Task<IReadOnlyList<string>> LoadTokensAsync(IReadOnlyCollection<string> employeeIds, CancellationToken cancellationToken)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using var connection = new MySqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken);
        var names = employeeIds.Select((_, index) => "@e" + index).ToArray();
        await using var command = new MySqlCommand($"SELECT device_token FROM {_table} WHERE employee_id IN ({string.Join(",", names)});", connection);
        var i = 0;
        foreach (var id in employeeIds) command.Parameters.AddWithValue("@e" + i++, id);
        var tokens = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) tokens.Add(reader.GetString(0));
        return tokens;
    }

    private async Task DeleteTokenAsync(string token, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand($"DELETE FROM {_table} WHERE device_token = @token;", connection);
        command.Parameters.AddWithValue("@token", token);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady) return;
        await _schemaLock.WaitAsync(cancellationToken);
        try
        {
            if (_schemaReady) return;
            await using var connection = new MySqlConnection(_connectionString());
            await connection.OpenAsync(cancellationToken);
            await using var command = new MySqlCommand($@"
CREATE TABLE IF NOT EXISTS {_table} (
    device_token VARCHAR(512) NOT NULL,
    employee_id VARCHAR(64) NOT NULL,
    platform VARCHAR(16) NOT NULL,
    updated_at_utc DATETIME NOT NULL,
    PRIMARY KEY (device_token),
    INDEX ix_{_table}_employee (employee_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;", connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
            _schemaReady = true;
        }
        finally
        {
            _schemaLock.Release();
        }
    }
}
