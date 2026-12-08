using Microsoft.AspNetCore.SignalR;
using SevenPi.ChatService.Models;
using SevenPi.ChatService.Services;
using SevenPi.ChatService.Services.Push;

namespace SevenPi.ChatService.Hubs;

public sealed class ChatHub(ChatStore store, ChatPresenceRegistry presence, PushNotificationService push, ILogger<ChatHub> logger) : Hub
{
    private const string EmployeeContextKey = "SevenPiEmployee";

    public override async Task OnConnectedAsync()
    {
        var user = Context.GetHttpContext()?.Items[EmployeeContextKey] as SessionIdentity;
        if (user == null)
        {
            Context.Abort();
            return;
        }

        Context.Items[EmployeeContextKey] = user;
        await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(user.EmployeeId));
        try
        {
            var conversationIds = await store.GetConversationIdsAsync(user.EmployeeId, Context.ConnectionAborted);
            foreach (var conversationId in conversationIds)
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, ConversationGroup(conversationId));
            }
        }
        catch (Exception ex) when (!Context.ConnectionAborted.IsCancellationRequested)
        {
            // Do not drop the whole connection (and the user's presence) because the conversation
            // lookup failed. They stay online and reachable; live updates for existing
            // conversations resume on their next reconnect.
            logger.LogError(ex, "Could not subscribe employee {EmployeeId} to their conversations.", user.EmployeeId);
        }

        var (before, after) = presence.Add(user.EmployeeId, Context.ConnectionId);
        await Clients.Caller.SendAsync("PresenceSnapshot", presence.OnlineEmployeeIds(), Context.ConnectionAborted);
        // Newer dashboards also show who is away; older ones simply ignore this message.
        await Clients.Caller.SendAsync("AwaySnapshot", presence.AwayEmployeeIds(), Context.ConnectionAborted);
        await BroadcastPresenceAsync(user.EmployeeId, before, after, Context.ConnectionAborted);

        try
        {
            // This dashboard is connected and receives everything: tell senders it was delivered.
            foreach (var receipt in await store.MarkAllDeliveredAsync(user.EmployeeId, Context.ConnectionAborted))
            {
                await Clients.Group(ConversationGroup(receipt.ConversationId)).SendAsync("DeliveryReceipt", receipt, Context.ConnectionAborted);
            }
        }
        catch (Exception ex) when (!Context.ConnectionAborted.IsCancellationRequested)
        {
            logger.LogError(ex, "Could not record message delivery for employee {EmployeeId}.", user.EmployeeId);
        }

        await base.OnConnectedAsync();
    }

    /// <summary>
    /// Wakes the other members' phones. Data-only: the app fetches the message itself over HTTPS,
    /// so no message text or sender name passes through Firebase.
    /// </summary>
    public static async Task PushNewMessageAsync(ChatStore store, PushNotificationService push, string conversationId, string senderEmployeeId, long messageId, CancellationToken cancellationToken)
    {
        if (!push.IsEnabled)
        {
            return;
        }

        try
        {
            var recipients = await store.GetOtherMemberIdsAsync(conversationId, senderEmployeeId, cancellationToken);
            push.Enqueue(recipients, new Dictionary<string, string>
            {
                ["type"] = "chat",
                ["conversationId"] = conversationId,
                ["messageId"] = messageId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            });
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The message is already delivered; a missed push only means no phone notification.
        }
    }

    public async Task JoinConversation(string conversationId)
    {
        var user = CurrentUser();
        if (!Guid.TryParse(conversationId, out var id) || !await store.IsMemberAsync(id.ToString("D"), user.EmployeeId, Context.ConnectionAborted))
        {
            throw new HubException("You are not a member of this conversation.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, ConversationGroup(id.ToString("D")), Context.ConnectionAborted);
    }

    public async Task SendMessage(string conversationId, string body)
    {
        var user = CurrentUser();
        if (!Guid.TryParse(conversationId, out var id))
        {
            throw new HubException("The conversation id is invalid.");
        }

        try
        {
            var message = await store.SendMessageAsync(id.ToString("D"), user, body ?? string.Empty, Context.ConnectionAborted);
            await Clients.Group(ConversationGroup(id.ToString("D"))).SendAsync("MessageReceived", message, Context.ConnectionAborted);
            await PushNewMessageAsync(store, push, id.ToString("D"), user.EmployeeId, message.Id, Context.ConnectionAborted);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (ArgumentException ex)
        {
            throw new HubException(ex.Message);
        }
    }

    /// <summary>Changes the text of one of the caller's own messages and tells everyone in the chat.</summary>
    public async Task EditMessage(string conversationId, long messageId, string body)
    {
        var user = CurrentUser();
        if (!Guid.TryParse(conversationId, out var id))
        {
            throw new HubException("The conversation id is invalid.");
        }

        try
        {
            var edit = await store.EditMessageAsync(id.ToString("D"), user, messageId, body ?? string.Empty, Context.ConnectionAborted);
            await Clients.Group(ConversationGroup(id.ToString("D"))).SendAsync("MessageEdited", edit, Context.ConnectionAborted);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (ArgumentException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            throw new HubException(ex.Message);
        }
    }

    /// <summary>The dashboard reports its user idle / workstation locked (true) or back (false).</summary>
    public async Task SetAway(bool away)
    {
        var user = CurrentUser();
        var (before, after) = presence.SetAway(user.EmployeeId, Context.ConnectionId, away);
        await BroadcastPresenceAsync(user.EmployeeId, before, after, Context.ConnectionAborted);
    }

    private async Task BroadcastPresenceAsync(string employeeId, string before, string after, CancellationToken cancellationToken)
    {
        if (before == after)
        {
            return;
        }

        // Older dashboards only understand connected / not connected.
        var wasConnected = before != ChatPresenceRegistry.Offline;
        var isConnected = after != ChatPresenceRegistry.Offline;
        if (wasConnected != isConnected)
        {
            await Clients.All.SendAsync("PresenceChanged", employeeId, isConnected, cancellationToken);
        }

        await Clients.All.SendAsync("PresenceStatusChanged", employeeId, after, cancellationToken);
    }

    // One buzz per sender per conversation every 15 seconds, so it can't be used to spam someone.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> LastBuzzUtc = new();
    private static readonly TimeSpan BuzzCooldown = TimeSpan.FromSeconds(15);

    public async Task<ChatBuzzResultDto> Buzz(string conversationId)
    {
        var user = CurrentUser();
        if (!Guid.TryParse(conversationId, out var id) || !await store.IsMemberAsync(id.ToString("D"), user.EmployeeId, Context.ConnectionAborted))
        {
            throw new HubException("You are not a member of this conversation.");
        }

        var key = user.EmployeeId + "|" + id.ToString("D");
        var now = DateTime.UtcNow;
        if (LastBuzzUtc.TryGetValue(key, out var last) && now - last < BuzzCooldown)
        {
            var wait = (int)Math.Ceiling((BuzzCooldown - (now - last)).TotalSeconds);
            throw new HubException($"You just buzzed. Wait {wait} seconds before buzzing again.");
        }

        LastBuzzUtc[key] = now;
        if (LastBuzzUtc.Count > 5000)
        {
            foreach (var stale in LastBuzzUtc.Where(pair => now - pair.Value > BuzzCooldown).Select(pair => pair.Key).ToList())
            {
                LastBuzzUtc.TryRemove(stale, out _);
            }
        }

        var others = await store.GetOtherMemberIdsAsync(id.ToString("D"), user.EmployeeId, Context.ConnectionAborted);
        var online = others.Where(presence.IsOnline).ToList();
        if (online.Count > 0)
        {
            await Clients.Groups(online.Select(UserGroup).ToList()).SendAsync(
                "Buzz",
                new ChatBuzzDto(id.ToString("D"), user.EmployeeId, user.DisplayName, DateTimeOffset.UtcNow),
                Context.ConnectionAborted);
        }

        logger.LogInformation("Employee {EmployeeId} buzzed conversation {ConversationId} ({Online} online).", user.EmployeeId, id, online.Count);
        return new ChatBuzzResultDto(online.Count, others.Count - online.Count);
    }

    public async Task StartTyping(string conversationId)
    {
        var user = CurrentUser();
        if (!Guid.TryParse(conversationId, out var id) || !await store.IsMemberAsync(id.ToString("D"), user.EmployeeId, Context.ConnectionAborted))
        {
            return;
        }

        await Clients.OthersInGroup(ConversationGroup(id.ToString("D"))).SendAsync(
            "TypingChanged",
            new ChatTypingDto(id.ToString("D"), user.EmployeeId, user.DisplayName),
            Context.ConnectionAborted);
    }

    public async Task StopTyping(string conversationId)
    {
        var user = CurrentUser();
        if (!Guid.TryParse(conversationId, out var id) || !await store.IsMemberAsync(id.ToString("D"), user.EmployeeId, Context.ConnectionAborted))
        {
            return;
        }

        await Clients.OthersInGroup(ConversationGroup(id.ToString("D"))).SendAsync(
            "TypingStopped",
            new ChatTypingDto(id.ToString("D"), user.EmployeeId, user.DisplayName),
            Context.ConnectionAborted);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.Items[EmployeeContextKey] is SessionIdentity user)
        {
            var (before, after) = presence.Remove(user.EmployeeId, Context.ConnectionId);
            await BroadcastPresenceAsync(user.EmployeeId, before, after, CancellationToken.None);
        }

        await base.OnDisconnectedAsync(exception);
    }

    private SessionIdentity CurrentUser() => Context.Items[EmployeeContextKey] as SessionIdentity
        ?? throw new HubException("Your chat session has expired. Sign in again.");

    internal static string UserGroup(string employeeId) => "user:" + employeeId;
    internal static string ConversationGroup(string conversationId) => "conversation:" + conversationId;
}
