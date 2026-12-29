using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AwgWpf.Authentication;

/// <summary>本地用户记录。密码只保存 PBKDF2 哈希和独立盐值。</summary>
public sealed class AuthUser
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = "操作员";
    public string PasswordSalt { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public int Iterations { get; set; } = PasswordHasher.DefaultIterations;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public bool IsEnabled { get; set; } = true;
    public Dictionary<string, bool> PermissionOverrides { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>当前登录会话。当前版本是本地 WPF 会话，不使用 JWT。</summary>
public sealed record AuthSession(
    string UserId,
    string UserName,
    string DisplayName,
    string Role,
    DateTime LoginTime);

public static class AuthSessionManager
{
    public static AuthSession? Current { get; private set; }

    internal static void SignIn(AuthUser user)
    {
        Current = new AuthSession(
            user.Id, user.UserName, user.DisplayName, user.Role, DateTime.Now);
    }

    public static void SignOut() => Current = null;
}

public sealed record AuthResult(bool Success, string Message);

public sealed record AuthUserSummary(
    string Id, string UserName, string DisplayName, string Role, bool IsEnabled, DateTime CreatedAt,
    IReadOnlyDictionary<string, bool> PermissionOverrides);


/// <summary>
/// 本地认证服务。用户数据保存在当前 Windows 用户的 LocalAppData 下，
/// 不放入设备参数目录，也不写入程序安装目录。
/// </summary>
public sealed class AuthService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static string UserFilePath
    {
        get
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AwgSystem", "Security");
            Directory.CreateDirectory(directory);
            return Path.Combine(directory, "users.json");
        }
    }

    public bool HasUsers() => LoadUsers().Count > 0;

    internal static AuthUser? GetCurrentUserForPermission(string userId)
        => LoadUsers().FirstOrDefault(x => x.Id == userId);

    public IReadOnlyList<AuthUserSummary> GetUsers()
    {
        if (!PermissionService.Demand(AppPermission.ManageUsers, out var denied))
            throw new UnauthorizedAccessException(denied);

        return LoadUsers()
            .OrderBy(x => x.UserName, StringComparer.OrdinalIgnoreCase)
            .Select(x => new AuthUserSummary(
                x.Id, x.UserName, x.DisplayName, x.Role, x.IsEnabled, x.CreatedAt,
                new Dictionary<string, bool>(x.PermissionOverrides ?? new(), StringComparer.Ordinal)))
            .ToList();
    }

    public AuthResult CreateUser(
        string userName, string displayName, string role, string password, string confirmPassword)
    {
        if (!PermissionService.Demand(AppPermission.ManageUsers, out var denied))
            return new AuthResult(false, denied);

        userName = (userName ?? "").Trim();
        displayName = (displayName ?? "").Trim();
        role = (role ?? "").Trim();

        if (userName.Length is < 3 or > 32)
            return new AuthResult(false, "用户名长度必须为 3～32 个字符。");
        if (password.Length is < 8 or > 128)
            return new AuthResult(false, "密码长度必须为 8～128 个字符。");
        if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
            return new AuthResult(false, "两次输入的密码不一致。");
        if (role is not ("管理员" or "工程师" or "操作员"))
            return new AuthResult(false, "请选择有效的用户角色。");

        var users = LoadUsers();
        if (users.Any(x => string.Equals(x.UserName, userName, StringComparison.OrdinalIgnoreCase)))
            return new AuthResult(false, "用户名已存在。");

        var user = new AuthUser
        {
            UserName = userName,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? userName : displayName,
            Role = role
        };
        PasswordHasher.SetPassword(user, password);
        users.Add(user);
        SaveUsers(users);
        return new AuthResult(true, "用户创建成功。");
    }


    public AuthResult SetUserPermissionOverrides(
        string userId, IReadOnlyDictionary<AppPermission, bool> overrides)
    {
        if (!PermissionService.Demand(AppPermission.ManageUsers, out var denied))
            return new AuthResult(false, denied);

        var allowedKeys = PermissionService.ConfigurablePermissions.ToHashSet();
        if (overrides.Keys.Any(x => !allowedKeys.Contains(x)))
            return new AuthResult(false, "包含不可由用户单独配置的权限。");

        var users = LoadUsers();
        var user = users.FirstOrDefault(x => x.Id == userId);
        if (user is null)
            return new AuthResult(false, "用户不存在。");

        user.PermissionOverrides = overrides.ToDictionary(
            x => x.Key.ToString(), x => x.Value, StringComparer.Ordinal);
        SaveUsers(users);
        return new AuthResult(true, "该用户的个人权限已保存。");
    }

    public AuthResult SetUserEnabled(string userId, bool enabled)
    {
        if (!PermissionService.Demand(AppPermission.ManageUsers, out var denied))
            return new AuthResult(false, denied);

        var users = LoadUsers();
        var user = users.FirstOrDefault(x => x.Id == userId);
        if (user is null)
            return new AuthResult(false, "用户不存在。");

        if (!enabled && AuthSessionManager.Current?.UserId == user.Id)
            return new AuthResult(false, "不能停用当前正在登录的账号。");

        if (!enabled && user.Role == "管理员" && user.IsEnabled
            && users.Count(x => x.Role == "管理员" && x.IsEnabled) <= 1)
            return new AuthResult(false, "不能停用最后一个启用状态的管理员账号。");

        user.IsEnabled = enabled;
        SaveUsers(users);
        return new AuthResult(true, enabled ? "账号已启用。" : "账号已停用。");
    }

    public AuthResult ResetPassword(string userId, string password, string confirmPassword)
    {
        if (!PermissionService.Demand(AppPermission.ManageUsers, out var denied))
            return new AuthResult(false, denied);

        if (password.Length is < 8 or > 128)
            return new AuthResult(false, "新密码长度必须为 8～128 个字符。");
        if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
            return new AuthResult(false, "两次输入的新密码不一致。");

        var users = LoadUsers();
        var user = users.FirstOrDefault(x => x.Id == userId);
        if (user is null)
            return new AuthResult(false, "用户不存在。");

        PasswordHasher.SetPassword(user, password);
        SaveUsers(users);
        return new AuthResult(true, "密码重置成功。");
    }

    /// <summary>首次运行时创建唯一的初始管理员，不提供固定默认密码。</summary>
    public AuthResult CreateInitialAdministrator(
        string userName, string displayName, string password, string confirmPassword)
    {
        userName = (userName ?? "").Trim();
        displayName = (displayName ?? "").Trim();

        if (LoadUsers().Count > 0)
            return new AuthResult(false, "管理员账号已经创建，请直接登录。");

        if (userName.Length is < 3 or > 32)
            return new AuthResult(false, "用户名长度必须为 3～32 个字符。");

        if (password.Length is < 8 or > 128)
            return new AuthResult(false, "密码长度必须为 8～128 个字符。");

        if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
            return new AuthResult(false, "两次输入的密码不一致。");

        if (string.IsNullOrWhiteSpace(displayName))
            displayName = userName;

        var user = new AuthUser
        {
            UserName = userName,
            DisplayName = displayName,
            Role = "管理员"
        };
        PasswordHasher.SetPassword(user, password);

        var users = LoadUsers();
        users.Add(user);
        SaveUsers(users);
        AuthSessionManager.SignIn(user);

        return new AuthResult(true, "管理员账号创建成功。");
    }

    public AuthResult Login(string userName, string password)
    {
        userName = (userName ?? "").Trim();
        var user = LoadUsers().FirstOrDefault(
            x => string.Equals(x.UserName, userName, StringComparison.OrdinalIgnoreCase));

        if (user is null || !user.IsEnabled || !PasswordHasher.Verify(user, password ?? ""))
            return new AuthResult(false, "用户名或密码错误，或账号已停用。");

        AuthSessionManager.SignIn(user);
        return new AuthResult(true, "登录成功。");
    }

    private static List<AuthUser> LoadUsers()
    {
        var path = UserFilePath;
        if (!File.Exists(path))
            return new List<AuthUser>();

        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<List<AuthUser>>(json) ?? new List<AuthUser>();
    }

    private static void SaveUsers(List<AuthUser> users)
    {
        var path = UserFilePath;
        var tempPath = path + ".tmp";
        var json = JsonSerializer.Serialize(users, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}

internal static class PasswordHasher
{
    public const int DefaultIterations = 600_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;

    public static void SetPassword(AuthUser user, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password, salt, DefaultIterations, HashAlgorithmName.SHA256, HashSize);

        user.PasswordSalt = Convert.ToBase64String(salt);
        user.PasswordHash = Convert.ToBase64String(hash);
        user.Iterations = DefaultIterations;
    }

    public static bool Verify(AuthUser user, string password)
    {
        try
        {
            var salt = Convert.FromBase64String(user.PasswordSalt);
            var expected = Convert.FromBase64String(user.PasswordHash);
            if (salt.Length != SaltSize || expected.Length != HashSize
                || user.Iterations < 100_000 || user.Iterations > 2_000_000)
                return false;

            var actual = Rfc2898DeriveBytes.Pbkdf2(
                password, salt, user.Iterations, HashAlgorithmName.SHA256, expected.Length);

            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
