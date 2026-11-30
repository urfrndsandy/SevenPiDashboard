using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Hosting.WindowsServices;
using SevenPi.ChatService.Hubs;
using SevenPi.ChatService.Models;
using SevenPi.ChatService.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService(options => options.ServiceName = "SevenPi Chat Service");

var chatPort = int.TryParse(Environment.GetEnvironmentVariable("SEVENPI_CHAT_PORT"), out var configuredPort)
    ? Math.Clamp(configuredPort, 1024, 65535)
    : 5443;
var certificatePath = Environment.GetEnvironmentVariable("SEVENPI_CHAT_TLS_CERTIFICATE");
var certificatePassword = Environment.GetEnvironmentVariable("SEVENPI_CHAT_TLS_PASSWORD");
var certificateThumbprint = Environment.GetEnvironmentVariable("SEVENPI_CHAT_TLS_THUMBPRINT");
if (!string.IsNullOrWhiteSpace(certificatePath) && !File.Exists(certificatePath))
{
    throw new FileNotFoundException("The configured chat service TLS certificate was not found.", certificatePath);
}

if (!builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(certificatePath) && string.IsNullOrWhiteSpace(certificateThumbprint))
{
    throw new InvalidOperationException("Set SEVENPI_CHAT_TLS_THUMBPRINT or SEVENPI_CHAT_TLS_CERTIFICATE before starting the production chat service.");
}

builder.WebHost.ConfigureKestrel(options =>
{
    if (string.IsNullOrWhiteSpace(certificatePath) && string.IsNullOrWhiteSpace(certificateThumbprint))
    {
        options.ListenLocalhost(chatPort);
        return;
    }

    X509Certificate2 certificate;
    if (!string.IsNullOrWhiteSpace(certificateThumbprint))
    {
        using var certificateStore = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        certificateStore.Open(OpenFlags.ReadOnly);
        var matches = certificateStore.Certificates.Find(X509FindType.FindByThumbprint, certificateThumbprint.Replace(" ", string.Empty), validOnly: false);
        certificate = matches.Cast<X509Certificate2>().FirstOrDefault(cert =>
                cert.HasPrivateKey && cert.NotBefore <= DateTime.Now && cert.NotAfter > DateTime.Now)
            ?? throw new InvalidOperationException("The current TLS certificate thumbprint was not found in LocalMachine\\My with a private key.");
    }
    else
    {
        certificate = X509CertificateLoader.LoadPkcs12FromFile(
            certificatePath!,
            certificatePassword,
            X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.EphemeralKeySet);
    }

    options.Listen(IPAddress.Any, chatPort, listen => listen.UseHttps(certificate));
});

builder.Services.AddSingleton<ChatConfiguration>();
builder.Services.AddSingleton<ChatPresenceRegistry>();
builder.Services.AddSingleton<ChatSessionStore>();
builder.Services.AddSingleton<ChatStore>();
builder.Services.AddSingleton<EmployeeDirectoryService>();
builder.Services.AddSingleton<ChatSchemaInitializer>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<ChatSchemaInitializer>());
builder.Services.AddSignalR(options => options.MaximumReceiveMessageSize = 32 * 1024);

// Login protection: a per-IP request cap on /api/auth/login, plus a lockout after repeated
// failures for the same IP and user name (see LoginAttemptLimiter).
const string LoginRateLimitPolicy = "login";
builder.Services.AddSingleton(new LoginAttemptLimiter(maxFailures: 5, window: TimeSpan.FromMinutes(15), lockout: TimeSpan.FromMinutes(15)));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { message = "Too many sign-in attempts from this computer. Wait a minute and try again." },
            cancellationToken);
    };
    options.AddPolicy(LoginRateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 20,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
});

var app = builder.Build();
var sessions = app.Services.GetRequiredService<ChatSessionStore>();
var presence = app.Services.GetRequiredService<ChatPresenceRegistry>();
var employees = app.Services.GetRequiredService<EmployeeDirectoryService>();
var store = app.Services.GetRequiredService<ChatStore>();

app.UseRateLimiter();

app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (path.Equals("/health", StringComparison.OrdinalIgnoreCase) || path.Equals("/api/auth/login", StringComparison.OrdinalIgnoreCase))
    {
        await next(context);
        return;
    }

    var token = context.Request.Headers.Authorization.ToString();
    if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
    {
        token = token[7..].Trim();
    }
    else if (path.StartsWithSegments("/hubs/chat"))
    {
        token = context.Request.Query["access_token"].ToString();
    }
    else
    {
        token = string.Empty;
    }

    var identity = sessions.Find(token);
    if (identity == null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { message = "Your chat session has expired. Sign in again." });
        return;
    }

    context.Items["SevenPiEmployee"] = identity;
    await next(context);
});

app.MapGet("/health", (ChatSchemaInitializer schema) => Results.Ok(new
{
    service = "SevenPi Chat Service",
    databaseReady = schema.IsReady,
    onlineUsers = presence.OnlineEmployeeIds().Count,
    deliveryTicks = store.DeliveryTicksEnabled
}));

