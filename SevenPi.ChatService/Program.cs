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
using SevenPi.ChatService.Services.Push;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService(options => options.ServiceName = "SevenPi Chat Service");

var chatPort = int.TryParse(Environment.GetEnvironmentVariable("SEVENPI_CHAT_PORT"), out var configuredPort)
    ? Math.Clamp(configuredPort, 1024, 65535)
    : 5443;
var certificatePath = Environment.GetEnvironmentVariable("SEVENPI_CHAT_TLS_CERTIFICATE");
var certificatePassword = Environment.GetEnvironmentVariable("SEVENPI_CHAT_TLS_PASSWORD");
var certificateThumbprint = Environment.GetEnvironmentVariable("SEVENPI_CHAT_TLS_THUMBPRINT");
// Internet access goes through the nginx reverse proxy (chat.7pi.in:8443 -> this service). Only the
// proxies listed here may tell the service the visitor's real address (X-Forwarded-For); anyone
// else sending that header is ignored.
var trustedProxies = (Environment.GetEnvironmentVariable("SEVENPI_CHAT_TRUSTED_PROXIES") ?? string.Empty)
    .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(value => IPAddress.TryParse(value, out var address)
        ? address
        : throw new InvalidOperationException($"SEVENPI_CHAT_TRUSTED_PROXIES contains an invalid IP address: {value}"))
    .ToArray();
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
    options.AddServerHeader = false;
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
// Sign-ins from the internet are also limited per account across all addresses, so one account
// cannot be guessed at from many machines. Office and branch-office sign-ins are not affected.
var internetAccountAttempts = new InternetLoginLimiter(new LoginAttemptLimiter(maxFailures: 10, window: TimeSpan.FromMinutes(30), lockout: TimeSpan.FromMinutes(30)));
builder.Services.AddSingleton(internetAccountAttempts);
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

// Mobile push (FCM). Off until SEVENPI_CHAT_FCM_SERVICE_ACCOUNT points to the Firebase service-account JSON.
builder.Services.AddSingleton(provider => new PushNotificationService(
    () => provider.GetRequiredService<ChatConfiguration>().LoadChatConnectionString(),
    "chat_push_devices",
    Environment.GetEnvironmentVariable("SEVENPI_CHAT_FCM_SERVICE_ACCOUNT") ?? string.Empty,
    provider.GetRequiredService<ILogger<PushNotificationService>>()));
builder.Services.AddHostedService(provider => provider.GetRequiredService<PushNotificationService>());

var app = builder.Build();
var sessions = app.Services.GetRequiredService<ChatSessionStore>();
var presence = app.Services.GetRequiredService<ChatPresenceRegistry>();
var employees = app.Services.GetRequiredService<EmployeeDirectoryService>();
var store = app.Services.GetRequiredService<ChatStore>();
var push = app.Services.GetRequiredService<PushNotificationService>();

if (trustedProxies.Length > 0)
{
    // Must run first: the rate limits, sign-in lockouts and /health all go by the caller's address.
    var forwarding = new Microsoft.AspNetCore.Builder.ForwardedHeadersOptions
    {
        ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor
            | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto,
        ForwardLimit = 1
    };
    forwarding.KnownProxies.Clear();
    forwarding.KnownNetworks.Clear();
    foreach (var proxy in trustedProxies)
    {
        forwarding.KnownProxies.Add(proxy);
    }

    app.UseForwardedHeaders(forwarding);
}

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

app.MapGet("/health", (HttpContext context, ChatSchemaInitializer schema) =>
    // Details stay inside the company network; the internet only learns that the service is up.
    NetworkAddresses.IsInternal(context.Connection.RemoteIpAddress)
        ? Results.Ok(new
        {
            service = "SevenPi Chat Service",
            databaseReady = schema.IsReady,
            onlineUsers = presence.OnlineEmployeeIds().Count,
            deliveryTicks = store.DeliveryTicksEnabled
        })
        : Results.Ok(new { service = "SevenPi Chat Service" }));

