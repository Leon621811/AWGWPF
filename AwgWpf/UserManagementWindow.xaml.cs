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
    private readonly Dictionary<AppPermission, CheckBox> _permissionChecks = new();

    private static readonly (AppPermission Permission, string Label)[] PermissionLabels =
    [
        (AppPermission.StartTest, "启动测试 / 自动流程"),
        (AppPermission.ViewResults, "查看测试结果"),
        (AppPermission.ManualMotion, "运动轴复位 / 运动验证 / 耦合研究"),
        (AppPermission.ManualJog, "手动点动轴（单步 / 连续点动）"),
        (AppPermission.HomeAxis, "手动回零"),
        (AppPermission.ResetEmergency, "急停复位"),
        (AppPermission.ModifyDeviceConfig, "修改设备参数"),
        (AppPermission.ModifyProcessConfig, "修改工艺参数")
    ];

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
            PermissionPanel.Children.Clear();
            _permissionChecks.Clear();
            return;
        }

        SelectedUserText.Text = $"{user.UserName} / {user.DisplayName} / {user.Role} / " +
                                $"{(user.IsEnabled ? "启用中" : "已停用")}";
        ToggleEnabledButton.IsEnabled = true;
        ToggleEnabledButton.Content = user.IsEnabled ? "停用账号" : "启用账号";
        LoadPermissionChecks(user);
    }


    private void LoadPermissionChecks(AuthUserSummary user)
    {
        PermissionPanel.Children.Clear();
        _permissionChecks.Clear();

        foreach (var item in PermissionLabels)
        {
            var hasOverride = user.PermissionOverrides.TryGetValue(item.Permission.ToString(), out var value);
            var allowed = hasOverride ? value : PermissionService.IsRoleDefaultAllowed(user.Role, item.Permission);
            var check = new CheckBox
            {
                Content = item.Label,
                IsChecked = allowed,
                Margin = new Thickness(0, 3, 0, 3)
            };
            _permissionChecks[item.Permission] = check;
            PermissionPanel.Children.Add(check);
        }

        PermissionPanel.Children.Add(new CheckBox
        {
            Content = "允许触发急停（安全保护：所有已登录用户始终允许）",
            IsChecked = true,
            IsEnabled = false,
            Margin = new Thickness(0, 3, 0, 3)
        });
    }

    private void SavePermissions_Click(object sender, RoutedEventArgs e)
    {
        var user = SelectedUser;
        if (user is null)
        {
            StatusText.Text = "请先选择一个账号。";
            return;
        }

        var overrides = _permissionChecks.ToDictionary(
            x => x.Key, x => x.Value.IsChecked == true);
        var result = _authService.SetUserPermissionOverrides(user.Id, overrides);
        StatusText.Text = result.Message;
        if (result.Success)
            LoadUsers();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => LoadUsers();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}