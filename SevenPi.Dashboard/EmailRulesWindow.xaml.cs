using System.Windows;
using System.Windows.Controls;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class EmailRulesWindow : Window
{
    private readonly IProjectEmailService _emailService;
    private List<ProjectMasterItem> _projects = new();
    private ProjectEmailRule? _selectedRule;
    private bool _loading;

    public EmailRulesWindow(IProjectEmailService emailService)
    {
        InitializeComponent();
        _emailService = emailService;
        LoadData();
    }

    private void LoadData()
    {
        try
        {
            _loading = true;
            _projects = _emailService.LoadTargetProjects().ToList();
            ClientCombo.ItemsSource = _projects.GroupBy(project => project.ClientId).Select(group => group.First()).OrderBy(project => project.ClientName).ToList();
            RulesGrid.ItemsSource = _emailService.LoadRules();
            ConditionCombo.SelectedIndex = 1;
            StatusText.Text = string.Empty;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not load rules: " + ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private void ClientCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ClientCombo.SelectedItem is not ProjectMasterItem client)
        {
            ProjectCombo.ItemsSource = null;
            return;
        }

        ProjectCombo.ItemsSource = _projects.Where(project => project.ClientId == client.ClientId).OrderBy(project => project.ProjectName).ToList();
        if (!_loading)
        {
            ProjectCombo.SelectedIndex = -1;
        }
    }

    private void RulesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RulesGrid.SelectedItem is not ProjectEmailRule rule)
        {
            _selectedRule = null;
            return;
        }

        _selectedRule = rule;
        SelectCondition(rule.ConditionName);
        MatchBox.Text = rule.MatchValue;
        var project = _projects.FirstOrDefault(item => item.ProjectId.Equals(rule.ProjectId, StringComparison.OrdinalIgnoreCase));
        if (project != null)
        {
            ClientCombo.SelectedItem = ClientCombo.Items.Cast<ProjectMasterItem>().FirstOrDefault(item => item.ClientId == project.ClientId);
            ProjectCombo.ItemsSource = _projects.Where(item => item.ClientId == project.ClientId).OrderBy(item => item.ProjectName).ToList();
            ProjectCombo.SelectedItem = ProjectCombo.Items.Cast<ProjectMasterItem>().FirstOrDefault(item => item.ProjectId == project.ProjectId);
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        SaveRule(null);
    }

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRule == null)
        {
            StatusText.Text = "Select a rule.";
            return;
        }

        SaveRule(_selectedRule);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRule == null)
        {
            StatusText.Text = "Select a rule.";
            return;
        }

        try
        {
            _emailService.DeleteRule(_selectedRule);
            _selectedRule = null;
            ClearEditor();
            RefreshRules();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not delete rule: " + ex.Message;
        }
    }

    private void SaveRule(ProjectEmailRule? existingRule)
    {
        var rule = BuildRuleFromEditor();
        if (rule == null)
        {
            return;
        }

        try
        {
            if (existingRule == null)
            {
                _emailService.AddRule(rule);
            }
            else
            {
                _emailService.UpdateRule(existingRule, rule);
            }

            _selectedRule = null;
            ClearEditor();
            RefreshRules();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not save rule: " + ex.Message;
        }
    }

    private ProjectEmailRule? BuildRuleFromEditor()
    {
        var condition = (ConditionCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? string.Empty;
        var value = MatchBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(condition) || string.IsNullOrWhiteSpace(value))
        {
            StatusText.Text = "Enter a field and match text.";
            return null;
        }

        if (ProjectCombo.SelectedItem is not ProjectMasterItem project)
        {
            StatusText.Text = "Select a project.";
            return null;
        }

        return new ProjectEmailRule(condition, value, project.ProjectId, project.ProjectName);
    }

    private void RefreshRules()
    {
        RulesGrid.ItemsSource = _emailService.LoadRules();
        StatusText.Text = string.Empty;
    }

    private void ClearEditor()
    {
        MatchBox.Text = string.Empty;
        ProjectCombo.SelectedIndex = -1;
        RulesGrid.SelectedItem = null;
    }

    private void SelectCondition(string condition)
    {
        foreach (var item in ConditionCombo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Content?.ToString(), condition, StringComparison.OrdinalIgnoreCase))
            {
                ConditionCombo.SelectedItem = item;
                return;
            }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}