using System;
using System.Collections.Generic;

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

    public static bool IsObjectStorage(StorageType t) =>
        t is StorageType.CloudflareR2 or StorageType.S3Compatible;
}

/// <summary>One configured storage / drive. Secret fields hold plaintext in memory;
/// they are encrypted (DPAPI on Windows) only when written to drives.json.</summary>
public sealed class DriveConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public StorageType Type { get; set; } = StorageType.CloudflareR2;
    public string DriveLetter { get; set; } = "R";
    public string RemotePath { get; set; } = "";      // sub-directory inside bucket / server root
    public bool AutoMount { get; set; }
    public bool ReadOnly { get; set; }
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
        if (DriveLetter.Length != 1 || DriveLetter[0] < 'C' || DriveLetter[0] > 'Z')
            yield return "盘符必须是 C-Z 之间的一个字母";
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
}
