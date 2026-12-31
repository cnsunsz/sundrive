using System;
using System.Collections.Generic;
using System.Linq;

namespace SunDrive;

/// <summary>Plain assertion self-test for the pure logic. Runs anywhere.</summary>
public static class SelfTest
{
    private static int _passed, _failed;

    private static void Check(string name, bool condition, string detail = "")
    {
        if (condition) { _passed++; Console.WriteLine($"  PASS {name}"); }
        else { _failed++; Console.WriteLine($"  FAIL {name} {detail}"); }
    }

    public static int Run()
    {
        Console.WriteLine("SunDrive self-test");

        // --- obscure roundtrip ---
        foreach (var pw in new[] { "hello", "p@ss w0rd!#$", "中文密码123", new string('x', 100) })
            Check($"obscure roundtrip [{pw[..Math.Min(8, pw.Length)]}...]",
                Core.Reveal(Core.Obscure(pw)) == pw);
        Check("obscure empty", Core.Obscure("") == "" && Core.Reveal("") == "");
        // print a sample so it can be cross-checked with `rclone reveal`
        Console.WriteLine($"  sample obscured('sundrive-test') = {Core.Obscure("sundrive-test")}");

        // --- R2 conf ---
        var r2 = new DriveConfig
        {
            Name = "我的R2", Type = StorageType.CloudflareR2, DriveLetter = "R",
            AccountId = "0123456789abcdef0123456789abcdef",
            AccessKey = "AKIDEXAMPLE", SecretKey = "secret-example", Bucket = "my-bucket",
            RemotePath = "videos/2026",
        };
        var conf = Core.BuildRcloneConf(new[] { r2 });
        Check("r2 conf provider", conf.Contains("provider = Cloudflare"));
        Check("r2 conf endpoint from account id",
            conf.Contains("endpoint = https://0123456789abcdef0123456789abcdef.r2.cloudflarestorage.com"));
        Check("r2 conf keys", conf.Contains("access_key_id = AKIDEXAMPLE") &&
                               conf.Contains("secret_access_key = secret-example"));
        Check("r2 remote target", Core.RemoteTarget(r2) == $"{r2.RemoteName}:my-bucket/videos/2026",
            Core.RemoteTarget(r2));

        var r2b = r2.Clone(); r2b.Endpoint = "https://custom.example.com"; r2b.RemotePath = "";
        Check("r2 explicit endpoint wins", Core.R2Endpoint(r2b) == "https://custom.example.com");
        Check("r2 target no subdir", Core.RemoteTarget(r2b) == $"{r2b.RemoteName}:my-bucket");

        // --- other backends ---
        var s3 = new DriveConfig
        {
            Name = "s3", Type = StorageType.S3Compatible, DriveLetter = "S",
            Endpoint = "https://s3.example.com", Region = "us-east-1",
            AccessKey = "ak", SecretKey = "sk", Bucket = "b",
        };
        var dav = new DriveConfig
        {
            Name = "dav", Type = StorageType.WebDav, DriveLetter = "W",
            Url = "https://dav.example.com/remote.php/dav", Username = "alice", Password = "dav-pw",
        };
        var sftp = new DriveConfig
        {
            Name = "sftp", Type = StorageType.Sftp, DriveLetter = "T",
            Host = "example.com", Port = 2222, Username = "bob", KeyFile = @"C:\Users\bob\.ssh\id_ed25519",
        };
        var ftp = new DriveConfig
        {
            Name = "ftp", Type = StorageType.Ftp, DriveLetter = "F",
            Host = "ftp.example.com", Username = "carol", Password = "ftp-pw",
        };
        conf = Core.BuildRcloneConf(new[] { s3, dav, sftp, ftp });
        Check("s3 conf", conf.Contains("provider = Other") && conf.Contains("region = us-east-1"));
        Check("webdav conf", conf.Contains("type = webdav") && conf.Contains("user = alice"));
        Check("webdav password obscured, not plaintext",
            !conf.Contains("dav-pw") && conf.Contains("pass = "));
        Check("sftp key file, no password", conf.Contains("key_file =") && conf.Contains("port = 2222"));
        Check("ftp password obscured", !conf.Contains("ftp-pw"));
        Check("dav target root", Core.RemoteTarget(dav) == $"{dav.RemoteName}:");

        // --- mount args ---
        var args = Core.BuildMountArgs(r2, @"C:\Users\x\AppData\Roaming\SunDrive\rclone.conf");
        Check("mount args target+letter", args[0] == "mount" && args[2] == "R:");
        Check("mount args cache full", args.Contains("--vfs-cache-mode") &&
              args[args.IndexOf("--vfs-cache-mode") + 1] == "full");
        Check("mount args cache size default", args[args.IndexOf("--vfs-cache-max-size") + 1] == "50G");
        Check("mount args s3 chunk for R2", args.Contains("--s3-chunk-size"));
        Check("mount args writable by default", !args.Contains("--read-only"));

        var ro = dav.Clone(); ro.ReadOnly = true; ro.CacheMaxSize = "10G";
        var roArgs = Core.BuildMountArgs(ro, "conf");
        Check("mount args read-only flag", roArgs.Contains("--read-only"));
        Check("mount args no s3 chunk for webdav", !roArgs.Contains("--s3-chunk-size"));
        Check("mount args custom cache size", roArgs[roArgs.IndexOf("--vfs-cache-max-size") + 1] == "10G");

        // --- config serialization with fake protector ---
        var app = new AppConfig { StartWithWindows = true, Drives = new List<DriveConfig> { r2, dav } };
        string Protect(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("X" + s));
        string Unprotect(string s) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(s))[1..];
        var json = Core.SerializeConfig(app, Protect);
        Check("json has no plaintext secret", !json.Contains("secret-example") && !json.Contains("dav-pw"));
        Check("json marks encrypted", json.Contains("enc:"));
        var back = Core.DeserializeConfig(json, Unprotect);
        Check("json roundtrip drives", back.Drives.Count == 2 && back.StartWithWindows);
        Check("json roundtrip secret", back.Drives[0].SecretKey == "secret-example");
        Check("json roundtrip password", back.Drives[1].Password == "dav-pw");
        Check("json roundtrip type", back.Drives[0].Type == StorageType.CloudflareR2 &&
                                     back.Drives[1].Type == StorageType.WebDav);
        Check("original config untouched by serialize", r2.SecretKey == "secret-example");

