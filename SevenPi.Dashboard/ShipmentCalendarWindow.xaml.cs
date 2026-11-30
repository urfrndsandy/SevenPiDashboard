using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class ShipmentCalendarWindow : Window
{
    private static readonly Dictionary<string, TeamVisual> TeamConfig = new(StringComparer.OrdinalIgnoreCase)
    {
        ["A"] = new("Aldrin", Color.FromRgb(26, 115, 232)),
        ["V"] = new("Vijay", Color.FromRgb(15, 157, 88)),
        ["S"] = new("Selva", Color.FromRgb(251, 188, 5)),
        ["T"] = new("Taj", Color.FromRgb(234, 67, 53)),
        ["N"] = new("Nithin", Color.FromRgb(168, 85, 247)),
        ["UNKNOWN"] = new("Unassigned", Color.FromRgb(154, 160, 166))
    };

    private readonly IWorkService _workService;
    private readonly AuthenticatedUser _user;
    private readonly IShipmentEventService _shipmentEventService;
    private DateTime _visibleMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime _selectedDate = DateTime.Today;
    private string? _activeTeam;
    private List<CalendarShipment> _visibleShipments = new();

    public ShipmentCalendarWindow(IWorkService workService, AuthenticatedUser user)
    {
        InitializeComponent();
        _workService = workService;
        _user = user;
        var settings = new DatabaseSettings();
        _shipmentEventService = new MySqlShipmentEventService(new DbConnectionFactory(settings));
        BuildWeekHeaders();
        BuildTeamLegend();
        LoadMonth();
    }

    private void BuildWeekHeaders()
    {
        WeekHeaderGrid.Children.Clear();
        foreach (var day in new[] { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" })
        {
            WeekHeaderGrid.Children.Add(new TextBlock
            {
                Text = day,
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
    }

    private void BuildTeamLegend()
    {
        TeamLegend.Children.Clear();
        foreach (var key in new[] { "A", "V", "S", "T", "N" })
        {
            var team = TeamConfig[key];
            var button = new Button
            {
                Tag = key,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                Foreground = Brushes.White,
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 12, 0),
                Cursor = Cursors.Hand,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(team.Color), Margin = new Thickness(0, 0, 6, 0) },
                        new TextBlock { Text = team.Name, Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold }
                    }
                }
            };
            button.Click += TeamLegend_Click;
            TeamLegend.Children.Add(button);
        }

        var clear = new Button
        {
            Content = "Clear",
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            Padding = new Thickness(8, 4, 8, 4),
            Cursor = Cursors.Hand
        };
        clear.Click += (_, _) => { _activeTeam = null; RenderMonth(StartOfCalendar(_visibleMonth)); SelectDay(_selectedDate); };
        TeamLegend.Children.Add(clear);
    }

    private void TeamLegend_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string team })
        {
            _activeTeam = _activeTeam == team ? null : team;
            RenderMonth(StartOfCalendar(_visibleMonth));
            SelectDay(_selectedDate);
        }
    }

    private void LoadMonth()
    {
        var firstVisible = StartOfCalendar(_visibleMonth);
        var lastVisible = firstVisible.AddDays(41);
        _visibleShipments = _workService.LoadCalendarShipments(firstVisible, lastVisible).ToList();
        MonthTitle.Text = _visibleMonth.ToString("MMMM yyyy");
        RenderMonth(firstVisible);
        SelectDay(_selectedDate.Month == _visibleMonth.Month && _selectedDate.Year == _visibleMonth.Year ? _selectedDate : _visibleMonth);
    }

    private void RenderMonth(DateTime firstVisible)
    {
        MonthGrid.Children.Clear();
        for (var i = 0; i < 42; i++)
        {
            var date = firstVisible.AddDays(i);
            MonthGrid.Children.Add(CreateDayCell(date));
        }
    }

    private Border CreateDayCell(DateTime date)
    {
        var shipments = FilterTeam(_visibleShipments.Where(item => item.DueDate.Date == date.Date)).ToList();
        var inMonth = date.Month == _visibleMonth.Month;
        var isToday = date.Date == DateTime.Today;
        var isSunday = date.DayOfWeek == DayOfWeek.Sunday;
        var isSaturday = date.DayOfWeek == DayOfWeek.Saturday;

        var cellColor = isSunday ? Color.FromRgb(51, 25, 43) : isSaturday ? Color.FromRgb(73, 66, 34) : Color.FromRgb(31, 41, 55);
        if (!inMonth)
        {
            cellColor = Color.FromRgb(20, 28, 41);
        }

        var border = new Border
        {
            Tag = date,
            Margin = new Thickness(3),
            Padding = new Thickness(7),
            CornerRadius = new CornerRadius(8),
            BorderThickness = isToday ? new Thickness(2) : new Thickness(1),
            BorderBrush = new SolidColorBrush(isToday ? Color.FromRgb(56, 189, 248) : Color.FromRgb(22, 30, 44)),
            Background = new SolidColorBrush(cellColor),
            Cursor = Cursors.Hand
        };
        border.MouseLeftButtonUp += DayCell_Click;

        var stack = new StackPanel();
        var header = new Grid { Margin = new Thickness(0, 0, 0, 6), Height = 22 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dayText = new TextBlock
        {
            Text = date.Day.ToString(),
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(inMonth ? Colors.White : Color.FromRgb(100, 116, 139)),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(dayText, 0);
        header.Children.Add(dayText);

        var createButton = new Button
        {
            Tag = date,
            Width = 24,
            Height = 22,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 6, 0),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = "Create shipment on " + date.ToString("dd MMM yyyy"),
            Content = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Color.FromRgb(34, 197, 94)),
                Child = new TextBlock
                {
                    Text = "+",
                    Foreground = Brushes.White,
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, -2, 0, 0)
                }
            }
        };
        createButton.Click += CreateShipmentForDate_Click;
        Grid.SetColumn(createButton, 2);
        header.Children.Add(createButton);

        if (shipments.Count > 0)
        {
            var count = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(26, 115, 232)),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6, 1, 6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = shipments.Count.ToString(), FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
            };
            Grid.SetColumn(count, 3);
            header.Children.Add(count);
        }
        stack.Children.Add(header);

        foreach (var shipment in shipments.Take(5))
        {
            var team = VisualFor(shipment.TeamKey);
            stack.Children.Add(new Border
            {
                Background = new SolidColorBrush(team.Color),
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 0, 4),
                Padding = new Thickness(6, 4, 6, 4),
                ToolTip = shipment.Project + "\n" + shipment.Shipment + "\n" + shipment.Metadata,
                Child = new TextBlock
                {
                    Text = ShortText(shipment.Project),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            });
        }

        if (shipments.Count > 5)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "+" + (shipments.Count - 5) + " more",
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            });
        }

        border.Child = stack;
        return border;
    }

    private IEnumerable<CalendarShipment> FilterTeam(IEnumerable<CalendarShipment> shipments)
    {
        return string.IsNullOrWhiteSpace(_activeTeam) ? shipments : shipments.Where(item => item.TeamKey == _activeTeam);
    }

    private void DayCell_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { Tag: DateTime date })
        {
            SelectDay(date);
        }
    }

    private void SelectDay(DateTime date)
    {
        _selectedDate = date.Date;
        var shipments = FilterTeam(_visibleShipments.Where(item => item.DueDate.Date == _selectedDate)).ToList();
        SelectedDayTitle.Text = _selectedDate.ToString("dddd, dd MMM yyyy");
        SelectedDayCount.Text = shipments.Count == 1 ? "1 shipment" : shipments.Count + " shipments";
        SelectedDayList.ItemsSource = shipments.Select(item => new CalendarDetailItem(item)).ToList();
    }



    private void SelectedDayList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedDayList.SelectedItem is CalendarDetailItem item)
        {
            OpenEditShipment(item.EventId);
        }
    }

    private void AssignSelectedShipment_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDayList.SelectedItem is CalendarDetailItem item)
        {
            OpenAssignWork(item);
            return;
        }

        MessageBox.Show("Select a shipment first.", "Assign Work", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void EditSelectedShipment_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDayList.SelectedItem is CalendarDetailItem item)
        {
            OpenEditShipment(item.EventId);
            return;
        }

        MessageBox.Show("Select a shipment first.", "Edit Shipment", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenAssignWork(CalendarDetailItem item)
    {
        var window = new AssignWorkWindow(_workService, item.ToAssignmentTarget()) { Owner = this };
        if (window.ShowDialog() == true)
        {
            LoadMonth();
            SelectDay(_selectedDate);
        }
    }

    private void OpenEditShipment(int eventId)
    {
        var window = new EditShipmentWindow(_shipmentEventService, eventId) { Owner = this };
        if (window.ShowDialog() == true)
        {
            LoadMonth();
            SelectDay(_selectedDate);
        }
    }
    private void CreateShipment_Click(object sender, RoutedEventArgs e)
    {
        OpenCreateShipment(_selectedDate);
    }

    private void CreateShipmentForDate_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: DateTime date })
        {
            OpenCreateShipment(date);
        }
    }

    private void OpenCreateShipment(DateTime date)
    {
        _selectedDate = date.Date;
        var window = new CreateShipmentWindow(_shipmentEventService, _user, _selectedDate) { Owner = this };
        if (window.ShowDialog() == true)
        {
            _visibleMonth = new DateTime(_selectedDate.Year, _selectedDate.Month, 1);
            LoadMonth();
            SelectDay(_selectedDate);
        }
    }

    private void PreviousMonth_Click(object sender, RoutedEventArgs e)
    {
        _visibleMonth = _visibleMonth.AddMonths(-1);
        LoadMonth();
    }

    private void NextMonth_Click(object sender, RoutedEventArgs e)
    {
        _visibleMonth = _visibleMonth.AddMonths(1);
        LoadMonth();
    }

    private void Today_Click(object sender, RoutedEventArgs e)
    {
        _visibleMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _selectedDate = DateTime.Today;
        LoadMonth();
    }

    private static DateTime StartOfCalendar(DateTime month)
    {
        var first = new DateTime(month.Year, month.Month, 1);
        return first.AddDays(-(int)first.DayOfWeek);
    }

    private static TeamVisual VisualFor(string teamKey)
    {
        return TeamConfig.TryGetValue(teamKey, out var team) ? team : TeamConfig["UNKNOWN"];
    }

    private static string ShortText(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Shipment";
        }
        return value.Length <= 28 ? value : value[..28] + "...";
    }

    private sealed record TeamVisual(string Name, System.Windows.Media.Color Color);

    private sealed class CalendarDetailItem
    {
        public CalendarDetailItem(CalendarShipment shipment)
        {
            EventId = shipment.EventId;
            Project = shipment.Project;
            Shipment = shipment.Shipment;
            Role = "Modeler";
            DueDate = shipment.DueDate;
            TeamKey = shipment.TeamKey;
            Metadata = string.Join("  |  ", new[] { shipment.Type, shipment.Element, shipment.Stage, shipment.TeamName, shipment.TeamMembers, shipment.Hours }.Where(value => !string.IsNullOrWhiteSpace(value)));
        }

        public int EventId { get; }
        public string Project { get; }
        public string Shipment { get; }
        public string Role { get; }
        public DateTime DueDate { get; }
        public string TeamKey { get; }
        public string Metadata { get; }

        public ShipmentAssignmentTarget ToAssignmentTarget() => new(EventId, Project, Shipment, DueDate, Role, TeamKey);
    }
}



