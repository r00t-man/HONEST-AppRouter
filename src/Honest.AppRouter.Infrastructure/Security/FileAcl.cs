using System.Security.AccessControl;
using System.Security.Principal;
using Honest.AppRouter.Infrastructure;

namespace Honest.AppRouter.Infrastructure.Security;

/// <summary>
/// Ограничение доступа к временным файлам с секретами (конфиг Xray, .pbprofile).
/// Используется icacls: снимаем наследование и оставляем полный доступ только текущему пользователю
/// и SYSTEM, чтобы файл не читался другими учётными записями.
/// </summary>
public static class FileAcl
{
    /// <summary>Сжимает ACL файла до текущего пользователя и SYSTEM.</summary>
    public static async Task<bool> RestrictToCurrentUserAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return false;
        }

        try
        {
            var identity = WindowsIdentity.GetCurrent().Name;

            var result = await ProcessRunner.RunAsync(
                "icacls.exe",
                new[] { path, "/inheritance:r", "/grant:r", $"{identity}:(F)", "/grant:r", "SYSTEM:(F)" },
                10000,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return result.Success;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Проверяет, что файл читается только владельцем (для отчёта о безопасности).</summary>
    public static bool IsRestrictedToCurrentUser(string path)
    {
        try
        {
            if (!OperatingSystem.IsWindows() || !File.Exists(path))
            {
                return false;
            }

            var security = new FileInfo(path).GetAccessControl();
            var rules = security.GetAccessRules(true, true, typeof(NTAccount));
            var identity = WindowsIdentity.GetCurrent().Name;

            foreach (FileSystemAccessRule rule in rules)
            {
                if (rule.AccessControlType != AccessControlType.Allow)
                {
                    continue;
                }

                var name = rule.IdentityReference.Value;
                if (!name.Equals(identity, StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(@"\SYSTEM", StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals("NT AUTHORITY\\SYSTEM", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}