        // --- validation ---
        Check("validate ok drive", !r2.Validate().Any());
        var bad = new DriveConfig { Name = "", Type = StorageType.CloudflareR2, DriveLetter = "1" };
        Check("validate catches problems", bad.Validate().Count() >= 3,
            string.Join(";", bad.Validate()));

        // --- bucket list parsing (rclone lsd output) ---
        var lsd = "          -1 2026-01-01 00:00:00        -1 my-bucket\n" +
                  "          -1 2025-12-31 23:59:59        -1 photos-2026\n" +
                  "           0 2026-06-15 12:30:45         0 archive\n";
        var buckets = Core.ParseBucketList(lsd);
        Check("parse buckets count", buckets.Count == 3, string.Join(",", buckets));
        Check("parse buckets names", buckets[0] == "my-bucket" && buckets[1] == "photos-2026" &&
              buckets[2] == "archive");
        Check("parse buckets empty output", Core.ParseBucketList("").Count == 0 &&
              Core.ParseBucketList(null).Count == 0 && Core.ParseBucketList("  \n \n").Count == 0);
        var spaced = Core.ParseBucketList("          -1 2026-01-01 00:00:00        -1 my bucket name\r\n");
        Check("parse bucket name with spaces", spaced.Count == 1 && spaced[0] == "my bucket name",
            string.Join(",", spaced));
        Check("parse buckets ignores junk lines",
            Core.ParseBucketList("NOTICE: something\n" + lsd).Count == 3);
        var dup = Core.ParseBucketList(lsd + "          -1 2026-01-02 00:00:00        -1 my-bucket\n");
        Check("parse buckets dedupes", dup.Count == 3);

