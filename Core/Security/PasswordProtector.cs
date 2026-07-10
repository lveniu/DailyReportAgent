using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace DailyReportAgent.Core.Security;

/// <summary>
/// SVN 密码本地加密。Windows 上用 DPAPI（CurrentUser 作用域，仅本机当前用户可解）；
/// 非 Windows（CI 跑测试）退化为 Base64 标记格式，仅保证往返，不提供保密性。
/// </summary>
public static class PasswordProtector
{
    private const string WinPrefix = "dpapi:";
    private const string PlainPrefix = "b64:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DailyReportAgent.v1");

    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
#pragma warning disable CA1416
            var enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
#pragma warning restore CA1416
            return WinPrefix + Convert.ToBase64String(enc);
        }
        return PlainPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
    }

    /// <summary>解密失败（换机器/损坏）返回空串，调用方按"未设置密码"处理。</summary>
    public static string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        try
        {
            if (stored.StartsWith(WinPrefix, StringComparison.Ordinal))
            {
#pragma warning disable CA1416
                var dec = ProtectedData.Unprotect(
                    Convert.FromBase64String(stored[WinPrefix.Length..]), Entropy, DataProtectionScope.CurrentUser);
#pragma warning restore CA1416
                return Encoding.UTF8.GetString(dec);
            }
            if (stored.StartsWith(PlainPrefix, StringComparison.Ordinal))
                return Encoding.UTF8.GetString(Convert.FromBase64String(stored[PlainPrefix.Length..]));
            return "";
        }
        catch
        {
            return "";
        }
    }
}
