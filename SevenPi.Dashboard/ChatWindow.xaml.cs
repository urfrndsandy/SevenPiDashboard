using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class ChatWindow : Window
{
    private readonly ChatClientService _chat;
    private readonly ActiveDirectoryContactGroupService _directoryGroups = new();
    private readonly Func<ChatConversation, Task>? _openConversationHandler;
    private readonly DispatcherTimer _typingStopTimer;
    private readonly List<ChatConversation> _allConversations = new();
    private readonly List<ChatUser> _allContacts = new();
    // Per conversation: recipient employee id -> highest message id they have read / received.
    private readonly Dictionary<string, Dictionary<string, long>> _readUpTo = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, long>> _deliveredUpTo = new(StringComparer.OrdinalIgnoreCase);
    private ChatConversation? _currentConversation;
    private int _messageLoadGeneration;
    private bool _typingSent;
    private bool _suppressSelectionEvents;
    private bool _suppressTabSelectionEvents;
    private bool _contactsLoaded;

    public ChatWindow(ChatClientService chat, bool showRoster = true, Func<ChatConversation, Task>? openConversationHandler = null)
    {
        InitializeComponent();
        _chat = chat;
        _openConversationHandler = openConversationHandler;
        if (showRoster)
        {
            Title = "7Pi Messenger";
            Width = 340;
            MinWidth = 300;
            Height = 720;
            MinHeight = 480;
            WindowLayout.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            WindowLayout.ColumnDefinitions[1].Width = new GridLength(0);
            ChatPane.Visibility = Visibility.Collapsed;
        }
        else
        {
            Title = "7Pi Chat";
            Width = 900;
            MinWidth = 620;
            RosterPane.Visibility = Visibility.Collapsed;
            WindowLayout.ColumnDefinitions[0].Width = new GridLength(0);
            WindowLayout.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            NewGroupButton.Visibility = Visibility.Collapsed;
            Loaded += async (_, _) => await RefreshConversationsAsync();
        }
        DataContext = this;
        ConversationList.SelectedItem = null;
        SignedInText.Text = chat.CurrentUser?.DisplayName ?? string.Empty;
        Conversations = new ObservableCollection<ChatConversation>();
        ContactGroups = new ObservableCollection<ChatContactGroup>();
        OpenConversations = new ObservableCollection<ChatConversation>();
        Messages = new ObservableCollection<ChatMessageItem>();
        _typingStopTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _typingStopTimer.Tick += TypingStopTimer_Tick;

        _chat.MessageReceived += Chat_MessageReceived;
        _chat.ConversationChanged += Chat_ConversationChanged;
        _chat.PresenceChanged += Chat_PresenceChanged;
        _chat.PresenceSnapshot += Chat_PresenceSnapshot;
        _chat.TypingChanged += Chat_TypingChanged;
        _chat.TypingStopped += Chat_TypingStopped;
        _chat.ReadReceipt += Chat_ReadReceipt;
        _chat.DeliveryReceipt += Chat_DeliveryReceipt;
        Activated += ChatWindow_Activated;
        _chat.ConnectionStateChanged += Chat_ConnectionStateChanged;
        Closed += ChatWindow_Closed;
        if (showRoster)
        {
            Loaded += async (_, _) =>
            {
                await RefreshContactsAsync();
                await RefreshConversationsAsync();
            };
        }
    }

    public ObservableCollection<ChatConversation> Conversations { get; }
    public ObservableCollection<ChatContactGroup> ContactGroups { get; }
    public ObservableCollection<ChatConversation> OpenConversations { get; }
    public ObservableCollection<ChatMessageItem> Messages { get; }
    public bool IsConversationOpen(string conversationId) => OpenConversations.Any(item => item.Id.Equals(conversationId, StringComparison.OrdinalIgnoreCase)) && IsVisible;

    public async Task OpenConversationAsync(ChatConversation conversation)
    {
        if (_openConversationHandler != null)
        {
            await _openConversationHandler(conversation);
            return;
        }

        await OpenConversationTabAsync(conversation);
    }

    private async Task RefreshContactsAsync()
    {
        try
        {
            var contacts = await _chat.SearchUsersAsync(string.Empty);
            IReadOnlyDictionary<string, IReadOnlyList<string>> groupsByEmail;
            try
            {
                groupsByEmail = await _directoryGroups.LoadGroupsByEmailAsync(contacts);
                RosterStatusText.Text = contacts.Count == 0 ? "No directory contacts found." : $"{contacts.Count} contacts from the active directory.";
            }
            catch (Exception ex)
            {
                groupsByEmail = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
                RosterStatusText.Text = $"Showing contacts without directory groups: {ex.Message}";
            }

            _allContacts.Clear();
            _allContacts.AddRange(contacts.Select(contact => contact with
            {
                ContactGroups = groupsByEmail.TryGetValue(contact.EmailAddress.Trim(), out var groups) ? groups : Array.Empty<string>(),
                // The server reports presence with each contact; combine it with the live hub cache
                // so a missed snapshot cannot leave everyone showing as offline.
                IsOnline = contact.IsOnline || _chat.IsUserOnline(contact.EmployeeId)
            }));
            _contactsLoaded = true;
            ApplyContactFilter();
        }
        catch (Exception ex)
        {
            RosterStatusText.Text = "Could not load contacts: " + ex.Message;
        }
    }

    private void ApplyContactFilter()
    {
        var query = ContactSearchBox.Text.Trim();
        var matching = _allContacts.Where(contact =>
                query.Length == 0
                || contact.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || contact.EmailAddress.Contains(query, StringComparison.OrdinalIgnoreCase)
                || contact.GroupNames.Any(group => group.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var grouped = matching
            .SelectMany(contact => (contact.GroupNames.Count == 0 ? new[] { "Not in any group" } : contact.GroupNames)
                .Select(group => (Group: group, Contact: contact)))
            .GroupBy(item => item.Group, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key.Equals("Not in any group", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ChatContactGroup(group.Key, group.Select(item => item.Contact)
                .DistinctBy(contact => contact.EmployeeId)
                .OrderByDescending(contact => contact.IsOnline)
                .ThenBy(contact => contact.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray()))
            .ToArray();

        ContactGroups.Clear();
        foreach (var group in grouped)
        {
            ContactGroups.Add(group);
        }
    }

    private void ContactSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_contactsLoaded)
        {
            ApplyContactFilter();
        }
    }

    private async void Contact_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ChatUser contact }
            || contact.EmployeeId.Equals(_chat.CurrentUser?.EmployeeId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var id = await _chat.CreateConversationAsync(false, null, new[] { contact.EmployeeId });
            await RefreshConversationsAsync();
            var conversation = _allConversations.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (conversation != null)
            {
                await OpenConversationAsync(conversation);
            }
        }
        catch (Exception ex)
        {
            RosterStatusText.Text = "Could not start chat: " + ex.Message;
        }
    }

    private async void ConversationList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents)
        {
            return;
        }

        if (ConversationList.SelectedItem is ChatConversation conversation)
        {
            await OpenConversationAsync(conversation);
        }
    }

    private async void OpenChatTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTabSelectionEvents)
        {
            return;
        }

        if (OpenChatTabs.SelectedItem is ChatConversation conversation)
        {
            if (_currentConversation?.Id.Equals(conversation.Id, StringComparison.OrdinalIgnoreCase) == true)
            {
                _currentConversation = conversation;
                ConversationTitleText.Text = conversation.Title;
                UpdateConversationStatus(conversation);
            }
            else
            {
                await ActivateConversationAsync(conversation);
            }
        }
        else
        {
            _currentConversation = null;
            Messages.Clear();
            ConversationPane.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
        }
    }

    private async Task OpenConversationTabAsync(ChatConversation conversation)
    {
        var existing = OpenConversations.FirstOrDefault(item => item.Id.Equals(conversation.Id, StringComparison.OrdinalIgnoreCase));
        var target = existing ?? conversation;
        _suppressTabSelectionEvents = true;
        try
        {
            if (existing == null)
            {
                OpenConversations.Add(conversation);
            }

            OpenChatTabs.SelectedItem = target;
        }
        finally
        {
            _suppressTabSelectionEvents = false;
        }

        if (_currentConversation?.Id != target.Id)
        {
            await ActivateConversationAsync(target);
        }
    }

    private async Task ActivateConversationAsync(ChatConversation conversation)
    {
        if (_currentConversation?.Id != conversation.Id)
        {
            await StopTypingAsync();
        }

        _currentConversation = conversation;
        ConversationTitleText.Text = conversation.Title;
        UpdateConversationStatus(conversation);
        EmptyState.Visibility = Visibility.Collapsed;
        ConversationPane.Visibility = Visibility.Visible;
        TypingText.Text = string.Empty;
        await LoadMessagesAsync(conversation);
    }

    private void CloseChatTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string conversationId })
        {
            return;
        }

        var index = OpenConversations.ToList().FindIndex(item => item.Id.Equals(conversationId, StringComparison.OrdinalIgnoreCase));
        var conversation = OpenConversations.FirstOrDefault(item => item.Id.Equals(conversationId, StringComparison.OrdinalIgnoreCase));
        if (conversation == null)
        {
            return;
        }

        var wasSelected = OpenChatTabs.SelectedItem is ChatConversation active && active.Id == conversationId;
        OpenConversations.Remove(conversation);
        if (wasSelected && OpenConversations.Count > 0)
        {
            OpenChatTabs.SelectedIndex = Math.Clamp(index, 0, OpenConversations.Count - 1);
        }
        else if (OpenConversations.Count == 0)
        {
            _currentConversation = null;
            Messages.Clear();
            ConversationPane.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
        }

        e.Handled = true;
    }

    private async Task LoadMessagesAsync(ChatConversation conversation)
    {
        var generation = Interlocked.Increment(ref _messageLoadGeneration);
        try
        {
            var messages = await _chat.GetMessagesAsync(conversation.Id);
            if (generation != _messageLoadGeneration || _currentConversation?.Id != conversation.Id)
            {
                return;
            }

            Messages.Clear();
            foreach (var message in messages)
            {
                Messages.Add(ToMessageItem(message));
            }

            ScrollMessagesToEnd();
            var lastMessageId = messages.Count == 0 ? conversation.LastReadMessageId : messages[^1].Id;
            if (lastMessageId > 0)
            {
                await _chat.MarkReadAsync(conversation.Id, lastMessageId);
            }

            await RefreshConversationsAsync();
        }
        catch (Exception ex)
        {
            if (generation == _messageLoadGeneration)
            {
                ConversationStatusText.Text = ex.Message;
                EmptyState.Visibility = Visibility.Collapsed;
                ConversationPane.Visibility = Visibility.Visible;
            }
        }
    }

    private async Task RefreshConversationsAsync(string? selectConversationId = null)
    {
        try
        {
            var previousId = _currentConversation?.Id;
            var conversations = await _chat.GetConversationsAsync();
            _allConversations.Clear();
            _allConversations.AddRange(conversations);
            ApplyConversationFilter(previousId);
            EmptyStatusText.Text = conversations.Count == 0 ? "No conversations yet. Start a chat to get going." : string.Empty;

            var activeTabId = (OpenChatTabs.SelectedItem as ChatConversation)?.Id ?? _currentConversation?.Id;
            _suppressTabSelectionEvents = true;
            try
            {
                for (var index = 0; index < OpenConversations.Count; index++)
                {
                    var latest = _allConversations.FirstOrDefault(item => item.Id.Equals(OpenConversations[index].Id, StringComparison.OrdinalIgnoreCase));
                    if (latest != null)
                    {
                        OpenConversations[index] = latest;
                    }
                }

                if (activeTabId != null)
                {
                    OpenChatTabs.SelectedItem = OpenConversations.FirstOrDefault(item => item.Id.Equals(activeTabId, StringComparison.OrdinalIgnoreCase));
                }
            }
            finally
            {
                _suppressTabSelectionEvents = false;
            }

            if (OpenChatTabs.SelectedItem is ChatConversation activeConversation)
            {
                _currentConversation = activeConversation;
                ConversationTitleText.Text = activeConversation.Title;
                UpdateConversationStatus(activeConversation);
            }

            var requested = selectConversationId == null ? null : _allConversations.FirstOrDefault(item => item.Id.Equals(selectConversationId, StringComparison.OrdinalIgnoreCase));
            if (requested != null)
            {
                await OpenConversationTabAsync(requested);
            }
        }
        catch (Exception ex)
        {
            EmptyStatusText.Text = ex.Message;
        }
    }

    private void ApplyConversationFilter(string? selectedId)
    {
        var query = ChatSearchBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? _allConversations
            : _allConversations.Where(item => item.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || item.Participants.Contains(query, StringComparison.OrdinalIgnoreCase)
                || item.LastMessage.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        var selected = filtered.FirstOrDefault(item => selectedId != null && item.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase));
        _suppressSelectionEvents = true;
        try
        {
            Conversations.Clear();
            foreach (var conversation in filtered)
            {
                Conversations.Add(conversation);
            }

            ConversationList.SelectedItem = selected;
        }
        finally
        {
            _suppressSelectionEvents = false;
        }

    }

    private async void NewDirect_Click(object sender, RoutedEventArgs e) => await StartConversationAsync(isGroup: false);

    private async void NewGroup_Click(object sender, RoutedEventArgs e) => await StartConversationAsync(isGroup: true);

    private async Task StartConversationAsync(bool isGroup)
    {
        var picker = new ChatParticipantPickerWindow(_chat, isGroup) { Owner = this };
        if (picker.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var id = await _chat.CreateConversationAsync(
                isGroup,
                isGroup ? picker.GroupTitle : null,
                picker.SelectedUsers.Select(user => user.EmployeeId).ToArray());
            ChatSearchBox.Clear();
            await RefreshConversationsAsync();
            var conversation = _allConversations.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (conversation != null)
            {
                await OpenConversationAsync(conversation);
            }
        }
        catch (Exception ex)
        {
            EmptyStatusText.Text = ex.Message;
            EmptyState.Visibility = Visibility.Visible;
            ConversationPane.Visibility = Visibility.Collapsed;
        }
    }

    private async void Send_Click(object sender, RoutedEventArgs e) => await SendCurrentMessageAsync();

    private async Task SendCurrentMessageAsync()
    {
        if (_currentConversation == null || string.IsNullOrWhiteSpace(MessageInput.Text))
        {
            return;
        }

        var body = MessageInput.Text.Trim();
        try
        {
            await StopTypingAsync();
            await _chat.SendMessageAsync(_currentConversation.Id, body);
            MessageInput.Clear();
            MessageInput.Focus();
        }
        catch (Exception ex)
        {
            ConversationStatusText.Text = ex.Message;
        }
    }

    // PreviewKeyDown, not KeyDown: a TextBox with AcceptsReturn consumes Enter itself (inserting a
    // newline) before KeyDown fires. Enter sends; Shift+Enter falls through and inserts a new line.
    private async void MessageInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Return)
        {
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            return;
        }

        e.Handled = true;
        await SendCurrentMessageAsync();
    }

    private async void MessageInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_currentConversation == null || string.IsNullOrWhiteSpace(MessageInput.Text))
        {
            await StopTypingAsync();
            return;
        }

        if (!_typingSent)
        {
            _typingSent = true;
            try
            {
                await _chat.StartTypingAsync(_currentConversation.Id);
            }
            catch
            {
                _typingSent = false;
            }
        }

        _typingStopTimer.Stop();
        _typingStopTimer.Start();
    }

    private async void TypingStopTimer_Tick(object? sender, EventArgs e) => await StopTypingAsync();

    private async Task StopTypingAsync()
    {
        _typingStopTimer.Stop();
        if (!_typingSent)
        {
            return;
        }

        _typingSent = false;
        if (_currentConversation != null)
        {
            try
            {
                await _chat.StopTypingAsync(_currentConversation.Id);
            }
            catch
            {
            }
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshConversationsAsync();
        if (_currentConversation != null)
        {
            await LoadMessagesAsync(_currentConversation);
        }
    }

    private void ConversationSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyConversationFilter(_currentConversation?.Id);
    }

    private void Chat_MessageReceived(ChatMessage message)
    {
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (_currentConversation?.Id.Equals(message.ConversationId, StringComparison.OrdinalIgnoreCase) == true)
            {
                if (Messages.All(item => item.Id != message.Id))
                {
                    Messages.Add(ToMessageItem(message));
                    ScrollMessagesToEnd();
                }

                if (IsUserViewingMessages)
                {
                    try
                    {
                        await _chat.MarkReadAsync(message.ConversationId, message.Id);
                    }
                    catch
                    {
                    }
                }
            }

            await RefreshConversationsAsync(_currentConversation?.Id);
        }));
    }

    private void Chat_ConversationChanged(string conversationId)
    {
        Dispatcher.BeginInvoke(new Action(async () => await RefreshConversationsAsync()));
    }

    private void Chat_PresenceChanged(string employeeId, bool online)
    {
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            for (var index = 0; index < _allContacts.Count; index++)
            {
                if (_allContacts[index].EmployeeId.Equals(employeeId, StringComparison.OrdinalIgnoreCase))
                {
                    _allContacts[index] = _allContacts[index] with { IsOnline = online };
                    break;
                }
            }

            ApplyContactFilter();
            await RefreshConversationsAsync(_currentConversation?.Id);
        }));
    }

    private void Chat_PresenceSnapshot(IReadOnlyList<string> onlineEmployeeIds)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            var onlineIds = new HashSet<string>(onlineEmployeeIds, StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < _allContacts.Count; index++)
            {
                var contact = _allContacts[index];
                _allContacts[index] = contact with { IsOnline = onlineIds.Contains(contact.EmployeeId) };
            }

            ApplyContactFilter();
        }));
    }

    private void Chat_TypingChanged(ChatTyping typing)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_currentConversation?.Id.Equals(typing.ConversationId, StringComparison.OrdinalIgnoreCase) == true)
            {
                TypingText.Text = typing.DisplayName + " is typing…";
            }
        }));
    }

    private void Chat_TypingStopped(ChatTyping typing)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_currentConversation?.Id.Equals(typing.ConversationId, StringComparison.OrdinalIgnoreCase) == true)
            {
                TypingText.Text = string.Empty;
            }
        }));
    }

    private void Chat_ReadReceipt(ChatReadReceipt receipt)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsMe(receipt.EmployeeId))
            {
                return;
            }

            // Reading a message also means it was delivered.
            Advance(_readUpTo, receipt.ConversationId, receipt.EmployeeId, receipt.LastReadMessageId);
            Advance(_deliveredUpTo, receipt.ConversationId, receipt.EmployeeId, receipt.LastReadMessageId);
            RefreshTicks(receipt.ConversationId);
        }));
    }

    private void Chat_DeliveryReceipt(ChatDeliveryReceipt receipt)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsMe(receipt.EmployeeId))
            {
                return;
            }

            Advance(_deliveredUpTo, receipt.ConversationId, receipt.EmployeeId, receipt.LastDeliveredMessageId);
            RefreshTicks(receipt.ConversationId);
        }));
    }

    private bool IsMe(string employeeId) =>
        employeeId.Equals(_chat.CurrentUser?.EmployeeId, StringComparison.OrdinalIgnoreCase);

    private static void Advance(Dictionary<string, Dictionary<string, long>> map, string conversationId, string employeeId, long messageId)
    {
        if (!map.TryGetValue(conversationId, out var byEmployee))
        {
            byEmployee = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            map[conversationId] = byEmployee;
        }

        byEmployee[employeeId] = Math.Max(byEmployee.GetValueOrDefault(employeeId), messageId);
    }

    private static int CountAtLeast(Dictionary<string, Dictionary<string, long>> map, string conversationId, long messageId) =>
        map.TryGetValue(conversationId, out var byEmployee) ? byEmployee.Values.Count(upTo => upTo >= messageId) : 0;

    private void RefreshTicks(string conversationId)
    {
        if (_currentConversation?.Id.Equals(conversationId, StringComparison.OrdinalIgnoreCase) != true)
        {
            return;
        }

        for (var index = 0; index < Messages.Count; index++)
        {
            var message = Messages[index];
            if (!message.IsMine)
            {
                continue;
            }

            var read = Math.Max(message.ReadByCount, CountAtLeast(_readUpTo, conversationId, message.Id));
            var delivered = Math.Max(message.DeliveredCount, CountAtLeast(_deliveredUpTo, conversationId, message.Id));
            if (read != message.ReadByCount || delivered != message.DeliveredCount)
            {
                Messages[index] = message with { ReadByCount = read, DeliveredCount = delivered };
            }
        }
    }

    // Blue ticks must mean the person actually saw it: only mark as read while this window is
    // in front of the user, and catch up as soon as they come back to it.
    private bool IsUserViewingMessages => IsVisible && IsActive && WindowState != WindowState.Minimized;

    private async void ChatWindow_Activated(object? sender, EventArgs e)
    {
        var conversation = _currentConversation;
        if (conversation == null || Messages.Count == 0)
        {
            return;
        }

        try
        {
            await _chat.MarkReadAsync(conversation.Id, Messages[^1].Id);
            await RefreshConversationsAsync(conversation.Id);
        }
        catch
        {
        }
    }

    private void Chat_ConnectionStateChanged(string? state)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (state != null)
            {
                ConversationStatusText.Text = state;
                // Also surface it on the roster, which is otherwise silent about connection problems.
                RosterStatusText.Text = state;
            }
            else
            {
                if (_currentConversation != null)
                {
                    UpdateConversationStatus(_currentConversation);
                }

                if (_contactsLoaded)
                {
                    RosterStatusText.Text = $"{_allContacts.Count} contacts from the active directory.";
                }
            }
        }));
    }

    private void UpdateConversationStatus(ChatConversation conversation)
    {
        if (conversation.IsGroup)
        {
            ConversationStatusText.Text = conversation.Participants;
        }
        else
        {
            ConversationStatusText.Text = conversation.HasOnlineParticipant ? "Online" : "Offline";
        }
    }

    private ChatMessageItem ToMessageItem(ChatMessage message)
    {
        var isMine = IsMe(message.SenderEmployeeId);
        var read = message.ReadByCount;
        var delivered = message.DeliveredCount;
        if (isMine)
        {
            read = Math.Max(read, CountAtLeast(_readUpTo, message.ConversationId, message.Id));
            delivered = Math.Max(delivered, CountAtLeast(_deliveredUpTo, message.ConversationId, message.Id));
        }

        return new ChatMessageItem(
            message.Id,
            message.SenderEmployeeId,
            message.SenderDisplayName,
            message.Body,
            message.SentAtUtc.ToLocalTime().ToString("HH:mm"),
            isMine,
            read,
            delivered,
            message.RecipientCount);
    }

    private void ScrollMessagesToEnd()
    {
        if (Messages.Count > 0)
        {
            MessageList.ScrollIntoView(Messages[^1]);
        }
    }

    private void ChatWindow_Closed(object? sender, EventArgs e)
    {
        _typingStopTimer.Stop();
        _chat.MessageReceived -= Chat_MessageReceived;
        _chat.ConversationChanged -= Chat_ConversationChanged;
        _chat.PresenceChanged -= Chat_PresenceChanged;
        _chat.PresenceSnapshot -= Chat_PresenceSnapshot;
        _chat.TypingChanged -= Chat_TypingChanged;
        _chat.TypingStopped -= Chat_TypingStopped;
        _chat.ReadReceipt -= Chat_ReadReceipt;
        _chat.DeliveryReceipt -= Chat_DeliveryReceipt;
        _chat.ConnectionStateChanged -= Chat_ConnectionStateChanged;
    }
}
