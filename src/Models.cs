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
    // Domestic / Personal cloud drives
    Pan123,
    GuangyaPan,
    GoogleDrive,
    OneDrive,
    Dropbox,
    Mega,
    PCloud,
    Koofr,
    YandexDisk,
    // Enterprise object storage
    AwsS3,
    AliyunOss,
    TencentCos,
    BackblazeB2,
}

public enum StorageCategory
{
    All,
    Personal,
    ObjectStorage,
    Nas,
}

public static class StorageTypeNames
{
    public static string Display(StorageType t) => t switch
    {
        StorageType.CloudflareR2 => "Cloudflare R2",
        StorageType.AwsS3        => "Amazon S3",
        StorageType.AliyunOss    => "阿里云 OSS",
        StorageType.TencentCos   => "腾讯云 COS",
        StorageType.BackblazeB2  => "Backblaze B2",
        StorageType.S3Compatible => "S3 兼容存储",
        StorageType.Pan123       => "123网盘",
        StorageType.GuangyaPan   => "光鸭网盘",
        StorageType.GoogleDrive  => "Google Drive",
        StorageType.OneDrive     => "Microsoft OneDrive",
        StorageType.Dropbox      => "Dropbox",
        StorageType.Mega         => "MEGA",
        StorageType.PCloud       => "pCloud",
        StorageType.Koofr        => "Koofr",
        StorageType.YandexDisk   => "Yandex Disk",
        StorageType.WebDav       => "WebDAV",
        StorageType.Sftp         => "SFTP",
        StorageType.Ftp          => "FTP",
        _                        => t.ToString(),
    };

    public static string ShortBadge(StorageType t) => t switch
    {
        StorageType.CloudflareR2 => "R2",
        StorageType.AwsS3        => "AWS",
        StorageType.AliyunOss    => "OSS",
        StorageType.TencentCos   => "COS",
        StorageType.BackblazeB2  => "B2",
        StorageType.S3Compatible => "S3",
        StorageType.Pan123       => "123",
        StorageType.GuangyaPan   => "光鸭",
        StorageType.GoogleDrive  => "GDrive",
        StorageType.OneDrive     => "OneDrv",
        StorageType.Dropbox      => "DBox",
        StorageType.Mega         => "MEGA",
        StorageType.PCloud       => "pCloud",
        StorageType.Koofr        => "Koofr",
        StorageType.YandexDisk   => "Yandex",
        StorageType.WebDav       => "DAV",
        StorageType.Sftp         => "SFTP",
        StorageType.Ftp          => "FTP",
        _                        => "云盘",
    };

    public static StorageCategory CategoryOf(StorageType t) => t switch
    {
        StorageType.Pan123 or StorageType.GuangyaPan or StorageType.GoogleDrive or
        StorageType.OneDrive or StorageType.Dropbox or StorageType.Mega or
        StorageType.PCloud or StorageType.Koofr or StorageType.YandexDisk
            => StorageCategory.Personal,

        StorageType.CloudflareR2 or StorageType.AwsS3 or StorageType.AliyunOss or
        StorageType.TencentCos or StorageType.BackblazeB2 or StorageType.S3Compatible
            => StorageCategory.ObjectStorage,

        _ => StorageCategory.Nas,
    };

    public static bool IsObjectStorage(StorageType t) =>
        t is StorageType.CloudflareR2 or StorageType.S3Compatible
          or StorageType.AwsS3 or StorageType.AliyunOss
          or StorageType.TencentCos or StorageType.BackblazeB2;

    public static bool IsS3Backend(StorageType t) =>
        t is StorageType.CloudflareR2 or StorageType.S3Compatible
          or StorageType.AwsS3 or StorageType.AliyunOss or StorageType.TencentCos;

    public static bool IsWebDavFamily(StorageType t) =>
        t is StorageType.WebDav or StorageType.Pan123 or StorageType.GuangyaPan;

    public static bool IsOAuthBackend(StorageType t) =>
        t is StorageType.GoogleDrive or StorageType.OneDrive or StorageType.Dropbox
          or StorageType.PCloud or StorageType.YandexDisk;

