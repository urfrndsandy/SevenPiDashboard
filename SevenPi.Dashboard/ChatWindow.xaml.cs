using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

    // Attachments, screenshots and emoji
    private readonly Dictionary<string, ImageSource> _thumbnailCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _thumbnailsLoading = new(StringComparer.OrdinalIgnoreCase);
    private string? _pendingConversationId;
    private bool _sending;

    public ObservableCollection<PendingAttachment> PendingAttachments { get; } = new();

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
        PendingAttachments.CollectionChanged += (_, _) =>
            PendingList.Visibility = PendingAttachments.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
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
        _chat.PresenceStatusChanged += Chat_PresenceStatusChanged;
        _chat.PresenceSnapshot += Chat_PresenceSnapshot;
        _chat.MessageEdited += Chat_MessageEdited;
        _chat.TypingChanged += Chat_TypingChanged;
        _chat.TypingStopped += Chat_TypingStopped;
        _chat.ReadReceipt += Chat_ReadReceipt;
        _chat.DeliveryReceipt += Chat_DeliveryReceipt;
        Activated += ChatWindow_Activated;
        _chat.ConnectionStateChanged += Chat_ConnectionStateChanged;
        Closed += ChatWindow_Closed;
        // Prepare the emoji picker in idle time so the first click on 😊 opens instantly.
        Loaded += (_, _) => EmojiImageCache.WarmUp(Dispatcher);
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

    /// <summary>
    /// A message arrived: show the chat window and the sender's tab without taking focus away from
    /// whatever the user is doing. The chat stays unread (tab highlighted) until they actually look at it.
    /// </summary>
    public async Task ShowIncomingAsync(ChatConversation conversation)
    {
        var userIsHere = IsUserViewingMessages;
        ShowWithoutActivating();
        conversation = WithPresence(conversation);

        var existing = OpenConversations.FirstOrDefault(item => item.Id.Equals(conversation.Id, StringComparison.OrdinalIgnoreCase));
        var target = existing ?? conversation;
        if (existing == null)
        {
            _suppressTabSelectionEvents = true;
            try
            {
                OpenConversations.Add(conversation);
            }
            finally
            {
                _suppressTabSelectionEvents = false;
            }
        }

        // Bring the new chat to the front tab, unless the user is in this window right now or has a
        // half-written message (switching would send their draft to the wrong person).
        var hasDraft = MessageInput.Text.Length > 0 || PendingAttachments.Count > 0;
        if (!userIsHere && !hasDraft && _currentConversation?.Id.Equals(target.Id, StringComparison.OrdinalIgnoreCase) != true)
        {
            _suppressTabSelectionEvents = true;
            try
            {
                OpenChatTabs.SelectedItem = target;
            }
            finally
            {
                _suppressTabSelectionEvents = false;
            }

            await ActivateConversationAsync(target);
        }

        if (!IsActive)
        {
            // Covered by other windows: lift it on top so the message is seen, without taking the
            // keyboard away from whatever the user is typing in.
            BringToFrontWithoutFocus();
            ChatAttention.FlashTaskbar(this);
        }
    }

    private void BringToFrontWithoutFocus()
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        const uint flags = 0x0001 | 0x0002 | 0x0010; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE
        // Topmost then back: the window ends up above all normal windows. Windows lets a
        // background app do this, unlike activating itself.
        SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, flags);  // HWND_TOPMOST
        if (!Topmost)
        {
            SetWindowPos(handle, new IntPtr(-2), 0, 0, 0, 0, flags);  // HWND_NOTOPMOST
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    private void ShowWithoutActivating()
    {
        if (!IsVisible)
        {
            var showActivated = ShowActivated;
            ShowActivated = false;
            Show();
            ShowActivated = showActivated;
        }
        else if (WindowState == WindowState.Minimized)
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
            {
                ShowWindow(handle, 4); // SW_SHOWNOACTIVATE: restore without taking focus
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private async Task RefreshContactsAsync()
    {
        try
        {
            var contacts = await _chat.SearchUsersAsync(string.Empty);
            IReadOnlyDictionary<string, IReadOnlyList<string>> groupsByEmail;
            try
            {
                // Include the signed-in user so we know which groups they belong to.
                var me = _chat.CurrentUser;
                var lookup = me == null || contacts.Any(contact => contact.EmailAddress.Equals(me.EmailAddress, StringComparison.OrdinalIgnoreCase))
                    ? contacts
                    : contacts.Append(me).ToList();
                groupsByEmail = await _directoryGroups.LoadGroupsByEmailAsync(lookup);
                RosterStatusText.Text = contacts.Count == 0 ? "No directory contacts found." : $"{contacts.Count} contacts from the active directory.";
            }
            catch (Exception ex)
            {
                groupsByEmail = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
                RosterStatusText.Text = $"Showing contacts without directory groups: {ex.Message}";
            }

            // Only show the Messenger groups the signed-in user is a member of.
            var myEmail = _chat.CurrentUser?.EmailAddress.Trim() ?? string.Empty;
            var myGroups = new HashSet<string>(
                groupsByEmail.TryGetValue(myEmail, out var mine) ? mine : Array.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            _allContacts.Clear();
            _allContacts.AddRange(contacts.Select(contact => contact with
            {
                ContactGroups = groupsByEmail.TryGetValue(contact.EmailAddress.Trim(), out var groups)
                    ? groups.Where(myGroups.Contains).ToArray()
                    : Array.Empty<string>(),
                // The server reports presence with each contact; combine it with the live hub cache
                // so a missed snapshot cannot leave everyone showing as offline.
                IsOnline = contact.IsOnline || _chat.IsUserOnline(contact.EmployeeId),
                Presence = CombinePresence(contact)
            }));
            _contactsLoaded = true;
            ApplyContactFilter();
        }
        catch (Exception ex)
        {
            RosterStatusText.Text = "Could not load contacts: " + ex.Message;
        }
    }

    private readonly Dictionary<string, bool> _groupExpanded = new(StringComparer.OrdinalIgnoreCase);
    private bool _contactsShownForSearch;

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
            .SelectMany(contact => (contact.GroupNames.Count == 0 ? new[] { ChatContactGroup.Ungrouped } : contact.GroupNames)
                .Select(group => (Group: group, Contact: contact)))
            .GroupBy(item => item.Group, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key.Equals(ChatContactGroup.Ungrouped, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ChatContactGroup(group.Key, group.Select(item => item.Contact)
                .DistinctBy(contact => contact.EmployeeId)
                .OrderByDescending(contact => contact.IsOnline)
                .ThenBy(contact => contact.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray()))
            .ToArray();

        // Keep whatever the user opened or closed. "Not in any group" starts collapsed;
        // while searching everything is opened so matches are visible.
        if (!_contactsShownForSearch)
        {
            foreach (var existing in ContactGroups)
            {
                _groupExpanded[existing.GroupName] = existing.IsExpanded;
            }
        }

        _contactsShownForSearch = query.Length > 0;

        foreach (var group in grouped)
        {
            group.IsExpanded = query.Length > 0
                || (_groupExpanded.TryGetValue(group.GroupName, out var expanded)
                    ? expanded
                    : !group.GroupName.Equals(ChatContactGroup.Ungrouped, StringComparison.OrdinalIgnoreCase));
        }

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
                FocusComposer();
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
        conversation = WithPresence(conversation);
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

        FocusComposer();
    }

    /// <summary>Put the caret in the message box so the user can type straight away.</summary>
    private void FocusComposer()
    {
        if (ConversationPane.Visibility != Visibility.Visible || _currentConversation == null)
        {
            return;
        }

        Dispatcher.BeginInvoke(new Action(() =>
        {
            // Never focus while another app is in front: that could pull this window forward.
            // The Activated handler focuses the box once the user comes to the chat.
            if (IsActive && MessageInput.IsVisible && MessageInput.IsEnabled)
            {
                MessageInput.Focus();
                Keyboard.Focus(MessageInput);
            }
        }), DispatcherPriority.Input);
    }

    // Clicking anywhere in the open chat (messages, header, empty space) goes back to typing,
    // except when the click was in another text field such as the emoji search box.
    private void ConversationPane_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject; element != null;
             element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.Primitives.ScrollBar)
            {
                return;
            }
        }

        FocusComposer();
    }

    private async Task ActivateConversationAsync(ChatConversation conversation)
    {
        if (_currentConversation?.Id != conversation.Id)
        {
            CancelEdit();
            await StopTypingAsync();
        }

        _currentConversation = conversation;
        ConversationTitleText.Text = conversation.Title;
        UpdateConversationStatus(conversation);
        EmptyState.Visibility = Visibility.Collapsed;
        ConversationPane.Visibility = Visibility.Visible;
        TypingText.Text = string.Empty;
        FocusComposer();
        await LoadMessagesAsync(conversation);
        FocusComposer();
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
        if (_pendingConversationId != null && !_pendingConversationId.Equals(conversation.Id, StringComparison.OrdinalIgnoreCase))
        {
            PendingAttachments.Clear();
            _pendingConversationId = null;
        }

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
                AddMessageItem(ToMessageItem(message));
            }

            ScrollMessagesToEnd();
            // Only count it as read when the user is looking; otherwise the Activated handler does it later.
            var lastMessageId = messages.Count == 0 ? conversation.LastReadMessageId : messages[^1].Id;
            if (lastMessageId > 0 && IsUserViewingMessages)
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
            _allConversations.AddRange(conversations.Select(WithPresence));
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
        if (_currentConversation == null || _sending)
        {
            return;
        }

        var text = MessageInput.Text.Trim();
        if (PendingAttachments.Count == 0 && text.Length == 0)
        {
            return;
        }

        if (_editingMessage != null)
        {
            await SaveEditAsync();
            return;
        }

        var conversation = _currentConversation;
        _sending = true;
        SendButton.IsEnabled = false;
        try
        {
            await StopTypingAsync();
            if (PendingAttachments.Count == 0)
            {
                await _chat.SendMessageAsync(conversation.Id, text);
                MessageInput.Clear();
            }
            else
            {
                // The typed text goes out as the caption of the first file, like WhatsApp.
                var caption = text;
                foreach (var pending in PendingAttachments.ToList())
                {
                    ConversationStatusText.Text = $"Sending {pending.FileName}…";
                    var sent = await _chat.SendAttachmentAsync(conversation.Id, pending.FileName, pending.ReadContent(), pending.ContentType, caption);
                    caption = string.Empty;
                    MessageInput.Clear();
                    PendingAttachments.Remove(pending);
                    if (_currentConversation?.Id == conversation.Id && Messages.All(item => item.Id != sent.Id))
                    {
                        AddMessageItem(ToMessageItem(sent));
                        ScrollMessagesToEnd();
                    }
                }

                _pendingConversationId = null;
                UpdateConversationStatus(conversation);
            }

            MessageInput.Focus();
        }
        catch (Exception ex)
        {
            ConversationStatusText.Text = ex.Message;
        }
        finally
        {
            _sending = false;
            SendButton.IsEnabled = true;
        }
    }

    // PreviewKeyDown, not KeyDown: a TextBox with AcceptsReturn consumes Enter itself (inserting a
    // newline) before KeyDown fires. Enter sends; Shift+Enter falls through and inserts a new line.
    private async void MessageInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && TryPasteAttachments())
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _editingMessage != null)
        {
            e.Handled = true;
            CancelEdit();
            return;
        }

        // Up in an empty box edits my last message, like Slack / Teams.
        if (e.Key == Key.Up && MessageInput.Text.Length == 0 && _editingMessage == null && PendingAttachments.Count == 0)
        {
            var last = Messages.LastOrDefault(item => item.CanEdit);
            if (last != null)
            {
                e.Handled = true;
                BeginEdit(last);
            }

            return;
        }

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
        if (_editingMessage != null)
        {
            // Correcting an old message is not "typing" a new one.
            return;
        }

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
                    AddMessageItem(ToMessageItem(message));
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

    // ---------------------------------------------------------------- presence (online / away / offline)

    private ChatPresence CombinePresence(ChatUser contact)
    {
        var live = _chat.GetPresence(contact.EmployeeId);
        if (live != ChatPresence.Offline)
        {
            return live;
        }

        // Hub snapshot not in yet: fall back to what the server put on the contact.
        return contact.Presence != ChatPresence.Offline ? contact.Presence
            : contact.IsOnline ? ChatPresence.Online
            : ChatPresence.Offline;
    }

    /// <summary>Direct chat: the other person's presence. Group: the most present member.</summary>
    private ChatConversation WithPresence(ChatConversation conversation)
    {
        ChatPresence presence;
        if (conversation.ParticipantIds is { Count: > 0 } ids)
        {
            presence = ids.Select(_chat.GetPresence).DefaultIfEmpty(ChatPresence.Offline).Max();
        }
        else
        {
            // Older chat service without participant ids.
            presence = conversation.HasOnlineParticipant ? ChatPresence.Online : ChatPresence.Offline;
        }

        return conversation.Presence == presence ? conversation : conversation with { Presence = presence };
    }

    private void Chat_PresenceStatusChanged(string employeeId, ChatPresence presence)
    {
        Dispatcher.BeginInvoke(new Action(ApplyPresence), DispatcherPriority.Background);
    }

    private void Chat_PresenceSnapshot(IReadOnlyList<string> onlineEmployeeIds)
    {
        Dispatcher.BeginInvoke(new Action(ApplyPresence), DispatcherPriority.Background);
    }

    private bool _presenceRefreshQueued;

    /// <summary>
    /// Repaints every presence badge from the live hub cache. Purely local (no server round trip),
    /// and several changes arriving together collapse into one repaint.
    /// </summary>
    private void ApplyPresence()
    {
        if (_presenceRefreshQueued)
        {
            return;
        }

        _presenceRefreshQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _presenceRefreshQueued = false;
            var contactsChanged = false;
            for (var index = 0; index < _allContacts.Count; index++)
            {
                var contact = _allContacts[index];
                var presence = _chat.GetPresence(contact.EmployeeId);
                if (presence != contact.Presence)
                {
                    _allContacts[index] = contact with { Presence = presence, IsOnline = presence != ChatPresence.Offline };
                    contactsChanged = true;
                }
            }

            if (contactsChanged && _contactsLoaded)
            {
                ApplyContactFilter();
            }

            var conversationsChanged = false;
            for (var index = 0; index < _allConversations.Count; index++)
            {
                var updated = WithPresence(_allConversations[index]);
                if (!ReferenceEquals(updated, _allConversations[index]))
                {
                    _allConversations[index] = updated;
                    conversationsChanged = true;
                }
            }

            if (!conversationsChanged)
            {
                return;
            }

            ApplyConversationFilter(_currentConversation?.Id);
            _suppressTabSelectionEvents = true;
            try
            {
                var activeTabId = (OpenChatTabs.SelectedItem as ChatConversation)?.Id;
                for (var index = 0; index < OpenConversations.Count; index++)
                {
                    var updated = WithPresence(OpenConversations[index]);
                    if (!ReferenceEquals(updated, OpenConversations[index]))
                    {
                        OpenConversations[index] = updated;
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

            if (_currentConversation != null)
            {
                _currentConversation = WithPresence(_currentConversation);
                UpdateConversationStatus(_currentConversation);
            }
        }), DispatcherPriority.Background);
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
        // Coming back to the chat window: ready to type, unless the user was in another text field.
        if (Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase focused || ReferenceEquals(focused, MessageInput))
        {
            FocusComposer();
        }

        var conversation = _currentConversation;
        if (conversation == null || Messages.Count == 0)
        {
            return;
        }

        try
        {
            var lastStored = Messages.LastOrDefault(item => !item.IsSystem);
            if (lastStored == null)
            {
                return;
            }

            await _chat.MarkReadAsync(conversation.Id, lastStored.Id);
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
        var withPresence = WithPresence(conversation);
        ConversationPresence.Presence = withPresence.Presence;
        if (conversation.IsGroup)
        {
            ConversationStatusText.Text = conversation.Participants;
        }
        else
        {
            ConversationStatusText.Text = withPresence.PresenceText;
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
            message.RecipientCount,
            message.AttachmentId,
            message.AttachmentName,
            message.AttachmentSize,
            message.AttachmentContentType,
            ShowSender: !isMine && _currentConversation?.IsGroup == true,
            Thumbnail: message.AttachmentId != null && _thumbnailCache.TryGetValue(message.AttachmentId, out var cached) ? cached : null,
            EditedAtUtc: message.EditedAtUtc);
    }

    // ---------------------------------------------------------------- attachments

    private void AddMessageItem(ChatMessageItem item)
    {
        Messages.Add(item);
        if (item.IsImage && item.Thumbnail == null)
        {
            _ = LoadThumbnailAsync(item.AttachmentId!);
        }
    }

    private async Task LoadThumbnailAsync(string attachmentId)
    {
        if (!_thumbnailsLoading.Add(attachmentId))
        {
            return;
        }

        try
        {
            var bytes = await _chat.DownloadAttachmentAsync(attachmentId);
            var image = LoadBitmap(bytes, 600);
            _thumbnailCache[attachmentId] = image;
            for (var index = 0; index < Messages.Count; index++)
            {
                if (attachmentId.Equals(Messages[index].AttachmentId, StringComparison.OrdinalIgnoreCase))
                {
                    Messages[index] = Messages[index] with { Thumbnail = image };
                }
            }
        }
        catch
        {
            // Leave the "Loading image…" placeholder; clicking still opens the file.
        }
        finally
        {
            _thumbnailsLoading.Remove(attachmentId);
        }
    }

    private static BitmapSource LoadBitmap(byte[] bytes, int maxWidth)
    {
        using (var probe = new MemoryStream(bytes))
        {
            var frame = BitmapDecoder.Create(probe, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            if (frame.PixelWidth <= maxWidth)
            {
                frame.Freeze();
                return frame;
            }
        }

        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = maxWidth;
        image.StreamSource = new MemoryStream(bytes);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private async void Attachment_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChatMessageItem item } && item.HasAttachment)
        {
            e.Handled = true;
            await OpenAttachmentAsync(item);
        }
    }

    private async void OpenAttachmentMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChatMessageItem item } && item.HasAttachment)
        {
            await OpenAttachmentAsync(item);
        }
    }

    private async Task OpenAttachmentAsync(ChatMessageItem item)
    {
        try
        {
            var folder = Path.Combine(Path.GetTempPath(), "7PiChat", item.AttachmentId!);
            var path = Path.Combine(folder, SafeLocalFileName(item.AttachmentName));
            if (!File.Exists(path))
            {
                ConversationStatusText.Text = $"Downloading {item.AttachmentName}…";
                var bytes = await _chat.DownloadAttachmentAsync(item.AttachmentId!);
                Directory.CreateDirectory(folder);
                await File.WriteAllBytesAsync(path, bytes);
                if (_currentConversation != null)
                {
                    UpdateConversationStatus(_currentConversation);
                }
            }

            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ConversationStatusText.Text = "Could not open the file: " + ex.Message;
        }
    }

    private async void SaveAttachmentMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ChatMessageItem item } || !item.HasAttachment)
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = SafeLocalFileName(item.AttachmentName),
            Filter = "All files (*.*)|*.*",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var bytes = await _chat.DownloadAttachmentAsync(item.AttachmentId!);
            await File.WriteAllBytesAsync(dialog.FileName, bytes);
            ConversationStatusText.Text = "Saved " + Path.GetFileName(dialog.FileName);
        }
        catch (Exception ex)
        {
            ConversationStatusText.Text = "Could not save the file: " + ex.Message;
        }
    }

    private void CopyMessageMenu_Click(object sender, RoutedEventArgs e)
    {
        // Part of the message highlighted: copy just that; otherwise the whole message.
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: ChatMessageText { HasSelection: true } text } })
        {
            text.CopySelection();
            return;
        }

        if (sender is FrameworkElement { DataContext: ChatMessageItem item } && item.HasBody)
        {
            try
            {
                Clipboard.SetText(item.Body);
            }
            catch
            {
            }
        }
    }

    // ---------------------------------------------------------------- editing sent messages

    private ChatMessageItem? _editingMessage;
    private string _draftBeforeEdit = string.Empty;

    private void EditMessageMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChatMessageItem item } && item.CanEdit)
        {
            BeginEdit(item);
        }
    }

    private void CancelEdit_Click(object sender, RoutedEventArgs e)
    {
        CancelEdit();
        FocusComposer();
    }

    private async void BeginEdit(ChatMessageItem item)
    {
        if (_editingMessage == null)
        {
            _draftBeforeEdit = MessageInput.Text;
            await StopTypingAsync();
        }

        _editingMessage = item;
        EditOriginalText.Text = item.Body.ReplaceLineEndings(" ");
        EditBanner.Visibility = Visibility.Visible;
        SendButton.Content = "Save";
        MessageInput.Text = item.Body;
        MessageInput.CaretIndex = MessageInput.Text.Length;
        MessageInput.Focus();
    }

    private void CancelEdit()
    {
        if (_editingMessage == null)
        {
            return;
        }

        _editingMessage = null;
        EditBanner.Visibility = Visibility.Collapsed;
        SendButton.Content = "Send";
        MessageInput.Text = _draftBeforeEdit;
        MessageInput.CaretIndex = MessageInput.Text.Length;
        _draftBeforeEdit = string.Empty;
    }

    private async Task SaveEditAsync()
    {
        var item = _editingMessage;
        var conversation = _currentConversation;
        if (item == null || conversation == null)
        {
            CancelEdit();
            return;
        }

        var text = MessageInput.Text.Trim();
        if (text == item.Body.Trim())
        {
            CancelEdit();
            return;
        }

        if (text.Length == 0 && !item.HasAttachment)
        {
            ConversationStatusText.Text = "A message cannot be empty. Press Esc to keep it as it was.";
            return;
        }

        _sending = true;
        SendButton.IsEnabled = false;
        try
        {
            await _chat.EditMessageAsync(conversation.Id, item.Id, text);
            ApplyEdit(new ChatMessageEdit(conversation.Id, item.Id, text, DateTime.UtcNow));
            CancelEdit();
            UpdateConversationStatus(conversation);
        }
        catch (Exception ex)
        {
            ConversationStatusText.Text = "Could not edit the message: " + HubErrorText(ex);
        }
        finally
        {
            _sending = false;
            SendButton.IsEnabled = true;
            MessageInput.Focus();
        }
    }

    private void Chat_MessageEdited(ChatMessageEdit edit)
    {
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            ApplyEdit(edit);
            // The chat list preview may show the old text.
            await RefreshConversationsAsync(_currentConversation?.Id);
        }));
    }

    private void ApplyEdit(ChatMessageEdit edit)
    {
        if (_currentConversation?.Id.Equals(edit.ConversationId, StringComparison.OrdinalIgnoreCase) != true)
        {
            return;
        }

        for (var index = 0; index < Messages.Count; index++)
        {
            if (Messages[index].Id == edit.MessageId && !Messages[index].IsSystem)
            {
                Messages[index] = Messages[index] with { Body = edit.Body, EditedAtUtc = edit.EditedAtUtc };
                break;
            }
        }
    }

    private static string SafeLocalFileName(string? name)
    {
        var fileName = Path.GetFileName(name ?? string.Empty);
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            fileName = fileName.Replace(invalid, '_');
        }

        return string.IsNullOrWhiteSpace(fileName) ? "file" : fileName;
    }

    private void AttachButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentConversation == null)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Send files",
            Multiselect = true,
            Filter = "All files (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) == true)
        {
            foreach (var path in dialog.FileNames)
            {
                AddPendingFile(path);
            }

            MessageInput.Focus();
        }
    }

    private void AddPendingFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return;
            }

            if (info.Length == 0 || info.Length > ChatFileTypes.MaxAttachmentBytes)
            {
                ConversationStatusText.Text = info.Length == 0
                    ? $"{info.Name} is empty."
                    : $"{info.Name} is {ChatFileTypes.FormatSize(info.Length)}; files are limited to {ChatFileTypes.FormatSize(ChatFileTypes.MaxAttachmentBytes)}.";
                return;
            }

            var contentType = ChatFileTypes.ContentTypeFor(info.Name);
            ImageSource? preview = null;
            if (ChatFileTypes.IsPreviewableImage(contentType))
            {
                try
                {
                    preview = LoadBitmap(File.ReadAllBytes(path), 200);
                }
                catch
                {
                }
            }

            AddPending(new PendingAttachment
            {
                FileName = info.Name,
                ContentType = contentType,
                Size = info.Length,
                FilePath = info.FullName,
                Preview = preview
            });
        }
        catch (Exception ex)
        {
            ConversationStatusText.Text = "Could not add the file: " + ex.Message;
        }
    }

    private void AddPending(PendingAttachment attachment)
    {
        _pendingConversationId = _currentConversation?.Id;
        PendingAttachments.Add(attachment);
    }

    private void RemovePending_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PendingAttachment attachment })
        {
            PendingAttachments.Remove(attachment);
        }
    }

    private void ConversationPane_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && _currentConversation != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void ConversationPane_Drop(object sender, DragEventArgs e)
    {
        if (_currentConversation != null && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var path in files.Where(File.Exists))
            {
                AddPendingFile(path);
            }

            MessageInput.Focus();
        }
    }

    // Ctrl+V: an image on the clipboard (screenshot) or copied files become pending attachments.
    private bool TryPasteAttachments()
    {
        if (_currentConversation == null)
        {
            return false;
        }

        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                foreach (var path in Clipboard.GetFileDropList().Cast<string>().Where(File.Exists))
                {
                    AddPendingFile(path);
                }

                return true;
            }

            var image = TryReadClipboardImage("Pasted image");
            if (image != null)
            {
                AddPending(image);
                return true;
            }
        }
        catch
        {
            // Clipboard busy: fall back to a normal text paste.
        }

        return false;
    }

    private static PendingAttachment? TryReadClipboardImage(string namePrefix)
    {
        try
        {
            byte[]? png = null;
            if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream pngStream)
            {
                png = pngStream.ToArray();
            }
            else if (Clipboard.ContainsImage() && Clipboard.GetImage() is BitmapSource source)
            {
                // Drop the alpha channel: clipboard DIBs often carry a bogus one that renders as black/transparent.
                var opaque = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(opaque));
                using var output = new MemoryStream();
                encoder.Save(output);
                png = output.ToArray();
            }

            if (png == null || png.Length == 0)
            {
                return null;
            }

            return new PendingAttachment
            {
                FileName = $"{namePrefix} {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png",
                ContentType = "image/png",
                Size = png.Length,
                Content = png,
                Preview = LoadBitmap(png, 200)
            };
        }
        catch
        {
            return null;
        }
    }

    // Snip & Sketch: our own capture overlay, then the sketch editor; the result becomes a pending attachment.
    private async void SnipButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentConversation == null)
        {
            return;
        }

        BitmapSource? snip;
        var wasVisible = IsVisible;
        try
        {
            // Get the chat window out of the way so the user can capture what is behind it.
            if (wasVisible)
            {
                Hide();
                await Task.Delay(250);
            }

            snip = SnipOverlayWindow.CaptureRegion();
        }
        catch (Exception ex)
        {
            snip = null;
            ConversationStatusText.Text = "Could not capture the screen: " + ex.Message;
        }
        finally
        {
            if (wasVisible)
            {
                Show();
            }
        }

        if (snip == null)
        {
            Activate();
            return;
        }

        var editor = new SketchEditorWindow(snip) { Owner = this };
        if (editor.ShowDialog() == true && editor.ResultPng is { Length: > 0 } png && _currentConversation != null)
        {
            AddPending(new PendingAttachment
            {
                FileName = $"Screenshot {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png",
                ContentType = "image/png",
                Size = png.Length,
                Content = png,
                Preview = LoadBitmap(png, 200)
            });
        }

        Activate();
        MessageInput.Focus();
    }

    // ---------------------------------------------------------------- buzz ("get attention")

    private async void BuzzButton_Click(object sender, RoutedEventArgs e)
    {
        var conversation = _currentConversation;
        if (conversation == null)
        {
            return;
        }

        BuzzButton.IsEnabled = false;
        try
        {
            var result = await _chat.BuzzAsync(conversation.Id);
            if (!IsCurrentConversation(conversation.Id))
            {
                return;
            }

            if (result.Delivered == 0)
            {
                AddNotice(conversation.IsGroup
                    ? "📢 Nobody in this group is online to get your buzz"
                    : $"📢 {conversation.Title} is offline, so the buzz was not delivered");
            }
            else
            {
                AddNotice(conversation.IsGroup
                    ? $"📢 You requested attention from {result.Delivered} online member{(result.Delivered == 1 ? string.Empty : "s")}"
                    : $"📢 You requested {conversation.Title}'s attention");
            }
        }
        catch (Exception ex)
        {
            ConversationStatusText.Text = HubErrorText(ex);
        }
        finally
        {
            // Matches the server's cooldown so the button can't be hammered.
            await Task.Delay(TimeSpan.FromSeconds(3));
            BuzzButton.IsEnabled = true;
        }
    }

    private static string HubErrorText(Exception ex)
    {
        const string marker = "HubException: ";
        var index = ex.Message.IndexOf(marker, StringComparison.Ordinal);
        return index >= 0 ? ex.Message[(index + marker.Length)..] : "Could not send the buzz: " + ex.Message;
    }

    // Refreshing the conversation list swaps in new conversation objects, so compare by id.
    private bool IsCurrentConversation(string conversationId) =>
        _currentConversation?.Id.Equals(conversationId, StringComparison.OrdinalIgnoreCase) == true;

    private void AddNotice(string text)
    {
        Messages.Add(ChatMessageItem.Notice(text));
        ScrollMessagesToEnd();
    }

    /// <summary>Someone buzzed this conversation: bring the chat to the front, shake it, play a sound and flash the taskbar.</summary>
    public void ShowBuzz(ChatBuzz buzz)
    {
        if (_currentConversation?.Id.Equals(buzz.ConversationId, StringComparison.OrdinalIgnoreCase) == true)
        {
            AddNotice($"📢 {buzz.SenderDisplayName} is requesting your attention");
        }

        ChatAttention.Grab(this);
    }

    // ---------------------------------------------------------------- emoji

    private void EmojiButton_Click(object sender, RoutedEventArgs e)
    {
        if (EmojiPopup.IsOpen)
        {
            EmojiPopup.IsOpen = false;
            return;
        }

        EmojiPickerPanel.EnsureLoaded();
        EmojiPickerPanel.RefreshRecent();
        EmojiPopup.IsOpen = true;
    }

    private void MessageInputBorder_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Clicking the padding around the input still puts the caret in it.
        MessageInput.Focus();
        MessageInput.CaretIndex = MessageInput.Text.Length;
    }

    private void EmojiPickerPanel_EmojiPicked(object? sender, string emoji)
    {
        var start = MessageInput.SelectionStart;
        MessageInput.SelectedText = emoji;
        MessageInput.SelectionLength = 0;
        MessageInput.SelectionStart = start + emoji.Length;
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
        _chat.PresenceStatusChanged -= Chat_PresenceStatusChanged;
        _chat.PresenceSnapshot -= Chat_PresenceSnapshot;
        _chat.MessageEdited -= Chat_MessageEdited;
        _chat.TypingChanged -= Chat_TypingChanged;
        _chat.TypingStopped -= Chat_TypingStopped;
        _chat.ReadReceipt -= Chat_ReadReceipt;
        _chat.DeliveryReceipt -= Chat_DeliveryReceipt;
        _chat.ConnectionStateChanged -= Chat_ConnectionStateChanged;
    }
}
