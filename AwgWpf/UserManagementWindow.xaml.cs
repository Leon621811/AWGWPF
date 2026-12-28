using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using AwgWpf.Authentication;

namespace AwgWpf;

public partial class UserManagementWindow : Window
{
    private readonly AuthService _authService = new();
    private readonly ObservableCollection<AuthUserSummary> _users = new();

    public UserManagementWindow()
    {
        InitializeComponent();

        if (!PermissionService.Demand(AppPermission.ManageUsers, out var denied))
        {
            MessageBox.Show(this, denied, "权限不足",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            Loaded += (_, _) => Close();
            return;
        }

        UsersGrid.ItemsSource = _users;
        Loaded += (_, _) => LoadUsers();
    }

    private AuthUserSummary? SelectedUser => UsersGrid.SelectedItem as AuthUserSummary;

    private void LoadUsers()
    {
        try
        {
            _users.Clear();
            foreach (var user in _authService.GetUsers())
                _users.Add(user);

            StatusText.Text = $"共 {_users.Count} 个账号";
            UpdateSelectedUser();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"读取用户失败：{ex.Message}";
        }
    }

    private void CreateUser_Click(object sender, RoutedEventArgs e)
    {
        var role = (RoleCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "";
        var result = _authService.CreateUser(
            NewUserNameBox.Text,
            NewDisplayNameBox.Text,
            role,
            NewPasswordBox.Password,
            ConfirmNewPasswordBox.Password);

        StatusText.Text = result.Message;
        if (!result.Success)
            return;

        NewUserNameBox.Clear();
        NewDisplayNameBox.Clear();
        NewPasswordBox.Clear();
        ConfirmNewPasswordBox.Clear();
        LoadUsers();
    }

    private void ToggleEnabled_Click(object sender, RoutedEventArgs e)
    {
        var user = SelectedUser;
        if (user is null)
        {
            StatusText.Text = "请先选择一个账号。";
            return;
        }

        var result = _authService.SetUserEnabled(user.Id, !user.IsEnabled);
        StatusText.Text = result.Message;
        if (result.Success)
            LoadUsers();
    }

    private void ResetPassword_Click(object sender, RoutedEventArgs e)
    {
        var user = SelectedUser;
        if (user is null)
        {
            StatusText.Text = "请先选择一个账号。";
            return;
        }

        var result = _authService.ResetPassword(
            user.Id, ResetPasswordBox.Password, ConfirmResetPasswordBox.Password);
        StatusText.Text = result.Message;
        if (result.Success)
        {
            ResetPasswordBox.Clear();
            ConfirmResetPasswordBox.Clear();
        }
    }

    private void UsersGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => UpdateSelectedUser();

    private void UpdateSelectedUser()
    {
        var user = SelectedUser;
        if (user is null)
        {
            SelectedUserText.Text = "请先从左侧选择账号";
            ToggleEnabledButton.IsEnabled = false;
            return;
        }

        SelectedUserText.Text = $"{user.UserName} / {user.DisplayName} / {user.Role} / " +
                                $"{(user.IsEnabled ? "启用中" : "已停用")}";
        ToggleEnabledButton.IsEnabled = true;
        ToggleEnabledButton.Content = user.IsEnabled ? "停用账号" : "启用账号";
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => LoadUsers();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}