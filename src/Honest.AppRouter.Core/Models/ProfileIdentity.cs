using System.Security.Cryptography;
using System.Text;

namespace Honest.AppRouter.Core.Models;

/// <summary>
/// Стабильные идентификаторы профилей. Идентификатор вычисляется из «сетевой личности»
/// подключения (uuid + адрес + порт + транспорт + security + ключевые параметры), поэтому
/// обновление подписки не меняет привязки приложений к профилю.
/// </summary>
public static class ProfileIdentity
{
    public static string Create(VlessProfile p)
    {
        var material = string.Join('|',
            p.Uuid.ToLowerInvariant(),
            p.Address.ToLowerInvariant(),
            p.Port.ToString(),
            p.Transport.ToString(),
            p.Security.ToString(),
            p.ServerName.ToLowerInvariant(),
            p.Path,
            p.ServiceName,
            p.Flow);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return Convert.ToHexString(hash)[..8].ToLowerInvariant();
    }
}
