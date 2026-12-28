namespace AwgWpf.Authentication;

public enum AppPermission
{
    StartTest,
    ViewResults,
    ManualMotion,
    ManualJog,
    HomeAxis,
    ResetEmergency,
    TriggerEmergencyStop,
    ModifyDeviceConfig,
    ModifyProcessConfig,
    ManageUsers,
    ManagePermissions
}

/// <summary>角色默认权限与用户个人覆盖的统一授权入口。</summary>
public static class PermissionService
{
    public static IReadOnlyList<AppPermission> ConfigurablePermissions { get; } =
    [
        AppPermission.StartTest,
        AppPermission.ViewResults,
        AppPermission.ManualMotion,
        AppPermission.ManualJog,
        AppPermission.HomeAxis,
        AppPermission.ResetEmergency,
        AppPermission.ModifyDeviceConfig,
        AppPermission.ModifyProcessConfig
    ];

    public static bool IsRoleDefaultAllowed(string role, AppPermission permission)
        => role == "管理员" || HasRoleDefault(role, permission)
           || permission == AppPermission.TriggerEmergencyStop;

    public static bool IsAllowed(AppPermission permission)
    {
        // 急停触发属于安全保护动作：即使会话状态异常，也不能被权限系统阻止。
        if (permission == AppPermission.TriggerEmergencyStop)
            return true;

        var session = AuthSessionManager.Current;
        if (session is null)
            return false;

        if (string.Equals(session.Role, "管理员", StringComparison.Ordinal))
            return true;

        // 用户个人覆盖只能影响白名单权限，不能授予用户管理等管理级权限。
        if (!ConfigurablePermissions.Contains(permission))
            return HasRoleDefault(session.Role, permission);

        var user = AuthService.GetCurrentUserForPermission(session.UserId);
        if (user?.PermissionOverrides is { } overrides
            && overrides.TryGetValue(permission.ToString(), out var allowed))
            return allowed;

        return HasRoleDefault(session.Role, permission);
    }

    private static bool HasRoleDefault(string role, AppPermission permission)
    {
        if (role == "工程师")
        {
            return permission is
                AppPermission.StartTest or AppPermission.ViewResults or
                AppPermission.ManualMotion or AppPermission.ManualJog or
                AppPermission.HomeAxis or AppPermission.ResetEmergency or
                AppPermission.ModifyDeviceConfig or AppPermission.ModifyProcessConfig;
        }

        if (role == "操作员")
            return permission is AppPermission.StartTest or AppPermission.ViewResults;

        return false;
    }

    public static bool Demand(AppPermission permission, out string reason)
    {
        if (IsAllowed(permission))
        {
            reason = "";
            return true;
        }

        var role = AuthSessionManager.Current?.Role ?? "未登录";
        reason = $"当前账号（角色「{role}」）没有执行此操作的权限。";
        return false;
    }
}
