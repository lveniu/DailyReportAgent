using System.Security.Cryptography;
using System.Text;

namespace DailyReportAgent.Core.Push;

/// <summary>SPEC §6：钉钉加签。纯函数。</summary>
public static class DingTalkSigner
{
    /// <summary>sign = UrlEncode(Base64(HmacSHA256(key: secret, msg: ts + "\n" + secret)))</summary>
    public static string Sign(long timestampMs, string secret)
    {
        var stringToSign = $"{timestampMs}\n{secret}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign));
        return Uri.EscapeDataString(Convert.ToBase64String(hash));
    }

    public static string BuildUrl(string webhook, long timestampMs, string secret)
        => $"{webhook}&timestamp={timestampMs}&sign={Sign(timestampMs, secret)}";
}
