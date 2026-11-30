using Microsoft.AspNetCore.SignalR;
using SevenPi.ChatService.Models;
using SevenPi.ChatService.Services;

namespace SevenPi.ChatService.Hubs;

public sealed class ChatHub(ChatStore store, ChatPresenceRegistry presence, ILogger<ChatHub> logger) : Hub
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

        var becameOnline = presence.Add(user.EmployeeId, Context.ConnectionId);
        await Clients.Caller.SendAsync("PresenceSnapshot", presence.OnlineEmployeeIds(), Context.ConnectionAborted);
        if (becameOnline)
        {
            await Clients.All.SendAsync("PresenceChanged", user.EmployeeId, true, Context.ConnectionAborted);
        }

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
        if (Context.Items[EmployeeContextKey] is SessionIdentity user && presence.Remove(user.EmployeeId, Context.ConnectionId))
        {
            await Clients.All.SendAsync("PresenceChanged", user.EmployeeId, false);
        }

        await base.OnDisconnectedAsync(exception);
    }

    private SessionIdentity CurrentUser() => Context.Items[EmployeeContextKey] as SessionIdentity
        ?? throw new HubException("Your chat session has expired. Sign in again.");

    internal static string UserGroup(string employeeId) => "user:" + employeeId;
    internal static string ConversationGroup(string conversationId) => "conversation:" + conversationId;
}
