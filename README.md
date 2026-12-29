# MyVPN

Windows 上的 Clash Verge Rev 分流管理器。让 Edge 直连校园网、Chrome 按订阅分流，同时为 Codex 和 Antigravity 单独选择出口。关闭主窗口后，可以从系统托盘切换节点和添加域名。

MyVPN 依赖本机运行的 Clash Verge Rev 和 Mihomo。项目不提供代理服务器、订阅或账号。

## 默认策略

| 应用 | 首次启用 | 可选策略 |
| --- | --- | --- |
| Edge | 全部直连 | 直连、智能分流 |
| Chrome | 智能分流 | 直连、智能分流 |
| Codex、Antigravity | 代理，使用 Clash 主节点 | 直连、代理、跟随 Clash 规则 |
| QQ、微信 | 直连 | 直连、代理、跟随 Clash 规则 |

**智能分流**保留订阅中的直连、拦截和专用策略组。对原来走主代理组的规则，Chrome 和 Edge 可以分别指定节点。两者共用一份优先直连名单。

**全部直连**会让该进程的新连接优先走本地网络，也会跳过订阅中的广告拦截和专用策略组。切换模式不会强制中断已有的长连接。

**固定节点**每两分钟通过 Clash 探测一次 `www.gstatic.com/generate_204`。连续两次探测失败后提示，不自动换线。若订阅移除了指定节点，MyVPN 会将对应分组设为拒绝连接，直到重新选择可用节点。

## 构建和启动

需要 Windows x64、.NET 6 SDK 和 .NET 6 Windows Desktop x64 运行时。当前项目目标框架为 `net6.0-windows`。请在仓库根目录执行 PowerShell 命令。

```powershell
dotnet publish .\src\MyVPN.csproj -c Release -o .\publish -p:DebugType=None
```

1. 启动 Clash Verge Rev，选择已有订阅，切换到规则模式并开启 TUN。确认要使用的主代理组和内核路径。
2. 如有需要，按下表设置环境变量，再从**同一 PowerShell 窗口**运行 `.\publish\MyVPN.exe`。
3. 点击「启用分流」。MyVPN 会备份订阅扩展，调用本机内核检查规则，再通过命名管道加载配置。首次加载可能引起短暂的网络波动。
4. 在「应用分流」逐项选择模式和节点。鼠标悬停在实时连接数上，可查看 Clash 报告的当前出口。

| 可选环境变量 | 默认值 | 用途 |
| --- | --- | --- |
| `MYVPN_MIHOMO` | `%ProgramFiles%\Clash Verge\verge-mihomo.exe` | 本机可信 Mihomo 可执行文件的绝对路径，用于校验配置 |
| `MYVPN_MAIN_GROUP` | `🔰 选择节点` | 首次接入时读取，必须与订阅中被普通代理规则引用的组名完全一致 |

例如，订阅主代理组名为 `Proxy`，内核位于其他安装目录时，可按实际情况调整以下命令。

```powershell
$env:MYVPN_MAIN_GROUP = 'Proxy'
$env:MYVPN_MIHOMO = 'C:\Apps\Clash Verge\verge-mihomo.exe'
.\publish\MyVPN.exe
```

PowerShell 的环境变量只在当前会话及其子进程中生效。启用登录自启前，如需自定义内核路径，请将其保存到 Windows 用户环境变量。修改后完全退出 MyVPN 并重新启动。已保存的主代理组优先于环境变量。

## 日常使用

- **校园网站直连**。在「直连名单」粘贴 `https://lib.example.edu.cn/books`，程序只保存 `lib.example.edu.cn`。默认包含子域名，可单独取消。保存后会尝试断开受影响的智能分流浏览器连接，下载可能中断。浏览器没有自动重试时请刷新页面。
- **UU 远程诊断**。查看 Clash 识别到的 UU 进程、实际出口、TCP 和 UDP 连接数及估算上行速率。最近 30 分钟的摘要仅保存在内存中。「测本地网络」会向本机网关发出 60 次 ICMP 探测。DIRECT 仅说明流量未走代理节点，无法据此判断远控是否点对点。此页不会添加 UU 规则。
- **托盘和自启**。关闭窗口收至托盘，右击图标可切换节点。可在「设置」开启当前用户登录自启。完全退出后，Clash 仍执行已加载的规则。

## 兼容范围与恢复

- 当前实现面向使用 Windows 命名管道的 Clash Verge Rev，读取 `%APPDATA%\io.github.clash-verge-rev.clash-verge-rev`。需要包含 `proxies`、`proxy-groups` 和 `rules` 的订阅、可用的订阅脚本入口，以及支持内联规则集、子规则和 `rematch` 的 Mihomo。仅使用远程代理提供器的配置未验证。
- 按可执行文件名匹配应用，同名进程可能受到影响。未被 Clash 接管的流量无法分流。未识别进程、仅有 IP 或复用旧连接时，域名规则可能无法立即生效。
- MyVPN 绑定首次启用的订阅。遇到已有自定义脚本、外部修改或订阅变化时会停止覆盖。切回原订阅后再操作。不要同时运行多个版本管理同一份配置。
- 用户偏好和备份保存在 `%LOCALAPPDATA%\MyVPN`。当前订阅的脚本会包含域名和节点选择。请勿公开实际配置、订阅地址、日志或备份。
- 卸载前，在原订阅下选择「设置 → 恢复原配置」，确认后关闭自启，再完全退出。恢复会撤下 MyVPN 的规则，保留本地偏好。

## 测试与许可

[隔离测试指南](tests/README.md) 说明如何用本地测试内核验证分流、回滚和恢复。测试样例只使用虚拟节点和回环地址。

项目采用 [MIT 许可证](LICENSE)。YamlDotNet 的许可信息见 [第三方声明](THIRD-PARTY-NOTICES.txt)。
