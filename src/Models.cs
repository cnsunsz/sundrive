using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SunDrive;

public enum StorageType
{
    CloudflareR2,
    S3Compatible,
    WebDav,
    Sftp,
    Ftp,
}

public static class StorageTypeNames
{
    public static string Display(StorageType t) => t switch
    {
        StorageType.CloudflareR2 => "Cloudflare R2",
        StorageType.S3Compatible => "S3 兼容存储",
        StorageType.WebDav => "WebDAV",
        StorageType.Sftp => "SFTP",
        StorageType.Ftp => "FTP",
        _ => t.ToString(),
    };

    public static string ShortBadge(StorageType t) => t switch
    {
        StorageType.CloudflareR2 => "R2",
        StorageType.S3Compatible => "S3",
        StorageType.WebDav => "DAV",
        StorageType.Sftp => "SFTP",
        StorageType.Ftp => "FTP",
        _ => "云盘",
    };

    public static bool IsObjectStorage(StorageType t) =>
        t is StorageType.CloudflareR2 or StorageType.S3Compatible;
}

/// <summary>One configured storage / drive. Secret fields hold plaintext in memory;
/// they are encrypted (DPAPI on Windows) only when written to drives.json.</summary>
public sealed class DriveConfig
{
    private static readonly Regex CacheSizeRegex = new(
        @"^(?i)(off|\d+(\.\d+)?([kmgt]i?b?|b)?)$", RegexOptions.Compiled);

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public StorageType Type { get; set; } = StorageType.CloudflareR2;
    public string DriveLetter { get; set; } = "R";
    public string RemotePath { get; set; } = "";      // sub-directory inside bucket / server root
    public bool AutoMount { get; set; }
    public bool ReadOnly { get; set; }
    public bool SkipTlsVerify { get; set; }
    public string CacheMaxSize { get; set; } = "50G";

    // R2 / S3
    public string AccountId { get; set; } = "";       // R2 only, used to build endpoint
    public string Endpoint { get; set; } = "";
    public string Region { get; set; } = "";          // S3 only
    public string Bucket { get; set; } = "";
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";       // secret

    // WebDAV
    public string Url { get; set; } = "";

    // SFTP / FTP / WebDAV
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";        // secret
    public string KeyFile { get; set; } = "";         // SFTP only

    public string RemoteName => "sundrive_" + Id[..Math.Min(8, Id.Length)];

    public DriveConfig Clone() => (DriveConfig)MemberwiseClone();

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(Name)) yield return "名称不能为空";
        if (string.IsNullOrEmpty(DriveLetter) || DriveLetter.Length != 1 ||
            DriveLetter[0] < 'C' || DriveLetter[0] > 'Z')
            yield return "盘符必须是 C-Z 之间的一个字母";
        if (Port < 0 || Port > 65535) yield return "端口必须在 0-65535 之间";
        if (!string.IsNullOrWhiteSpace(CacheMaxSize) && !CacheSizeRegex.IsMatch(CacheMaxSize.Trim()))
            yield return "本地缓存上限格式不对，示例：50G、500M、off";

        if (StorageTypeNames.IsObjectStorage(Type) && !string.IsNullOrWhiteSpace(Endpoint) &&
            !Endpoint.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !Endpoint.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            yield return "Endpoint 需要以 http:// 或 https:// 开头";

        switch (Type)
        {
            case StorageType.CloudflareR2:
                if (string.IsNullOrWhiteSpace(AccountId) && string.IsNullOrWhiteSpace(Endpoint))
                    yield return "R2 需要填写账号 ID 或 endpoint";
                if (string.IsNullOrWhiteSpace(AccessKey)) yield return "R2 需要填写 Access Key ID";
                if (string.IsNullOrWhiteSpace(SecretKey)) yield return "R2 需要填写 Secret Access Key";
                if (string.IsNullOrWhiteSpace(Bucket)) yield return "R2 需要填写桶名";
                break;
            case StorageType.S3Compatible:
                if (string.IsNullOrWhiteSpace(AccessKey)) yield return "S3 需要填写 Access Key ID";
                if (string.IsNullOrWhiteSpace(SecretKey)) yield return "S3 需要填写 Secret Access Key";
                if (string.IsNullOrWhiteSpace(Bucket)) yield return "S3 需要填写桶名";
                break;
            case StorageType.WebDav:
                if (string.IsNullOrWhiteSpace(Url)) yield return "WebDAV 需要填写 URL";
                else if (!Url.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                         !Url.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    yield return "WebDAV URL 需要以 http:// 或 https:// 开头";
                break;
            case StorageType.Sftp:
            case StorageType.Ftp:
                if (string.IsNullOrWhiteSpace(Host)) yield return "需要填写主机地址";
                if (string.IsNullOrWhiteSpace(Username)) yield return "需要填写用户名";
                break;
        }
    }
}

public sealed class AppConfig
{
    public List<DriveConfig> Drives { get; set; } = new();
    public bool StartWithWindows { get; set; }
    public bool DarkMode { get; set; }
    public bool LogExpanded { get; set; } = true;
    public bool UseSystemProxy { get; set; } = true;
}
