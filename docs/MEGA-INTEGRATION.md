# Petrichor 与 Mega R10

## 2026-12-16 正式环境迁移（`https://api.mobilecore.win`）与统一第一方签名

- Release 构建默认打包 `src/Petrichor.App/MegaService.production.json` 为 `MegaService.json`，指向统一正式 API 入口 `https://api.mobilecore.win` 及既有 App ID `app-7e9847e9ec7080a7`。
- 不再注入 `MegaTestIssuer.cer`，也不再区分 Dev / SharedBeta 多套签名渠道；全部第一方应用统一采用 Mega 签名证书（`CN=MegaApp-UwpProbe-Test`，指纹 `718A5E27677C6F4C33A2B9908A3A054239CA09A5`），保留 `Petrichor.Music` 独立包名与 `PhoneProductId`。
- 首次从旧 `CN=Petrichor.Development` 或其他历史签名版本切换时，如系统提示签名冲突，请先备份本地歌单/下载目录并在卸载旧包后重新安装（安装前请先安装公开根证书 `MegaApp-Signing-Cert.cer` 至“受信任人/TrustedPeople”或“本地计算机-受信任的根证书颁发机构”，切勿索取或分发私钥/PFX）。
- 同签名原位升级（如与后续统一签名版本间升级）会自动将旧 `:6680` 设置与 PasswordVault `TokenRecord.Authority` 迁移至 `https://api.mobilecore.win`。

## 2026-12-13 外部内测 0.3.3.6

本轮以远端 main 6947eee 及集成分支 266eade 为基础。远端 Windows 项目未找到用户描述的无损版，以下是新增实现，未覆盖其他设备上未推送的代码。

- “更多”增加无损音质，按账号权限请求 FLAC。服务没有提供该音源时请求常规音质，保留试听和不可播放限制。已下载的本地文件仍优先播放。下载目录使用系统选择器与 FutureAccessList；每条下载保存原目录令牌，避免切换后旧文件失联。不会搬移已有文件。
- “搜索 → 播客”列出电台，进入后按页读取节目，按节目主音轨 ID 播放。播放器支持双击和捏合缩放。横屏收起导航与辅助按钮，保留封面、同步歌词、进度、时间和播放控制。歌单和播放器使用 E72D 分享图标。
- “更多 → 登录 Mega”使用包内地址和 App ID。仅含测试签发者的测试包使用同源应用内登录页，保留 PKCE、回调校验和手动授权。通用包仍使用 WebAuthenticationBroker。收听活动仍须用户主动打开。
- 构建清单为 0.3.3.5。用 MegaApp-Ecosystem 的 New-TestTrustPackage.ps1 再签名得到 0.3.3.6。开发机升级保留 CN=Petrichor.Development。仅新用户内测包增加 -SharedBetaPublisher，与 Social 共用签名并使用独立 PhoneProductId。两者不能相互原位升级。不要卸载有本地数据的旧版本。
- `dotnet run --project tests/Petrichor.Core.Tests -c Release -- --media-check` 通过 53 项离线检查、实际播客搜索、节目列表和播放地址读取。匿名请求返回 MP3 约 320 kbps。无损返回值处理经固定响应测试，尚需有权限的账号验证实际 FLAC 播放。真机还需检查选目录跨重启、屏幕旋转、缩放、分享、登录回跳以及在全新设备上的证书信任。

下方为早期版本与通用构建说明。

## 接入

服务端部署并应用迁移后，用有权管理应用的账号，在 MegaApp-Ecosystem 的 `reboot/platform-v2` 分支执行 `scripts/first-party/Register-Petrichor.ps1 -BaseUrl $origin`。通过当前进程的 `MEGAAPP_DEVELOPER_TOKEN` 提供会话。此脚本使用同目录的 `petrichor.json` 注册版本 1.0.0 和声明式模板。记录目标实例返回的 AppId，不要使用临时测试库的 ID。