app.MapPost("/api/auth/login", async (
    HttpContext context,
    ChatLoginRequest request,
    EmployeeDirectoryService directory,
    ChatSessionStore sessionStore,
    LoginAttemptLimiter loginAttempts,
    InternetLoginLimiter internetAttempts,
    CancellationToken cancellationToken) =>
{
    if (request == null || string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrEmpty(request.Password))
    {
        return Results.BadRequest(new { message = "Enter your employee email and password." });
    }

    var attemptKey = (context.Connection.RemoteIpAddress?.ToString() ?? "unknown") + "|" + request.UserName.Trim();
    var fromInternet = !NetworkAddresses.IsInternal(context.Connection.RemoteIpAddress);
    var accountKey = request.UserName.Trim();
    var lockout = loginAttempts.GetRemainingLockout(attemptKey);
    if (fromInternet)
    {
        var accountLockout = internetAttempts.Limiter.GetRemainingLockout(accountKey);
        lockout = accountLockout > lockout ? accountLockout : lockout;
    }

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
        if (fromInternet)
        {
            internetAttempts.Limiter.RecordFailure(accountKey);
        }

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

// The mobile app registers its FCM token after sign-in and removes it at sign-out.
app.MapPost("/api/chat/devices", async (HttpContext context, PushDeviceRequest request, CancellationToken cancellationToken) =>
{
    var user = CurrentUser(context);
    var token = (request?.Token ?? string.Empty).Trim();
    if (token.Length is < 20 or > 512)
    {
        return Results.BadRequest(new { message = "A valid device token is required." });
    }

    await push.RegisterAsync(user.EmployeeId, token, string.IsNullOrWhiteSpace(request!.Platform) ? "android" : request.Platform.Trim().ToLowerInvariant()[..Math.Min(16, request.Platform.Trim().Length)], cancellationToken);
    return Results.Ok(new { registered = true, pushEnabled = push.IsEnabled });
});

app.MapDelete("/api/chat/devices", async (HttpContext context, string token, CancellationToken cancellationToken) =>
{
    var user = CurrentUser(context);
    if (!string.IsNullOrWhiteSpace(token)) await push.UnregisterAsync(user.EmployeeId, token.Trim(), cancellationToken);
    return Results.Ok(new { removed = true });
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

// ---- Attachments: files, images and screenshots ----
// Executable and script types are refused so chat cannot be used to pass runnable files around.
var blockedAttachmentExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
    ".msi", ".msp", ".msc", ".hta", ".cpl", ".jar", ".lnk", ".reg", ".dll", ".sys", ".inf", ".application", ".appref-ms"
};

app.MapPost("/api/chat/conversations/{conversationId}/attachments", async (
    HttpContext context,
    string conversationId,
    ChatConfiguration chatConfiguration,
    IHubContext<ChatHub> hub,
    CancellationToken cancellationToken) =>
{
    var user = CurrentUser(context);
    if (!Guid.TryParse(conversationId, out var id))
    {
        return Results.BadRequest(new { message = "The conversation id is invalid." });
    }

    var conversation = id.ToString("D");
    if (!await store.IsMemberAsync(conversation, user.EmployeeId, cancellationToken))
    {
        return Results.Forbid();
    }

    var bodySize = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (bodySize is { IsReadOnly: false })
    {
        bodySize.MaxRequestBodySize = chatConfiguration.MaxAttachmentBytes + 1024 * 1024;
    }

    if (!context.Request.HasFormContentType)
    {
        return Results.BadRequest(new { message = "Send the file as multipart form data." });
    }

    var form = await context.Request.ReadFormAsync(cancellationToken);
    var file = form.Files.GetFile("file");
    var caption = form["caption"].ToString();
    var maxMb = chatConfiguration.MaxAttachmentBytes / (1024 * 1024);
    if (file == null || file.Length == 0)
    {
        return Results.BadRequest(new { message = "Choose a file to send." });
    }

    if (file.Length > chatConfiguration.MaxAttachmentBytes)
    {
        return Results.BadRequest(new { message = $"Files are limited to {maxMb} MB." });
    }

    var fileName = SafeFileName(file.FileName);
    if (blockedAttachmentExtensions.Contains(Path.GetExtension(fileName)))
    {
        return Results.BadRequest(new { message = $"{Path.GetExtension(fileName)} files cannot be sent in chat. Zip it or share it another way." });
    }

    var attachmentId = Guid.NewGuid().ToString("D");
    var now = DateTime.UtcNow;
    var folder = Path.Combine(chatConfiguration.AttachmentRoot, now.ToString("yyyy"), now.ToString("MM"));
    Directory.CreateDirectory(folder);
    var storagePath = Path.Combine(folder, attachmentId + ".bin");
    await using (var target = new FileStream(storagePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
    {
        await file.CopyToAsync(target, cancellationToken);
    }

    try
    {
        var contentType = string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType;
        var message = await store.SendMessageAsync(
            conversation,
            user,
            caption,
            cancellationToken,
            new ChatAttachmentInfo(attachmentId, conversation, fileName, contentType, file.Length, storagePath));
        await hub.Clients.Group(ChatHub.ConversationGroup(conversation)).SendAsync("MessageReceived", message, cancellationToken);
        await ChatHub.PushNewMessageAsync(store, push, conversation, user.EmployeeId, message.Id, cancellationToken);
        return Results.Ok(message);
    }
    catch (ArgumentException ex)
    {
        File.Delete(storagePath);
        return Results.BadRequest(new { message = ex.Message });
    }
    catch
    {
        File.Delete(storagePath);
        throw;
    }
});

app.MapGet("/api/chat/attachments/{attachmentId}", async (HttpContext context, string attachmentId, CancellationToken cancellationToken) =>
{
    var user = CurrentUser(context);
    if (!Guid.TryParse(attachmentId, out var id))
    {
        return Results.BadRequest(new { message = "The attachment id is invalid." });
    }

    var attachment = await store.GetAttachmentForMemberAsync(id.ToString("D"), user.EmployeeId, cancellationToken);
    if (attachment == null)
    {
        return Results.NotFound(new { message = "The file was not found or you do not have access to it." });
    }

    if (!File.Exists(attachment.StoragePath))
    {
        return Results.NotFound(new { message = "The file is no longer available on the chat server." });
    }

    return Results.File(attachment.StoragePath, attachment.ContentType, attachment.FileName);
});

app.MapHub<ChatHub>("/hubs/chat");
app.Run();

static string SafeFileName(string? name)
{
    var fileName = Path.GetFileName(name ?? string.Empty);
    foreach (var invalid in Path.GetInvalidFileNameChars())
    {
        fileName = fileName.Replace(invalid, '_');
    }

    fileName = fileName.Trim().TrimEnd('.');
    if (fileName.Length == 0)
    {
        fileName = "file";
    }

    if (fileName.Length > 200)
    {
        var extension = Path.GetExtension(fileName);
        fileName = fileName[..(200 - Math.Min(extension.Length, 20))] + extension[..Math.Min(extension.Length, 20)];
    }

    return fileName;
}

static SessionIdentity CurrentUser(HttpContext context) => context.Items["SevenPiEmployee"] as SessionIdentity
    ?? throw new UnauthorizedAccessException("Your chat session has expired. Sign in again.");
