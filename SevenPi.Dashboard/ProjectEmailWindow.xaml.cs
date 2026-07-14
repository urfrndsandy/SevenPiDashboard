using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class ProjectEmailWindow : Window
{
    private readonly IProjectEmailService _emailService;
    private readonly AuthenticatedUser _user;

    public ProjectEmailWindow(IProjectEmailService emailService, AuthenticatedUser user)
    {
        InitializeComponent();
        _emailService = emailService;
        _user = user;
        LoadFolders();
    }

    private void LoadFolders()
    {
        EmailGrid.ItemsSource = null;
        FolderList.ItemsSource = _emailService.LoadFolders(_user.EmployeeId, ShowAllEmailsCheckBox.IsChecked == true);
    }

    private void LoadSelectedFolderFiles()
    {
        if (FolderList.SelectedItem is ProjectEmailFolder folder)
        {
            EmailGrid.ItemsSource = _emailService.LoadFiles(folder);
        }
    }

    private void FolderList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        LoadSelectedFolderFiles();
    }

    private void ShowAllEmailsCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        LoadFolders();
    }

    private void OpenSelected_Click(object sender, RoutedEventArgs e)
    {
        OpenSelectedEmail();
    }

    private void EmailGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        OpenSelectedEmail();
    }

    private void MoveSelected_Click(object sender, RoutedEventArgs e)
    {
        MoveSelectedEmail();
    }

    private void Rules_Click(object sender, RoutedEventArgs e)
    {
        var window = new EmailRulesWindow(_emailService) { Owner = this };
        window.ShowDialog();
    }

    private void ApplyRules_Click(object sender, RoutedEventArgs e)
    {
        if (FolderList.SelectedItem is not ProjectEmailFolder folder)
        {
            MessageBox.Show(this, "Select a folder first.", "Project Emails", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var moved = _emailService.ApplyRules(folder);
            MessageBox.Show(this, moved + " email(s) moved.", "Project Emails", MessageBoxButton.OK, MessageBoxImage.Information);
            LoadFolders();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not apply rules: " + ex.Message, "Project Emails", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void MoveSelectedEmail()
    {
        if (EmailGrid.SelectedItem is not ProjectEmailFile email)
        {
            MessageBox.Show(this, "Select an email first.", "Project Emails", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var window = new MoveProjectEmailWindow(_emailService, email) { Owner = this };
        if (window.ShowDialog() == true)
        {
            LoadFolders();
        }
    }

    private void OpenSelectedEmail()
    {
        if (EmailGrid.SelectedItem is not ProjectEmailFile email)
        {
            return;
        }

        EmailViewerWindow.Show(this, email.FilePath);
    }
}