        // --- v0.2.1 mount robustness ---
        var rcArgs = Core.BuildMountArgs(r2, "conf", rcPort: 5572, rcPass: "pw123");
        Check("mount args rc enabled", rcArgs.Contains("--rc") &&
              rcArgs[rcArgs.IndexOf("--rc-addr") + 1] == "127.0.0.1:5572" &&
              rcArgs[rcArgs.IndexOf("--rc-pass") + 1] == "pw123");
        Check("mount args no rc by default", !args.Contains("--rc"));
        var backslash = r2.Clone(); backslash.RemotePath = @"\videos\2026\";
        Check("remote path backslashes normalized",
            Core.RemoteTarget(backslash) == $"{backslash.RemoteName}:my-bucket/videos/2026",
            Core.RemoteTarget(backslash));
        var badCache = r2.Clone(); badCache.CacheMaxSize = "fifty";
        Check("validate bad cache size", badCache.Validate().Any(e => e.Contains("缓存")));
        var badPort = ftp.Clone(); badPort.Port = 70000;
        Check("validate bad port", badPort.Validate().Any(e => e.Contains("端口")));
        var badUrl = dav.Clone(); badUrl.Url = "dav.example.com";
        Check("validate webdav url scheme", badUrl.Validate().Any(e => e.Contains("URL")));
        // config with nulls / undecryptable secret must not crash
        var broken = Core.DeserializeConfig(
            "{\"Drives\":[{\"Name\":\"x\",\"DriveLetter\":\"r\",\"SecretKey\":\"enc:not-base64!!\",\"Password\":null}]}",
            s2 => throw new Exception("dpapi fail"));
        Check("deserialize tolerates nulls + bad secret",
            broken.Drives.Count == 1 && broken.Drives[0].SecretKey == "" &&
            broken.Drives[0].Password == "" && broken.Drives[0].DriveLetter == "R" &&
            broken.Drives[0].CacheMaxSize == "50G");

        // --- v0.3.0 bug fixes & optimizations ---
        var dirtyR2 = r2.Clone();
        dirtyR2.AccessKey = "  AKID \r\n";
        dirtyR2.SecretKey = "secret\n";
        dirtyR2.AccountId = "  abc123  ";
        var dirtyConf = Core.BuildRcloneConf(new[] { dirtyR2 });
        Check("ini values trimmed and newline-stripped",
            dirtyConf.Contains("access_key_id = AKID") &&
            dirtyConf.Contains("secret_access_key = secret") &&
            dirtyConf.Contains("endpoint = https://abc123.r2.cloudflarestorage.com"));

        Check("volume name sanitized",
            Core.SanitizeVolumeName("My:Cloud/Drive*?") == "SunDrive-MyCloudDrive" &&
            Core.SanitizeVolumeName("我的R2") == "SunDrive-我的R2");

        var davWithStaleEndpoint = dav.Clone();
        davWithStaleEndpoint.Endpoint = "not-a-url";
        Check("stale endpoint ignored for webdav validation",
            !davWithStaleEndpoint.Validate().Any(),
            string.Join(";", davWithStaleEndpoint.Validate()));

        var gbCache = r2.Clone(); gbCache.CacheMaxSize = "50GB";
        Check("validate accepts 50GB cache size", !gbCache.Validate().Any());

        Check("format bytes & speed",
            Core.FormatBytes(1024 * 1024) == "1 MB" &&
            Core.FormatSpeed(0) == "空闲" &&
            Core.FormatSpeed(2048) == "2 KB/s");

        var darkCfg = new AppConfig { DarkMode = true, LogExpanded = false, UseSystemProxy = false, Drives = new List<DriveConfig> { r2 } };
        var darkJson = Core.SerializeConfig(darkCfg, Protect);
        var darkBack = Core.DeserializeConfig(darkJson, Unprotect);
        Check("config persists dark mode, log expanded & proxy",
            darkBack.DarkMode && !darkBack.LogExpanded && !darkBack.UseSystemProxy);

        // --- v0.3.1 anti-freeze mount flags & Windows proxy parsing ---
        Check("mount args include network-mode & anti-freeze flags",
            args.Contains("--network-mode") &&
            args.Contains("--vfs-fast-fingerprint") &&
            args.Contains("--vfs-read-chunk-size") &&
            args.Contains("--no-modtime") &&
            args.Contains("--no-checksum") &&
            args.Contains("--timeout"));
        Check("webdav mount args omit s3-only no-modtime",
            roArgs.Contains("--network-mode") && !roArgs.Contains("--no-modtime"));