    public static string RcloneAuthBackend(StorageType t) => t switch
    {
        StorageType.GoogleDrive => "drive",
        StorageType.OneDrive    => "onedrive",
        StorageType.Dropbox     => "dropbox",
        StorageType.PCloud      => "pcloud",
        StorageType.YandexDisk  => "yandex",
        _                       => null,
    };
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
    public string CacheDir { get; set; } = "";        // optional per-drive custom VFS cache directory

    // R2 / S3 / OSS / COS / B2
    public string AccountId { get; set; } = "";       // R2 only, used to build endpoint
    public string Endpoint { get; set; } = "";
    public string Region { get; set; } = "";          // S3 / AWS / OSS / COS
    public string Bucket { get; set; } = "";
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";       // secret

    // WebDAV / 123Pan / GuangyaPan
    public string Url { get; set; } = "";

    // SFTP / FTP / WebDAV / MEGA / Koofr
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";        // secret
    public string KeyFile { get; set; } = "";         // SFTP only

    // OAuth (Google Drive / OneDrive / Dropbox / pCloud / Yandex)
    public string OAuthToken { get; set; } = "";      // secret (JSON token)
    public string OneDriveDriveId { get; set; } = "";
    public string OneDriveDriveType { get; set; } = "personal";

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

        if (StorageTypeNames.IsS3Backend(Type) && !string.IsNullOrWhiteSpace(Endpoint) &&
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

            case StorageType.AwsS3:
            case StorageType.AliyunOss:
            case StorageType.TencentCos:
            case StorageType.S3Compatible:
                if (string.IsNullOrWhiteSpace(AccessKey)) yield return "需要填写 Access Key ID";
                if (string.IsNullOrWhiteSpace(SecretKey)) yield return "需要填写 Secret Access Key";
                if (string.IsNullOrWhiteSpace(Bucket)) yield return "需要填写桶名";
                if (Type is StorageType.AliyunOss or StorageType.TencentCos && string.IsNullOrWhiteSpace(Endpoint))
                    yield return "需要填写 Endpoint（例如 https://oss-cn-hangzhou.aliyuncs.com）";
                break;

            case StorageType.BackblazeB2:
                if (string.IsNullOrWhiteSpace(AccessKey)) yield return "B2 需要填写 Key ID / Account ID";
                if (string.IsNullOrWhiteSpace(SecretKey)) yield return "B2 需要填写 Application Key";
                if (string.IsNullOrWhiteSpace(Bucket)) yield return "B2 需要填写桶名";
                break;

            case StorageType.WebDav:
            case StorageType.Pan123:
            case StorageType.GuangyaPan:
                if (string.IsNullOrWhiteSpace(Url))
                    yield return $"{StorageTypeNames.Display(Type)} 需要填写 WebDAV 地址（URL）";
                else if (!Url.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                         !Url.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    yield return "WebDAV URL 需要以 http:// 或 https:// 开头";
                break;

            case StorageType.Sftp:
            case StorageType.Ftp:
                if (string.IsNullOrWhiteSpace(Host)) yield return "需要填写主机地址";
                if (string.IsNullOrWhiteSpace(Username)) yield return "需要填写用户名";
                break;

            case StorageType.Mega:
            case StorageType.Koofr:
                if (string.IsNullOrWhiteSpace(Username)) yield return "需要填写登录邮箱/用户名";
                if (string.IsNullOrWhiteSpace(Password)) yield return "需要填写密码（Koofr 请填应用专用密码）";
                break;

            case StorageType.GoogleDrive:
            case StorageType.OneDrive:
            case StorageType.Dropbox:
            case StorageType.PCloud:
            case StorageType.YandexDisk:
                if (string.IsNullOrWhiteSpace(OAuthToken))
                    yield return $"请先点击「浏览器授权登录」获取 {StorageTypeNames.Display(Type)} 授权令牌";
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
    public string CacheDir { get; set; } = "";        // global custom VFS cache root folder (blank = default LocalAppData)
}
