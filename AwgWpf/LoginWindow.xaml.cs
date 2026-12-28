using System.Windows;
using System.Windows.Input;
using AwgWpf.Authentication;

namespace AwgWpf;

/// <summary>登录窗口；首次运行时用于创建初始管理员账号。</summary>
public partial class LoginWindow : Window
{
    private readonly AuthService _authService = new();
    private readonly bool _isFirstRun;

    public LoginWindow()
    {
        InitializeComponent();

        _isFirstRun = !_authService.HasUsers();
        if (_isFirstRun)
        {
            ModeText.Text = "首次运行 · 创建管理员账号";
            DisplayNameLabel.Visibility = Visibility.Visible;
            DisplayNameBox.Visibility = Visibility.Visible;
            ConfirmLabel.Visibility = Visibility.Visible;
            ConfirmPasswordBox.Visibility = Visibility.Visible;
            SubmitButton.Content = "创建管理员并进入系统";
            HintText.Text = "首次使用请创建管理员账号。系统不会设置固定默认密码。";
        }
        else
        {
            DisplayNameLabel.Visibility = Visibility.Collapsed;
            DisplayNameBox.Visibility = Visibility.Collapsed;
            ConfirmLabel.Visibility = Visibility.Collapsed;
            ConfirmPasswordBox.Visibility = Visibility.Collapsed;
            HintText.Text = "请使用已创建的本地账号登录。";
        }

        Loaded += (_, _) => UserNameBox.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SubmitButton_Click(this, new RoutedEventArgs());
            }
        };
    }

    private void SubmitButton_Click(object sender, RoutedEventArgs e)
    {
        SubmitButton.IsEnabled = false;
        try
        {
            AuthResult result = _isFirstRun
                ? _authService.CreateInitialAdministrator(
                    UserNameBox.Text,
                    DisplayNameBox.Text,
                    PasswordBox.Password,
                    ConfirmPasswordBox.Password)
                : _authService.Login(UserNameBox.Text, PasswordBox.Password);

            HintText.Text = result.Message;
            HintText.Foreground = result.Success
                ? System.Windows.Media.Brushes.ForestGreen
                : System.Windows.Media.Brushes.Firebrick;

            if (result.Success)
            {
                DialogResult = true;
                Close();
            }
            else
            {
                PasswordBox.Clear();
                ConfirmPasswordBox.Clear();
                PasswordBox.Focus();
            }
        }
        catch (Exception ex)
        {
            HintText.Text = $"认证失败：{ex.Message}";
            HintText.Foreground = System.Windows.Media.Brushes.Firebrick;
        }
        finally
        {
            SubmitButton.IsEnabled = true;
        }
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}