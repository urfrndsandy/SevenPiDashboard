namespace SevenPi.Dashboard;

public sealed record ChatMessageItem(
    long Id,
    string SenderEmployeeId,
    string SenderDisplayName,
    string Body,
    string SentAtText,
    bool IsMine,
    int ReadByCount,
    int DeliveredCount = 0,
    int RecipientCount = 0)
{
    // WhatsApp-style ticks on my own messages:
    //   one grey tick  = saved on the server (sent)
    //   two grey ticks = reached every recipient's dashboard (delivered)
    //   two blue ticks = every recipient has read it
    private int Recipients => Math.Max(1, RecipientCount);
    private int Delivered => Math.Max(DeliveredCount, ReadByCount);

    public bool IsRead => IsMine && ReadByCount >= Recipients;
    public bool IsDelivered => IsMine && Delivered >= Recipients;

    public string TickText => !IsMine ? string.Empty : IsDelivered || IsRead ? "\u2713\u2713" : "\u2713";

    public string ReadStatusText
    {
        get
        {
            if (!IsMine)
            {
                return string.Empty;
            }

            if (IsRead)
            {
                return Recipients == 1 ? "Read" : "Read by everyone";
            }

            if (IsDelivered)
            {
                return ReadByCount > 0 ? $"Delivered to everyone, read by {ReadByCount} of {Recipients}" : "Delivered";
            }

            return Recipients == 1 || Delivered == 0 ? "Sent" : $"Sent, delivered to {Delivered} of {Recipients}";
        }
    }
}
