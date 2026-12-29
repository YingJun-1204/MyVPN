namespace MyVPN;
public static class Sandbox
{
    public static async Task Run(TextWriter w)
    {
        void Test(string name, bool ok)
        {
            w.WriteLine(name + " " + (ok ? "OK" : "FAILED"));
            if (!ok)
                throw new Exception(name);
        }
        var home = Environment.GetEnvironmentVariable("MYVPN_TEST_DIR")!;
        if (!File.Exists(Path.Combine(home, "myvpn.sandbox")))
            throw new Exception("缺少测试配置");
        Disk.Home = home;
        Disk.Data = Path.Combine(home, "data");
        var raw = File.ReadAllText(Disk.Config);
        using var e = new Engine("myvpn-test-260129");
        Test("URL", Domain.Parse("https://Lib.example.edu.cn/abc?x", true).Host == "lib.example.edu.cn");
        Test("scope", new Domain("demo.test").Matches("a.demo.test") && !new Domain("demo.test").Matches("mydemo.test") && !new Domain("demo.test", false).Matches("a.demo.test"));
        var oldList = new List<Domain> { new("static.test") };
        bool Drop(string process, string host) => Engine.IsAffected(JsonSerializer.SerializeToElement(new
        {
            metadata = new
            {
                process,
                host
            },
            chains = new[] { "DIRECT" }
        }), oldList, new());
        Test("protect app and unrelated sites", !Drop("codex.exe", "static.test") && !Drop("chrome.exe", "other.test") && Drop("msedge.exe", "sub.static.test"));
        if (e.P.Enabled)
            await e.Activate(false);
        e.P.Domains.Clear();
        e.P.Apps = Routing.Defaults("Q", "example.js").Apps;
        Test("portable defaults", e.P.Desired(AppInfo.All.Single(a => a.Key == "Codex")) == e.P.Main &&
            Routing.Defaults("Q", "example.js", "Proxy").Main == "Proxy");
        await e.Activate(true);
        Test("enable", e.P.Enabled && await e.Count() == 0);
        var edge = AppInfo.All.Single(a => a.Key == "Edge");
        var chrome = AppInfo.All.Single(a => a.Key == "Chrome");
        var direct = e.P.Copy();
        Test("browser defaults", direct.Desired(edge) == "DIRECT" && direct.Desired(chrome) == direct.Main);
        var sample = JsonSerializer.SerializeToElement(new
        {
            metadata = new
            {
                process = "msedge.exe",
                host = "static.test"
            },
            chains = new[] { "DIRECT" }
        });
        Test("preserve direct browser on list change", !Engine.IsAffected(sample, oldList, new(), direct));
        var smart = direct.Copy();
        smart.Apps["Edge"] = new("智能分流");
        var directYaml = Routing.Compose(raw, direct, true);
        var smartYaml = Routing.Compose(directYaml, smart, true);
        bool EdgeFirst(string text) => text.Contains("PROCESS-NAME,msedge.exe,MyVPN-Edge") && !text.Contains("PROCESS-NAME,msedge.exe),(RULE-SET");
        Test("recompose both modes", EdgeFirst(directYaml) && !EdgeFirst(smartYaml) && EdgeFirst(Routing.Compose(smartYaml, direct, true)) && !Routing.Compose(directYaml, smart, false).Contains("MyVPN-"));
        async Task<bool> IsDirect() => (await e.Api.Call("/rules")).GetProperty("rules").EnumerateArray().Any(x => x.Str("type") == "ProcessName" && x.Str("payload") == "msedge.exe" && x.Str("proxy") == edge.Group);
        Test("live Edge process rule", await IsDirect());
        foreach (var a in AppInfo.All)
        {
            var choice = e.P.Apps[a.Key];
            await e.Switch(a, new(a.Web ? "智能分流" : "代理", "B"));
            if (a == edge)
                Test("remove direct rule in smart mode", !await IsDirect());
            Test(a.Key + " override", (await e.Api.Nodes()).Now(a.Group) == "B");
            if (!a.Web)
            {
                await e.Switch(a, new("跟随 Clash"));
                Test(a.Key + " follow", (await e.Api.Nodes()).Now(a.Group) == "PASS");
            }
            await e.Switch(a, choice);
            Test(a.Key + " default", (await e.Api.Nodes()).Now(a.Group) == e.P.Desired(a));
        }
        Test("restore direct rule", await IsDirect());
        await e.UpdateSites(new() { new("example.com"), new("test.org", false) });
        Test("add", await e.Count() == 2);
        await e.UpdateSites(new() { new("example.com", false) });
        Test("edit", await e.Count() == 1);
        await e.UpdateSites(new());
        Test("clear", await e.Count() == 0);
        if (Environment.GetEnvironmentVariable("MYVPN_BROWSER_TEST") == "1")
        {
            await e.Switch(edge, new("智能分流"));
            await e.UpdateSites(new() { new("static.test") });
            w.WriteLine("READY");
            string[] affected = Array.Empty<string>();
            for (int i = 0; i < 100; i++)
            {
                var connections = await e.Api.Connections();
                affected = connections.Where(x => Engine.IsAffected(x, e.P.Domains, new())).Select(x => x.GetProperty("metadata").Str("process").ToLowerInvariant()).Distinct().ToArray();
                if (affected.Contains("chrome.exe") && affected.Contains("msedge.exe"))
                    break;
                await Task.Delay(150);
            }
            Test("held browsers", affected.Contains("chrome.exe") && affected.Contains("msedge.exe"));
            int closed = await e.UpdateSites(new());
            Test("selective disconnect " + closed, closed >= 2);
        }
        await e.Switch(AppInfo.All.Single(a => a.Key == "Codex"), new("代理", "TestNode"));
        var removed = raw.Replace("\r\n", "\n").Replace("- name: TestNode\n  type: direct\n", "");
        await e.Api.Apply(Routing.Compose(removed, e.P, true));
        Test("missing node", (await e.Api.Nodes()).Now("MyVPN-Codex") == "REJECT");
        await e.Activate(true);
        var before = File.ReadAllText(e.Script);
        var invalid = e.P.Copy();
        invalid.Domains.Add(new("invalid,extra-field"));
        bool failed = false;
        try
        {
            await e.Activate(true, invalid);
        }
        catch { failed = true; }
        Test("reject invalid config", failed && before == File.ReadAllText(e.Script) && await e.Count() == 0);
        failed = false;
        using (var readLock = File.Open(Disk.State, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try
            {
                await e.UpdateSites(new() { new("rollback.test") });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
        }
        Test("rollback on save failure", failed && before == File.ReadAllText(e.Script) && await e.Count() == 0 && e.P.Domains.Count == 0);
        await e.Activate(false);
        Test("restore", !(await e.Api.Nodes()).TryGetProperty("MyVPN-Chrome", out _) && !File.Exists(e.Script));
    }
}