1. 在 Social 与 Petrichor 中设置同一 HTTPS 服务根地址。在 Petrichor 设置中填写 AppId，启用 Mega 并登录。回调为 `petrichor://auth/callback`，授权范围为 `profile.read activity.write content.share offline_access`。
2. 两个应用使用同一分享者账号。接收者使用另一个账号。若选择好友可见，先互加好友。音乐服务登录和 Mega 登录各自独立。
3. 在 Social 的隐私页开启活动共享，按需开启历史记录。在 Petrichor 授权下配置 `petrichor.playback.started` 的实时、历史和可见范围，在 Petrichor 设置中开启播放活动。单独分享歌曲无需开启播放活动。
4. 登录凭据由 PasswordVault 保存并核对服务来源。旧凭据缺少来源标识时需重新登录。切换实例前先退出。不要将音乐账号凭据、音频链接或 Mega 令牌写入卡片。

## 测试实例打包

MSBuild 可选属性 `MegaServiceConfig` 指向仅包含公开配置的 JSON 文件。字段 `baseUrl` 使用 HTTPS 根地址，`appId` 使用该实例实际注册的 Petrichor App ID。构建会将其放入包根目录的 MegaService.json。没有设置此属性时仍可手动配置。已有地址或 App ID 均优先保留，不会因为安装新包改变连接，也不会默认开启授权或活动共享。不要在此文件中存放凭据。

2026-12-13 已在测试实例通过 HTTPS、WSS、浏览器表单授权、刷新令牌、歌曲卡片和活动的双账号 API 验证。测试使用真实服务与独立 PostgreSQL，未模拟用户在手机端的系统操作。

## R10 测试签发者和本机代理

本次集成基于远端 main 的 6947eee，清单版本为 0.3.3.1。集成版 5b4375d 构建 0.3.3.3。带专用测试签发者的 Live 包由 MegaApp-Ecosystem 仓库下的 `scripts/first-party/New-TestTrustPackage.ps1` 再签名，版本为 0.3.3.4。两个架构均核对了二进制及配置的哈希。没有将测试签发者写入通用构建。

在 Windows 本机使用回环代理时，先检查 `CheckNetIsolation.exe LoopbackExempt -s` 是否包含实际安装的包族。桌面测试仅给 Petrichor 补了该豁免。撤销使用交付目录的 `Remove-R10PetrichorLoopback.ps1`。系统登录窗口的证书和回环行为仍需交互验证。

2026-12-13 在临时 x86 .NET Native UWP 容器中运行 MegaSession 的授权码交换、刷新、凭据恢复、用户信息读取和退出，均通过。测试通过 HTTPS 表单完成账号登录与同意，替换了需要窗口的 WebAuthenticationBroker 调用。未启动播放器或使用音乐账号。

## 用户路径

- 从播放器分享当前歌曲，或长按、右击搜索结果、专辑、歌手和歌单中的一首歌。系统分享面板携带 `MegaApp.ShareEnvelope`，普通分享目标可读取文本。Social 预览私有草稿，提交后绑定社区或一个会话。
- `petrichor://track/{id}` 只接受规范正整数。冷启动时等待音乐会话恢复，读取歌曲并由用户决定是否播放。请求流成功后再加入队列。专辑和歌单也有各自的注册类型。
- 实际播放状态触发同步。在首次写入播放元数据前读取账号开关。按设备和歌曲串行处理开始、暂停、恢复、切歌和结束。播放期间每 30 秒续期，暂停后停发。历史事件使用稳定的 client_event_id。断线时本地播放不依赖 Mega，服务端通过 TTL 清理失联状态。

## 验证边界

- `dotnet run --project tests/Petrichor.Core.Tests` 覆盖载荷和 URI 校验。ARM32 Release 0.3.3.3 使用 .NET Native，最低版本保留 10.0.15063.0。
- 真实 PostgreSQL、OAuth 及跨账号读写测试位于 MegaApp-Ecosystem 的 `tests/Server.IntegrationTests/Content/ShareClosureTests.cs`。完整进度见同仓库 `docs/acceptance-r10.md`。
- 仍需在真实 Windows Phone 上验证升级、浏览器授权、系统分享和协议唤起、音乐版权失败、后台音频、系统媒体键、休眠、断网与恢复。服务端测试不能替代这些操作。
