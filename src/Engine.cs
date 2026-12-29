using System.Diagnostics;
using YamlDotNet.RepresentationModel;
namespace MyVPN;
public class Engine : IDisposable
{
    public Core Api;
    public Preferences P;
    public string[] Nodes;
    public string Script => Path.Combine(Disk.Home, "profiles", P.Script);
    public string Backup => Path.Combine(Disk.Data, "backup", P.Script + ".original");
    static string Kernel
    {
        get
        {
            var path = Environment.GetEnvironmentVariable("MYVPN_MIHOMO");
            if (string.IsNullOrWhiteSpace(path))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                    "Clash Verge", "verge-mihomo.exe");
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
                throw new IOException("请将 MYVPN_MIHOMO 设置为本机 verge-mihomo.exe 的完整路径后重启 MyVPN。");
            return path;
        }
    }
    public string Notice = "";
    public Engine(string? pipe = null)
    {
        Api = new Core(pipe);
        var profile = Disk.Profile;
        var file = Routing.Map(File.ReadAllText(Path.Combine(Disk.Home, "profiles.yaml")));
        var item = ((YamlSequenceNode)file["items"]).Children.First(x => x["uid"].ToString() == profile);
        var sid = item["option"]["script"].ToString();
        if (!Regex.IsMatch(sid, @"^[a-zA-Z0-9_-]+$"))
            throw new Exception("缺少订阅扩展入口。");
        Nodes = Routing.Names(Routing.Map(File.ReadAllText(Disk.Config)));
        P = Disk.Load() ?? Routing.Defaults(profile, sid + ".js",
            pipe == null ? Environment.GetEnvironmentVariable("MYVPN_MAIN_GROUP") : null);
        if (P.Script != sid + ".js" || P.Profile != profile)
            throw new Exception("当前订阅已变化。请切回原订阅后再管理，避免同名节点误用。");
    }
    public void Dispose() => Api.Dispose();
    public void Guard()
    {
        if (Disk.Profile != P.Profile)
            throw new Exception("检测到订阅切换，请切回原订阅。");
        if (P.Enabled && (!File.Exists(Script) || (File.ReadAllText(Script).Trim() != Routing.Extension(P).Trim() && File.ReadAllText(Script).Trim() != Routing.Extension(P, true).Trim())))
            throw new Exception("订阅扩展在外部发生变动，已停止写入，避免覆盖。");
    }
    public async Task Validate(string yaml)
    {
        var temp = Path.Combine(Disk.Home, "myvpn-check-" + Guid.NewGuid().ToString("N") + ".yaml");
        try
        {
            Disk.Write(temp, yaml);
            var start = new ProcessStartInfo(Kernel) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-t", "-d", Disk.Home, "-f", temp })
                start.ArgumentList.Add(a);
            using var child = Process.Start(start)!;
            var output = child.StandardOutput.ReadToEndAsync();
            var err = child.StandardError.ReadToEndAsync();
            await child.WaitForExitAsync();
            var info = await output + await err;
            if (child.ExitCode != 0)
            {
                var msg = Regex.Match(info, @"(?i)(?:error|fatal|invalid|unsupported)[^\r\n]{0,180}").Value;
                throw new Exception("内核校验未通过。" + (msg.Contains("MyVPN") ? msg : "请核对当前订阅及内核版本。"));
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    static void Restore(string file, string? old)
    {
        if (old != null)
            Disk.Write(file, old);
        else if (File.Exists(file))
            File.Delete(file);
    }
    public async Task<int> Count()
    {
        var x = (await Api.Call("/providers/rules")).GetProperty("providers");
        if (!x.TryGetProperty(Routing.Provider, out var v))
            return -1;
        return v.GetProperty("ruleCount").GetInt32();
    }
    public async Task SetGroups(Preferences p)
    {
        var nodes = await Api.Nodes();
        foreach (var a in AppInfo.All)
        {
            var g = nodes.GetProperty(a.Group);
            string desired = p.Desired(a);
            if (!g.GetProperty("all").EnumerateArray().Any(x => x.GetString() == desired))
                desired = "REJECT";
            if (g.Str("now") != desired)
                await Api.Select(a.Group, desired);
        }
    }
    static bool Template(string s) => s.Trim() == "" || Regex.IsMatch(Regex.Replace(s, @"(?m)//[^\n]*", ""), @"^\s*function\s+main\s*\(\s*config\s*,\s*profileName\s*\)\s*\{\s*return\s+config\s*;?\s*\}\s*$");
    public async Task Activate(bool on, Preferences? next = null)
    {
        Guard();
        var cfg = await Api.Call("/configs");
        if (cfg.Str("mode").ToLowerInvariant() != "rule" && on)
            throw new Exception("先在 Clash 选择规则模式。");
        var raw = File.ReadAllText(Disk.Config);
        var old = File.Exists(Script) ? File.ReadAllText(Script) : null;
        var config = Routing.Map(raw);
        bool configuredTun = config.Children.TryGetValue("tun", out var section) && section is YamlMappingNode t && t.Children.TryGetValue("enable", out var flag) && bool.TryParse(flag.ToString(), out var active) && active;
        if (cfg.TryGetProperty("tun", out var tun) && tun.GetProperty("enable").GetBoolean() != configuredTun)
            throw new Exception("TUN 状态与订阅配置不一致，请先在 Clash 中同步状态。");
        if (!P.Enabled && !Template(old ?? ""))
            throw new Exception("此订阅已有自定义脚本，已保护原文件，未覆盖。");
        if (!P.Enabled && raw.Contains("MyVPN-Sites") && !File.Exists(Backup))
            throw new Exception("现有配置中已包含 MyVPN 规则，请刷新订阅后重试。");
        if (!P.Enabled)
        {
            Disk.Write(Backup, old ?? "");
            Disk.Write(Backup + ".info", old == null ? "absent" : "present");
        }
        if (!File.Exists(Backup) || !File.Exists(Backup + ".info"))
            throw new Exception("缺少原始扩展备份。");
        var copy = next ?? P.Copy();
        copy.Enabled = on;
        if (on)
        {
            foreach (var d in copy.Domains)
                if (Domain.Parse(d.Host, d.Subs) != d)
                    throw new Exception("名单中含有非标准域名，请检查后再试。");
        }
        var (rollback, yaml) = await Task.Run(() => (Routing.Compose(raw, P, P.Enabled), Routing.Compose(raw, copy, on)));
        var before = await Api.Nodes();
        bool applied = false;
        async Task Reselect()
        {
            var now = await Api.Nodes();
            foreach (var it in before.EnumerateObject())
            {
                if (it.Name.StartsWith(Routing.Prefix) || it.Value.Str("type") != "Selector")
                    continue;
                var chosen = it.Value.Str("now");
                if (chosen != "" && now.TryGetProperty(it.Name, out var v) && v.Str("now") != chosen && v.GetProperty("all").EnumerateArray().Any(z => z.GetString() == chosen))
                    await Api.Select(it.Name, chosen);
            }
        }
        try
        {
            // The system service has a private working directory. Keep the list in the config payload.
            await Validate(yaml);
            if (raw != File.ReadAllText(Disk.Config))
                throw new Exception("Clash 配置刚发生变化，请重试。");
            Guard();
            Restore(Script, on ? Routing.Extension(copy) : File.ReadAllText(Backup + ".info") == "absent" ? null : File.ReadAllText(Backup));
            applied = true;
            await Api.Apply(yaml);
            await Reselect();
            if (on)
            {
                await SetGroups(copy);
                if (await Count() != copy.Domains.Count)
                    throw new Exception("名单核对失败。");
                var actual = await Api.Nodes();
                foreach (var a in AppInfo.All)
                    if (actual.Now(a.Group) != copy.Desired(a) && actual.Now(a.Group) != "REJECT")
                        throw new Exception("出口核对失败。");
            }
            else if ((await Api.Nodes()).TryGetProperty("MyVPN-Chrome", out _))
                throw new Exception("原配置未恢复。");
            Disk.Save(copy);
            P = copy;
        }
        catch
        {
            if (applied)
            {
                try
                {
                    Restore(Script, old);
                    await Api.Apply(rollback);
                    await Reselect();
                    if (P.Enabled)
                        await SetGroups(P);
                }
                catch { throw new Exception("恢复未确认，请在 Clash 重新加载原订阅。"); }
            }
            throw;
        }
    }
    public async Task Switch(AppInfo a, Choice choice)
    {
        Guard();
        if (!P.Enabled)
            throw new Exception("请先启用分流。");
        var next = P.Copy();
        next.Apps[a.Key] = choice;
        if (a.Web && choice.Mode != P.Apps[a.Key].Mode)
        {
            // Full direct takes precedence over all provider rules, not just the main group.
            await Activate(true, next);
            return;
        }
        var dest = next.Desired(a);
        var nodes = await Api.Nodes();
        if (!nodes.TryGetProperty(a.Group, out var g))
            throw new Exception("应用分组未加载，请重新接入。");
        if (!g.GetProperty("all").EnumerateArray().Any(x => x.GetString() == dest))
        {
            if (choice.Node != "" && choice.Node == dest && !Nodes.Contains(choice.Node))
                throw new Exception("指定节点已失效，请重新选择。");
            await Activate(true, next);
            return;
        }
        var old = g.Str("now");
        try
        {
            Disk.Write(Script, Routing.Extension(next));
            await Api.Select(a.Group, dest);
            if ((await Api.Nodes()).Now(a.Group) != dest)
                throw new Exception("出口未同步。");
            Disk.Save(next);
            P = next;
        }
        catch
        {
            Disk.Write(Script, Routing.Extension(P));
            await Api.Select(a.Group, old);
            throw;
        }
    }
    public static bool IsAffected(JsonElement c, List<Domain> old, List<Domain> next, Preferences? current = null)
    {
        var meta = c.GetProperty("metadata");
        var app = AppInfo.Find(meta.Str("process"));
        if (app?.Web != true || current?.Apps[app.Key].Mode == "直连")
            return false;
        var h = meta.Str("host").TrimEnd('.');
        if (h == "" || System.Net.IPAddress.TryParse(h, out _))
            return false;
        bool was = old.Any(d => d.Matches(h)), will = next.Any(d => d.Matches(h));
        if (was == will)
            return false;
        if (will && c.GetProperty("chains").EnumerateArray().Any(x => x.GetString() == "DIRECT"))
            return false;
        return true;
    }
    public async Task<int> UpdateSites(List<Domain> list)
    {
        Guard();
        if (!P.Enabled)
            throw new Exception("请先启用分流。");
        var next = P.Copy();
        next.Domains = list;
        var previous = P.Domains;
        var ids = (await Api.Connections()).Where(x => IsAffected(x, previous, list, P)).Select(x => x.Str("id")).ToArray();
        await Activate(true, next);
        int n = 0;
        foreach (var id in ids)
            try
            {
                await Api.Call("/connections/" + Uri.EscapeDataString(id), "DELETE");
                n++;
            }
            catch { Notice = "部分连接已消失或需要手动刷新。"; }
        return n;
    }
}
