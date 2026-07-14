using SevenPi.Dashboard.Models;

namespace SevenPi.Dashboard.Services;

public interface IMessageTransport
{
    event EventHandler<UserMessage>? MessageReceived;
    IReadOnlyList<UserMessage> RecentMessages();
    void SendLocal(string title, string body, string category);
}

public sealed class InMemoryMessageTransport : IMessageTransport
{
    private readonly List<UserMessage> _messages = new();

    public event EventHandler<UserMessage>? MessageReceived;

    public IReadOnlyList<UserMessage> RecentMessages() => _messages.ToList();

    public void SendLocal(string title, string body, string category)
    {
        var message = new UserMessage(Guid.NewGuid(), title, body, category, DateTime.Now.ToString("HH:mm"), false);
        _messages.Insert(0, message);
        MessageReceived?.Invoke(this, message);
    }
}
