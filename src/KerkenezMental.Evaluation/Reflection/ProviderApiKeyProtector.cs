using System.Security.Cryptography;
using System.Text;

namespace KerkenezMental.Evaluation.Reflection;

/// <summary>
/// DPAPI-protects OpenAI-compatible Reflection provider API keys stored in config.json.
/// </summary>
public static class ProviderApiKeyProtector
{
    private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("KerkenezMental-ReflectionApiKey-v1");

    public static string? Protect(string? plainApiKey)
    {
        if (string.IsNullOrWhiteSpace(plainApiKey))
            return null;

        byte[] plainBytes = Encoding.UTF8.GetBytes(plainApiKey.Trim());
        try
        {
            byte[] protectedBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    public static string? Unprotect(string? protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64))
            return null;

        byte[] protectedBytes = Convert.FromBase64String(protectedBase64);
        byte[] plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            return Encoding.UTF8.GetString(plainBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }
}
