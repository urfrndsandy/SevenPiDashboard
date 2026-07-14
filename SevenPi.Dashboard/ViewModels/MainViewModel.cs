using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly IAuthenticationService _authenticationService;
    private readonly IDashboardSummaryService _summaryService;
    private readonly IMessageTransport _messageTransport;
    private DashboardSummary? _summary;
    private AuthenticatedUser? _currentUser;
    private string _statusMessage = "Use your email address. Password is not enforced yet because the legacy app did not have password validation.";
    private Visibility _loginVisibility = Visibility.Visible;
    private Visibility _dashboardVisibility = Visibility.Collapsed;

    public MainViewModel(IAuthenticationService authenticationService, IDashboardSummaryService summaryService, IMessageTransport messageTransport)
    {
        _authenticationService = authenticationService;
        _summaryService = summaryService;
        _messageTransport = messageTransport;
        _messageTransport.MessageReceived += (_, message) => Messages.Insert(0, message);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AuthenticatedUser? CurrentUser
    {
        get => _currentUser;
        private set => SetField(ref _currentUser, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetField(ref _statusMessage, value);
    }

    public DashboardSummary? Summary
    {
        get => _summary;
        private set => SetField(ref _summary, value);
    }

    public Visibility LoginVisibility
    {
        get => _loginVisibility;
        private set => SetField(ref _loginVisibility, value);
    }

    public Visibility DashboardVisibility
    {
        get => _dashboardVisibility;
        private set => SetField(ref _dashboardVisibility, value);
    }

    public ObservableCollection<DashboardMetric> Metrics { get; } = new();
    public ObservableCollection<ShipmentEvent> Shipments { get; } = new();
    public ObservableCollection<WorkQueueItem> WorkItems { get; } = new();
    public ObservableCollection<ProjectEmailItem> Emails { get; } = new();
    public ObservableCollection<UserMessage> Messages { get; } = new();

    public bool Login(string emailAddress, string password)
    {
        StatusMessage = "Checking employee record...";
        var result = _authenticationService.Authenticate(emailAddress, password);
        if (!result.Succeeded || result.User == null)
        {
            StatusMessage = result.Message;
            return false;
        }

        try
        {
            CurrentUser = result.User;
            StatusMessage = "Loading live work summary...";
            Summary = _summaryService.BuildFor(result.User);
            Replace(Metrics, Summary.Metrics);
            Replace(Shipments, Summary.Shipments);
            Replace(WorkItems, Summary.WorkItems);
            Replace(Emails, Summary.Emails);
            Replace(Messages, Summary.Messages.Concat(_messageTransport.RecentMessages()));
            LoginVisibility = Visibility.Collapsed;
            DashboardVisibility = Visibility.Visible;
            StatusMessage = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = "Login succeeded, but live dashboard data could not be loaded: " + ex.Message;
            return false;
        }
    }

    public bool RefreshCurrentSummary()
    {
        if (CurrentUser == null)
        {
            return false;
        }

        try
        {
            Summary = _summaryService.BuildFor(CurrentUser);
            Replace(Metrics, Summary.Metrics);
            Replace(Shipments, Summary.Shipments);
            Replace(WorkItems, Summary.WorkItems);
            Replace(Emails, Summary.Emails);
            Replace(Messages, Summary.Messages.Concat(_messageTransport.RecentMessages()));
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = "Live dashboard data could not be refreshed: " + ex.Message;
            return false;
        }
    }

    public void Logout()
    {
        CurrentUser = null;
        Summary = null;
        Metrics.Clear();
        Shipments.Clear();
        WorkItems.Clear();
        Emails.Clear();
        Messages.Clear();
        StatusMessage = "Use your email address. Password is not enforced yet because the legacy app did not have password validation.";
        LoginVisibility = Visibility.Visible;
        DashboardVisibility = Visibility.Collapsed;
    }

    public void SendMessage(string title, string body)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(body))
        {
            return;
        }

        _messageTransport.SendLocal(title.Trim(), body.Trim(), "Manual");
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> source)
    {
        target.Clear();
        foreach (var item in source)
        {
            target.Add(item);
        }
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