        var p1 = Core.ParseWindowsProxy("127.0.0.1:10808");
        Check("parse simple host:port proxy",
            p1.HttpProxy == "http://127.0.0.1:10808" && p1.HttpsProxy == "http://127.0.0.1:10808");
        var p2 = Core.ParseWindowsProxy("http=127.0.0.1:7890;https=127.0.0.1:7891");
        Check("parse multi-protocol proxy",
            p2.HttpProxy == "http://127.0.0.1:7890" && p2.HttpsProxy == "http://127.0.0.1:7891");
        var p3 = Core.ParseWindowsProxy("socks=127.0.0.1:1080");
        Check("parse socks proxy",
            p3.HttpProxy == "socks5://127.0.0.1:1080" && p3.HttpsProxy == "socks5://127.0.0.1:1080");
        var p4 = Core.ParseWindowsProxy("");
        Check("parse empty proxy", p4.HttpProxy == null && p4.HttpsProxy == null);

        // --- v0.4.0 managed cache-dir ---
        var cachedArgs = Core.BuildMountArgs(r2, "conf", rcPort: 5572, rcPass: "pw", cacheDir: @"C:\cache\sundrive");
        Check("mount args include custom cache-dir",
            cachedArgs.Contains("--cache-dir") &&
            cachedArgs[cachedArgs.IndexOf("--cache-dir") + 1] == @"C:\cache\sundrive");

