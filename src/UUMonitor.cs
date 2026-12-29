using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Controls;
namespace MyVPN;

public partial class MainWindow
{
    static readonly HashSet<string> UUProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "GameViewerServer.exe", "GameViewerService.exe", "GameViewerHealthd.exe",
        "GameViewer.exe", "GameViewerLauncher.exe", "uuyc-cli.exe", "uuyc-mux.exe"
    };
    readonly Dictionary<string, long> previousUpload = new();
    long previousTick;
    readonly Queue<(DateTime when, int other, int udp, double up)> history = new();
    string routeLine = "正在读取 Clash 连接…", throughput = "等待采样", processLine = "—";
    string gatewayResult = "在卡顿期间测试本机到网关的往返时间，约需 30 秒。";
    bool measuring;
    TextBlock? routeText, flowText, exeText, historyText, gatewayText;
    Button? probeButton;

    void ObserveUU(JsonElement[] list)
    {
        var now = DateTime.Now;
        var tick = Environment.TickCount64;
        var elapsed = tick - previousTick;
        var sessions = list.Where(c => UUProcesses.Contains(c.GetProperty("metadata").Str("process"))).ToArray();
        int udp = 0, direct = 0;
        long sent = 0;
        var next = new Dictionary<string, long>();
        var names = new HashSet<string>();
        foreach (var c in sessions)
        {
            var meta = c.GetProperty("metadata");
            names.Add(meta.Str("process"));
            if (meta.Str("network").Equals("udp", StringComparison.OrdinalIgnoreCase))
                udp++;
            if (c.GetProperty("chains").EnumerateArray().FirstOrDefault().ToString() == "DIRECT")
                direct++;
            var id = c.Str("id");
            if (long.TryParse(c.Str("upload"), out var bytes))
            {
                if (previousUpload.TryGetValue(id, out var old))
                    sent += Math.Max(0, bytes - old);
                next[id] = bytes;
            }
        }
        var rate = elapsed > 0 && elapsed <= 20000 && previousTick > 0 ? 0.008 * sent / elapsed : -1;
        previousUpload.Clear();
        foreach (var kv in next)
            previousUpload[kv.Key] = kv.Value;
        previousTick = tick;
        history.Enqueue((now, sessions.Length - direct, udp, rate));
        while (history.Count > 300 || history.Peek().when < now.AddMinutes(-30))
            history.Dequeue();
        routeLine = sessions.Length == 0 ? "未发现 UU 连接" : $"{direct} / {sessions.Length} 条直连" +
            (direct == sessions.Length ? "     ·     全部经 DIRECT 出站" : "     ·     存在非直连或未知出口");
        throughput = $"TCP   {sessions.Length - udp}     ·     UDP   {udp}     ·     估算上行  " + (rate < 0 ? "采样中" : $"{rate:0.00} Mbps");
        processLine = names.Count == 0 ? "暂无" : string.Join("、", names);
        RenderUU();
    }
    void RenderUU()
    {
        if (page != "UU 远程" || routeText == null)
            return;
        routeText.Text = routeLine;
        routeText.Foreground = B(history.LastOrDefault().other > 0 ? Red : Ink);
        flowText!.Text = throughput;
        exeText!.Text = processLine;
        exeText.ToolTip = processLine;
        var peak = history.Select(x => x.up).DefaultIfEmpty(-1).Max();
        var last = history.LastOrDefault(x => x.other != 0);
        historyText!.Text = (last.other == 0 ? "未发现非直连出口" : $"上次异常出口 {last.when:HH:mm:ss}") +
            (peak < 0 ? "" : $"     ·     上行峰值 {peak:0.00} Mbps") + $"     ·     {history.Count} 次采样";
        gatewayText!.Text = gatewayResult;
        probeButton!.IsEnabled = !measuring;
    }
    void UUPage()
    {
        Header("UU 远程", "沿用 Clash 的原有规则。此页只观察连接，不修改 UU、Clash 或网卡设置。");
        var panel = new StackPanel();
        TextBlock Detail(string title)
        {
            if (panel.Children.Count > 0)
                panel.Children.Add(Sep());
            var line = Txt("", 13, Ink);
            panel.Children.Add(Line(55, (Txt(title, 13, Grey), 143), (line, -1)));
            return line;
        }
        routeText = Detail("当前出口");
        flowText = Detail("连接与上行");
        exeText = Detail("识别到的进程");
        historyText = Detail("近 30 分钟");
        Body.Children.Add(Card(panel));
        var test = new StackPanel();
        probeButton = Btn("测本地网络", MeasureGateway, true);
        test.Children.Add(Line(56, (Txt("网关延迟", 14, Ink, true), -1), (probeButton, 126)));
        gatewayText = Txt("", 13, Grey);
        test.Children.Add(Line(44, (gatewayText, -1)));
        Body.Children.Add(Card(test));
        var tips = new StackPanel();
        foreach (var tip in new[]{
            "DIRECT 表示不经过 Clash 代理节点。UU 是否点对点连接，仍需查看远控会话。",
            "如果卡顿时网关延迟也升高，优先检查工位网络。网关正常时，再对照 UU 的丢包、码率和帧延迟。",
            "每 6 秒采样一次，仅在内存中保留统计。未经过 Clash 或未识别进程的流量无法显示。"})
            tips.Children.Add(Line(29, (Txt(tip, 12, Grey), -1)));
        Body.Children.Add(Card(tips, 8));
        RenderUU();
    }
    static IPAddress? Gateway()
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
            (n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || n.NetworkInterfaceType == NetworkInterfaceType.Ethernet) &&
            n.GetPhysicalAddress().GetAddressBytes().Length == 6)
            .SelectMany(n => n.GetIPProperties().GatewayAddresses.Select(x => x.Address))
            .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork && !ip.Equals(IPAddress.Any)).Distinct().ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }
    async void MeasureGateway()
    {
        if (measuring)
            return;
        measuring = true;
        try
        {
            var addr = await Task.Run(Gateway);
            if (addr == null)
            {
                gatewayResult = "没有唯一可用的本地网关，请核对网络连接。";
                return;
            }
            var ms = new List<long>();
            using var ping = new Ping();
            for (int i = 0; i < 60 && !quitting; i++)
            {
                gatewayResult = $"正在测量  {i + 1} / 60     ·     已响应 {ms.Count} 次";
                RenderUU();
                var wait = Task.Delay(500);
                var reply = await ping.SendPingAsync(addr, 490);
                if (reply.Status == IPStatus.Success)
                    ms.Add(reply.RoundtripTime);
                await wait;
            }
            if (!addr.Equals(await Task.Run(Gateway)))
            {
                gatewayResult = "测试期间网络发生变化，请重新测量。";
                return;
            }
            ms.Sort();
            gatewayResult = ms.Count == 0 ? "网关未应答，可能限制了 ICMP，不能据此判断断网。" :
                $"{DateTime.Now:HH:mm:ss}     ·     中位数 {ms[ms.Count / 2]} ms     ·     P95 {ms[(int)Math.Ceiling(ms.Count * 0.95) - 1]} ms     ·     最高 {ms[^1]} ms     ·     未应答 {60 - ms.Count} / 60";
        }
        catch { gatewayResult = "无法探测网关，请检查本地网络。"; }
        finally { measuring = false; RenderUU(); }
    }
}
