# 隔离回归测试

在 Windows x64 的仓库根目录打开 PowerShell。需要 .NET 6 SDK 和本机可信的 Mihomo 内核。示例路径请按实际安装位置修改。

```powershell
dotnet build .\src\MyVPN.csproj -c Release
.\tests\run.ps1 -Kernel 'C:\Program Files\Clash Verge\verge-mihomo.exe'
```

如果已设置 `MYVPN_MIHOMO`，可省略 `-Kernel`。

脚本在临时目录中单独创建配置，关闭 TUN，监听 `127.0.0.1:27671`，并使用专用命名管道。请勿并行运行多份测试。端口已占用时脚本会停止。

样例节点 `TestNode` 使用 direct，`B` 使用 reject。测试覆盖域名解析、两种浏览器模式、六个应用的节点切换、固定节点缺失、配置写入失败回滚和恢复。它不启动真实浏览器，也不使用个人订阅。

正常时各项检查输出 OK，最后一项为 `restore OK`。脚本退出时停止本次启动的内核，打印保留测试日志的临时目录。
