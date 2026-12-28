namespace AwgWpf.Authentication;

public enum AppPermission
{
    StartTest,
    ViewResults,
    ManualMotion,
    ModifyDeviceConfig,
    ModifyProcessConfig,
    ManageUsers,
    ManagePermissions
}

/// <summary>
/// 集中管理角色授权。未知角色一律拒绝，避免角色拼写错误时意外获得权限。
/// </summary>
public static class PermissionService
{
    public static bool IsAllowed(AppPermission permission)
    {
        var session = AuthSessionManager.Current;
        if (session is null)
            return false;

        if (string.Equals(session.Role, "管理员", StringComparison.Ordinal))
            return true;

        if (string.Equals(session.Role, "工程师", StringComparison.Ordinal))
        {
            return permission is
                AppPermission.StartTest or
                AppPermission.ViewResults or
                AppPermission.ManualMotion or
                AppPermission.ModifyDeviceConfig or
                AppPermission.ModifyProcessConfig;
        }

        if (string.Equals(session.Role, "操作员", StringComparison.Ordinal))
        {
            return permission is
                AppPermission.StartTest or
                AppPermission.ViewResults;
        }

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
        reason = $"当前账号角色「{role}」没有执行此操作的权限。";
        return false;
    }
}