app.MapPost("/api/auth/login", async (
    HttpContext context,
    ChatLoginRequest request,
    EmployeeDirectoryService directory,
    ChatSessionStore sessionStore,
    LoginAttemptLimiter loginAttempts,
    CancellationToken cancellationToken) =>
{
    if (request == null || string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrEmpty(request.Password))
    {
        return Results.BadRequest(new { message = "Enter your employee email and password." });
    }

    var attemptKey = (context.Connection.RemoteIpAddress?.ToString() ?? "unknown") + "|" + request.UserName.Trim();
    var lockout = loginAttempts.GetRemainingLockout(attemptKey);
    if (lockout > TimeSpan.Zero)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(lockout.TotalMinutes));
        return Results.Json(
            new { message = $"Too many failed sign-in attempts. Try again in {minutes} minute{(minutes == 1 ? string.Empty : "s")}." },
            statusCode: StatusCodes.Status429TooManyRequests);
    }

    var user = await directory.AuthenticateAsync(request.UserName, request.Password, cancellationToken);
    if (user == null)
    {
        loginAttempts.RecordFailure(attemptKey);
        return Results.Unauthorized();
    }

    loginAttempts.Reset(attemptKey);
    return Results.Ok(sessionStore.Create(user));
}).RequireRateLimiting(LoginRateLimitPolicy);

app.MapPost("/api/auth/logout", (HttpContext context, ChatSessionStore sessionStore) =>
{
    var token = context.Request.Headers.Authorization.ToString();
    sessionStore.Revoke(token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? token[7..].Trim() : string.Empty);
    return Results.NoContent();
});

app.MapGet("/api/chat/users", async (HttpContext context, string? query, CancellationToken cancellationToken) =>
{
    var user = CurrentUser(context);
    var results = await employees.SearchAsync(query ?? string.Empty, user.EmployeeId, cancellationToken);
    return Results.Ok(results.Select(employees.ToDto));
});

app.MapGet("/api/chat/conversations", async (HttpContext context, CancellationToken cancellationToken) =>
{
    var user = CurrentUser(context);
    return Results.Ok(await store.GetConversationsAsync(user.EmployeeId, cancellationToken));
});

app.MapPost("/api/chat/conversations", async (
    HttpContext context,
    CreateConversationRequest request,
    IHubContext<ChatHub> hub,
    CancellationToken cancellationToken) =>
{
    var user = CurrentUser(context);
    var requestedIds = (request.MemberEmployeeIds ?? Array.Empty<string>())
        .Where(id => !string.IsNullOrWhiteSpace(id))
        .Select(id => id.Trim())
        .Where(id => !id.Equals(user.EmployeeId, StringComparison.Ordinal))
        .Distinct(StringComparer.Ordinal)
        .ToArray();
    if (request.IsGroup ? requestedIds.Length < 2 || requestedIds.Length > 49 : requestedIds.Length != 1)
    {
        return Results.BadRequest(new { message = request.IsGroup ? "Choose between 2 and 49 people for a group chat." : "Choose one person for a direct chat." });
    }

    var recipients = await employees.LoadByIdsAsync(requestedIds, cancellationToken);
    if (recipients.Count != requestedIds.Length)
    {
        return Results.BadRequest(new { message = "One or more selected employees could not be found." });
    }

    var title = request.IsGroup ? (request.Title ?? string.Empty).Trim() : null;
    if (title?.Length > 120)
    {
        return Results.BadRequest(new { message = "Group names are limited to 120 characters." });
    }

    var conversationId = await store.CreateConversationAsync(
        new EmployeeRecord(user.EmployeeId, user.DisplayName, user.EmailAddress),
        request.IsGroup,
        title,
        recipients,
        cancellationToken);

    foreach (var memberId in recipients.Select(employee => employee.EmployeeId).Append(user.EmployeeId).Distinct(StringComparer.Ordinal))
    {
        foreach (var connectionId in presence.ConnectionIds(memberId))
        {
            await hub.Groups.AddToGroupAsync(connectionId, ChatHub.ConversationGroup(conversationId), cancellationToken);
        }

        await hub.Clients.Group(ChatHub.UserGroup(memberId)).SendAsync("ConversationChanged", conversationId, cancellationToken);
    }

    return Results.Ok(new { conversationId });
});

app.MapGet("/api/chat/conversations/{conversationId}/messages", async (
    HttpContext context,
    string conversationId,
    long? beforeMessageId,
    CancellationToken cancellationToken) =>
{
    var user = CurrentUser(context);
    if (!Guid.TryParse(conversationId, out var id))
    {
        return Results.BadRequest(new { message = "The conversation id is invalid." });
    }

    try
    {
        return Results.Ok(await store.GetMessagesAsync(id.ToString("D"), user.EmployeeId, beforeMessageId, cancellationToken));
    }
    catch (UnauthorizedAccessException)
    {
        return Results.Forbid();
    }
});

app.MapPost("/api/chat/conversations/{conversationId}/read", async (
    HttpContext context,
    string conversationId,
    MarkReadRequest request,
    IHubContext<ChatHub> hub,
    CancellationToken cancellationToken) =>
{
    var user = CurrentUser(context);
    if (!Guid.TryParse(conversationId, out var id))
    {
        return Results.BadRequest(new { message = "The conversation id is invalid." });
    }

    var receipt = await store.MarkReadAsync(id.ToString("D"), user, request.LastMessageId, cancellationToken);
    if (receipt == null)
    {
        return Results.Forbid();
    }

    await hub.Clients.Group(ChatHub.ConversationGroup(id.ToString("D"))).SendAsync("ReadReceipt", receipt, cancellationToken);
    return Results.Ok(receipt);
});

app.MapHub<ChatHub>("/hubs/chat");
app.Run();

static SessionIdentity CurrentUser(HttpContext context) => context.Items["SevenPiEmployee"] as SessionIdentity
    ?? throw new UnauthorizedAccessException("Your chat session has expired. Sign in again.");