        // --- v0.4.1 R2 ACL fix & server-side move/copy ---
        var r2ConfOnly = Core.BuildRcloneConf(new[] { r2 });
        Check("r2 conf omits unsupported acl header", !r2ConfOnly.Contains("acl ="));
        Check("join remote target normalizes paths",
            Core.JoinRemoteTarget(r2, @"\foo\bar\..\baz\") == $"{r2.RemoteName}:my-bucket/videos/2026/foo/baz" &&
            Core.JoinRemoteTarget(dav, "docs/a.txt") == $"{dav.RemoteName}:docs/a.txt");
        var ssMove = Core.BuildServerSideOpArgs(r2, isMove: true, "a/1.mp4", "b/1.mp4", "conf");
        Check("server-side moveto args",
            ssMove[0] == "moveto" &&
            ssMove[1] == $"{r2.RemoteName}:my-bucket/videos/2026/a/1.mp4" &&
            ssMove[2] == $"{r2.RemoteName}:my-bucket/videos/2026/b/1.mp4" &&
            ssMove.Contains("--no-modtime") && ssMove.Contains("--no-checksum"));
        var ssCopy = Core.BuildServerSideOpArgs(dav, isMove: false, "x", "y", "conf");
        Check("server-side copyto args", ssCopy[0] == "copyto" && !ssCopy.Contains("--no-modtime"));

        // --- v0.4.1 other backends (S3 / WebDAV / SFTP / FTP) ---
        var s3ConfOnly = Core.BuildRcloneConf(new[] { s3 });
        Check("s3 conf omits acl and sets no_check_bucket",
            !s3ConfOnly.Contains("acl =") && s3ConfOnly.Contains("no_check_bucket = true"));
        var davConfOnly = Core.BuildRcloneConf(new[] { dav });
        Check("webdav detects nextcloud vendor", davConfOnly.Contains("vendor = nextcloud"));
        var sftpAbs = sftp.Clone(); sftpAbs.RemotePath = "/data/backups/"; sftpAbs.Password = "keypass";
        Check("sftp preserves leading slash for absolute path",
            Core.RemoteTarget(sftpAbs) == $"{sftpAbs.RemoteName}:/data/backups", Core.RemoteTarget(sftpAbs));
        var sftpConfOnly = Core.BuildRcloneConf(new[] { sftpAbs });
        Check("sftp supports key_file_pass when both key and pass provided",
            sftpConfOnly.Contains("key_file =") && sftpConfOnly.Contains("key_file_pass ="));
        var ftpTls = ftp.Clone(); ftpTls.SkipTlsVerify = true;
        var ftpConfOnly = Core.BuildRcloneConf(new[] { ftpTls });
        Check("ftp limits concurrency and supports skip tls",
            ftpConfOnly.Contains("concurrency = 2") && ftpConfOnly.Contains("no_check_certificate = true"));
        var tlsArgs = Core.BuildMountArgs(ftpTls, "conf");
        Check("mount args include --no-check-certificate when SkipTlsVerify is true",
            tlsArgs.Contains("--no-check-certificate"));

        // --- v0.4.2 >5GB R2/S3 parallel multipart server-side copy ---
        Check("r2 mount args tune >5GB parallel multipart copy",
            args.Contains("--s3-copy-cutoff") &&
            args[args.IndexOf("--s3-copy-cutoff") + 1] == "500M" &&
            args.Contains("--s3-upload-concurrency") &&
            args.Contains("--s3-disable-checksum") &&
            args[args.IndexOf("--timeout") + 1] == "5m");

        // --- v0.5.0 123Pan, Guangyapan, OAuth drives, OSS/COS/B2 & custom cache dir ---
        var p123 = new DriveConfig { Name = "123", Type = StorageType.Pan123, DriveLetter = "M", Url = "https://webdav-123pan.cn/webdav", Username = "13800000000", Password = "app-password" };
        var gy = new DriveConfig { Name = "光鸭", Type = StorageType.GuangyaPan, DriveLetter = "G", Url = "http://127.0.0.1:5244/dav/guangya", Username = "admin", Password = "pw" };
        var gd = new DriveConfig { Name = "GDrive", Type = StorageType.GoogleDrive, DriveLetter = "N", OAuthToken = "{\"access_token\":\"tok123\"}" };
        var oss = new DriveConfig { Name = "OSS", Type = StorageType.AliyunOss, DriveLetter = "O", Endpoint = "https://oss-cn-hangzhou.aliyuncs.com", AccessKey = "ak", SecretKey = "sk", Bucket = "b1" };
        var b2 = new DriveConfig { Name = "B2", Type = StorageType.BackblazeB2, DriveLetter = "B", AccessKey = "kid", SecretKey = "akey", Bucket = "b2b" };
        var koofr = new DriveConfig { Name = "Koofr", Type = StorageType.Koofr, DriveLetter = "K", Username = "u@e.com", Password = "kpw" };
        var multiConf = Core.BuildRcloneConf(new[] { p123, gy, gd, oss, b2, koofr });
        Check("123pan & guangyapan generate webdav conf",
            multiConf.Contains("https://webdav-123pan.cn/webdav") && multiConf.Contains("http://127.0.0.1:5244/dav/guangya"));
        Check("gdrive, aliyun oss, b2, koofr conf valid",
            multiConf.Contains("type = drive") && multiConf.Contains("provider = Alibaba") &&
            multiConf.Contains("type = b2") && multiConf.Contains("password = "));
        Check("oauth token encrypted in drives.json",
            Core.SerializeConfig(new AppConfig { Drives = new List<DriveConfig> { gd } }, Protect).Contains("enc:") &&
            !Core.SerializeConfig(new AppConfig { Drives = new List<DriveConfig> { gd } }, Protect).Contains("tok123"));
        Check("parse rclone authorize token",
            Core.ParseRcloneAuthToken("Paste --->\n{\"access_token\":\"abc\"}\n<---End paste") == "{\"access_token\":\"abc\"}");
        var customCfg = new AppConfig { CacheDir = @"D:\MyCache" };
        Check("custom global cache dir uses isolated sundrive-vfs subfolder",
            Core.ResolveCacheDir(r2, customCfg, @"C:\Local").EndsWith("sundrive-vfs") &&
            Core.ResolveCacheDir(r2, customCfg, @"C:\Local").StartsWith(@"D:\MyCache"));
        var perDrive = r2.Clone(); perDrive.CacheDir = @"E:\FastSSD";
        Check("per-drive cache dir overrides global cache dir",
            Core.ResolveCacheDir(perDrive, customCfg, @"C:\Local").StartsWith(@"E:\FastSSD"));

        // --- v0.5.1 Tencent COS default endpoint ---
        var cosDefault = new DriveConfig { Name = "COS", Type = StorageType.TencentCos, DriveLetter = "Q", AccessKey = "ak", SecretKey = "sk", Bucket = "b-123" };
        Check("tencent cos validates without manual endpoint", !cosDefault.Validate().Any());
        Check("tencent cos defaults to ap-guangzhou endpoint",
            Core.BuildRcloneConf(new[] { cosDefault }).Contains("endpoint = https://cos.ap-guangzhou.myqcloud.com"));
        var cosSh = cosDefault.Clone(); cosSh.Region = "ap-shanghai";
        Check("tencent cos derives endpoint from region",
            Core.TencentCosEndpoint(cosSh) == "https://cos.ap-shanghai.myqcloud.com");

        Console.WriteLine($"SunDrive self-test: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }
}
