using System.Windows;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class ChatParticipantPickerWindow : Window
{
    private readonly ChatClientService _chat;
    private readonly bool _isGroup;
    private int _searchGeneration;

    public ChatParticipantPickerWindow(ChatClientService chat, bool isGroup)
    {
        InitializeComponent();
        _chat = chat;
        _isGroup = isGroup;
        HeadingText.Text = isGroup ? "New group chat" : "New direct chat";
        DescriptionText.Text = isGroup
            ? "Choose 2 to 49 employees. You can optionally add a group name."
            : "Choose an employee to start a direct conversation.";
        GroupTitleBox.Visibility = isGroup ? Visibility.Visible : Visibility.Collapsed;
        GroupTitleBox.ToolTip = "Group name (optional)";
        CreateButton.Content = isGroup ? "Create group" : "Start chat";
        Loaded += async (_, _) => await LoadUsersAsync();
    }

    public string? GroupTitle => GroupTitleBox.Text.Trim();
    public IReadOnlyList<ChatUser> SelectedUsers => UsersList.SelectedItems.Cast<ChatUser>().ToArray();

    private async void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        await LoadUsersAsync();
    }

    private async Task LoadUsersAsync()
    {
        var generation = Interlocked.Increment(ref _searchGeneration);
        StatusText.Text = "Searching employees…";
        try
        {
            var users = await _chat.SearchUsersAsync(SearchBox.Text);
            if (generation != _searchGeneration)
            {
                return;
            }

            UsersList.ItemsSource = users;
            StatusText.Text = users.Count == 0 ? "No employees found." : $"{users.Count} employees";
        }
        catch (Exception ex)
        {
            if (generation == _searchGeneration)
            {
                StatusText.Text = ex.Message;
            }
        }
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedUsers;
        if (_isGroup ? selected.Count < 2 : selected.Count != 1)
        {
            StatusText.Text = _isGroup ? "Select at least two employees." : "Select one employee.";
            return;
        }

        if (GroupTitleBox.Text.Trim().Length > 120)
        {
            StatusText.Text = "Group names are limited to 120 characters.";
            return;
        }

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
