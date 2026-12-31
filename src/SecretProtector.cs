using System;
using System.Security.Cryptography;
using System.Text;

namespace SunDrive;

/// <summary>Encrypts secret fields in drives.json with Windows DPAPI
/// (current user scope): only this Windows account can decrypt them.</summary>
public static class SecretProtector
{
    public static string Protect(string plaintext)
    {
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(encrypted);
    }

    public static string Unprotect(string protectedBase64)
    {
        var bytes = Convert.FromBase64String(protectedBase64);
        var decrypted = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(decrypted);
    }
}
