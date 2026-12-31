# SunDrive

<p align="center"><img src="assets/icon.png" width="128" alt="SunDrive 图标"></p>

把云存储挂载为 Windows 本地盘符的桌面软件，参考 RaiDrive 的使用方式，但：

- **读写都可以**，包括 Cloudflare R2 / S3 这类对象存储（RaiDrive 免费版与学生版对对象存储只读）
- **不限盘数**（RaiDrive 免费版/学生版限 8 个盘）
- **没有广告**

底层使用 [rclone](https://rclone.org/) 的 `mount` 命令 + [WinFsp](https://winfsp.dev/) 文件系统驱动，SunDrive 本身是图形界面与进程管理层，不自己写驱动。

## 功能

- 存储类型：Cloudflare R2、S3 兼容存储、WebDAV、SFTP、FTP，全部可读写
- 每个存储独立选择盘符（C–Z，已占用会提示）、远程子目录、本地缓存上限、只读/可读写
- 挂载 / 卸载 / 全部挂载 / 全部卸载，状态显示（已挂载 / 挂载中 / 未挂载 / 出错）
- 开机自动挂载（单个存储）、开机自启 SunDrive
- 系统托盘：关闭窗口最小化到托盘，托盘菜单可全部挂载/卸载/退出
- 底部日志区显示 rclone 输出，方便排查
- 密钥在配置中用 Windows DPAPI（当前用户）加密存储
- iOS 风浅色界面：圆角卡片、胶囊按钮、iOS 开关、状态圆点（v0.2.0）
- R2 / S3 桶名自动加载：填好账号与密钥后自动列出账号下的桶，下拉选择，也可手输（v0.2.0，学 RaiDrive）
- v0.2.1：修复编辑窗在高 DPI 下布局塌陷；挂载超时自动报错清理、卸载走 rclone RC 优雅卸载刷缓存、开机自动挂载失败只记日志、单实例与 PerMonitorV2 高 DPI
- v0.3.0：全新浅色 / 深色双主题（Win11 DWM 原生深色标题栏与滚动条）、60fps 轻量动画与全矢量图标；彻底修复高 DPI 截断、缩放重影与 GDI 字体泄漏；修复 rclone 进程竞态与 UTF-8 乱码；新增全后端一键测试连接、RC 实时传输速率与累计流量显示、可折叠日志抽屉与托盘唤醒
- v0.3.1：针对 Windows + R2/S3 移动文件卡死进行挂载参数全面调优（`--network-mode` 网络盘模式、`--no-modtime`/`--no-checksum`/`--vfs-fast-fingerprint`、16M 读块与合理超时重试），并新增「系统代理」开关自动继承 Windows 系统代理
- v0.4.0：真正单文件版（内置压缩 `rclone.exe`，只需一个 `SunDrive.exe` 即可运行）；全链路零残留设计（Win32 Job Object 内核级防僵尸进程、退出自动优雅卸载并清理内置解压文件、临时 `rclone.conf` 与本地 VFS 缓存）
- v0.4.1：内置「云端直移 / 复制」文件整理器（直接调用服务端 API 移动、复制、重命名与建目录，0 本地流量并自动刷新挂载盘）；全面修复 R2/S3 `acl = private` 导致的移动异常、SFTP 绝对路径与带密码私钥、WebDAV 局域网直连免代理与 Nextcloud 识别、FTP 并发断连（421）及自签证书忽略开关；修复卸载/删除存储后资源管理器残留红叉幽灵网络盘符问题（`/core/quit` 优雅退出 + `WNetCancelConnection2` + `SHChangeNotify` 即时清理）
- v0.4.2：优化 R2 / S3 超过 5GB 超大文件服务端移动（`--s3-copy-cutoff 500M` + 8 并发分段服务端复制 + `--s3-disable-checksum` + `--timeout 5m`），避免大视频在 45s 超时中断或单段死等
- v0.5.0：扩展至 **18 种存储后端**，新增 **123网盘、光鸭网盘**、Google Drive / OneDrive / Dropbox / pCloud / Yandex Disk（内置一键浏览器 OAuth 授权）、MEGA / Koofr、Amazon S3 / 阿里云 OSS / 腾讯云 COS / Backblaze B2；支持**自定义全局及单盘本地 VFS 缓存文件夹**（独立 `sundrive-vfs` 子目录，安全清理不误删其他文件）

<!-- 截图占位：docs/screenshot.png -->

## 安装使用

1. 安装 [WinFsp](https://winfsp.dev/rel/)（一路下一步）。
2. 下载 Release 里的单文件 `SunDrive.exe`（或 `SunDrive-win-x64.zip`），直接双击运行即可——官方 `rclone` 已压缩内置在 `SunDrive.exe` 内部，无需额外放置 `rclone.exe`（如果同目录手动放了自定义 `rclone.exe` 仍可覆盖内置版本）。
3. 运行 `SunDrive.exe`，点「添加存储」：
   - **Cloudflare R2**：填账号 ID（或 endpoint）、Access Key ID、Secret Access Key，桶名会自动加载下拉选择（也可手输，或点「加载桶列表」手动刷新）。密钥在 Cloudflare 后台「R2 → 管理 R2 API 令牌」创建，权限选「对象读和写」。
   - **S3 兼容**：填 endpoint、region（可空）、Access Key、Secret Key，桶名同样自动加载。
   - **WebDAV**：填 URL、用户名、密码。
   - **SFTP / FTP**：填主机、端口、用户名、密码（SFTP 也可填私钥路径）。
4. 选盘符，点「挂载」，资源管理器里出现对应盘符即可读写。

挂载参数：`--vfs-cache-mode full`（写入先落本地缓存再后台上传，拖大文件不卡资源管理器）、缓存上限默认 50G 可改、`--dir-cache-time 5m`、`--buffer-size 64M`、`--transfers 4`，R2/S3 另加 `--s3-chunk-size 64M`。

注意：挂载盘里删除文件等于删除云端文件，没有回收站。

## 配置与安全

配置在 `%AppData%\SunDrive\`：

- `drives.json`：存储列表，密钥字段经 DPAPI 加密，只有当前 Windows 账号能解密。
- `rclone.conf`：SunDrive 生成给 rclone 用的配置，**里面含明文/可逆混淆的密钥**（rclone 的 obscure 只是防一眼看穿，不是加密）。不要把这个文件发给别人，也不要同步到公开位置。

## 从源码构建

需要 .NET 8 SDK（Windows 上构建，或任意平台交叉编译）：

```powershell
pip install pillow
python tools/make_icon.py   # 生成 assets/app.ico 与 assets/icon.png（图标二进制不进仓库）
dotnet publish SunDrive.csproj -c Release -o publish
```

产出自包含单文件 `publish\SunDrive.exe`（win-x64，无需预装 .NET 运行时）。

核心逻辑自测（任意平台可跑）：

```powershell
dotnet run --project tests/SelfTest
```

Windows 上也可以运行 `SunDrive.exe --selftest`。

## 路线图

- [x] Google Drive / OneDrive / Dropbox（OAuth 授权流程）
- [ ] 挂载失败自动重试与断线重连
- [x] 每盘流量/速度显示
- [x] 深色模式
- [x] 自定义本地缓存目录

## 许可证

- SunDrive 本项目：[MIT](LICENSE)
- [rclone](https://github.com/rclone/rclone)：MIT。Release 包内附带的 rclone.exe 为官方构建，版权归 rclone 作者所有。
- [WinFsp](https://github.com/winfsp/winfsp)：GPLv3，是独立安装的依赖，**不随本项目分发**，请从官网下载安装。
