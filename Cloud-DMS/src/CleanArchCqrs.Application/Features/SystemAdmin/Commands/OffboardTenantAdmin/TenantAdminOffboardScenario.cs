namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.OffboardTenantAdmin;

/// <summary>
/// Kịch bản xử lý quyền quản trị khi vô hiệu hóa Quản trị viên Doanh nghiệp (TenantAdmin).
/// </summary>
public enum TenantAdminOffboardScenario
{
    /// <summary>
    /// Kịch bản 1: SystemAdmin tiếp quản lâm thời điều hành tổ chức khi chưa có người kế nhiệm.
    /// Tenant chuyển sang chế độ khuyết Quản trị viên (IsInterimManaged = true).
    /// </summary>
    InterimTakeover = 1,

    /// <summary>
    /// Kịch bản 2: Mời Quản trị viên mới qua Email (sinh token 48h) hoặc tái bổ nhiệm từ tài khoản unassigned.
    /// </summary>
    InviteNewTenantAdmin = 2
}

/// <summary>
/// Parser chuẩn hóa các alias kịch bản bàn giao TenantAdmin gửi từ Client/UI.
/// </summary>
public static class TenantAdminOffboardScenarioParser
{
    public static bool TryParse(string? input, out TenantAdminOffboardScenario scenario)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            scenario = TenantAdminOffboardScenario.InterimTakeover;
            return true;
        }

        var s = input.Trim().ToUpperInvariant();
        switch (s)
        {
            case "INVITE_NEW_ADMIN":
            case "INVITENEWTENANTADMIN":
            case "INVITE":
            case "INVITENEWLEAD":
            case "2":
                scenario = TenantAdminOffboardScenario.InviteNewTenantAdmin;
                return true;

            case "INTERIM_TAKEOVER":
            case "INTERIMTAKEOVER":
            case "TAKEOVER":
            case "INTERIMHOLD":
            case "1":
                scenario = TenantAdminOffboardScenario.InterimTakeover;
                return true;

            default:
                scenario = default;
                return false;
        }
    }
}
