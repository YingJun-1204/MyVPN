using YamlDotNet.RepresentationModel;
using System.Reflection;
namespace MyVPN;
public static class Routing
{
    public const string Provider = "MyVPN-Sites", Web = "MyVPN-Web", Relay = "MyVPN-Route", Prefix = "MyVPN-";
    public const string Owner = "// MyVPN managed extension v1";
    public static YamlMappingNode Map(string s)
    {
        var ys = new YamlStream();
        ys.Load(new StringReader(s));
        return (YamlMappingNode)ys.Documents[0].RootNode;
    }
    public static string Dump(YamlMappingNode m)
    {
        using var w = new StringWriter();
        new YamlStream(new YamlDocument(m)).Save(w, false);
        return w.ToString();
    }
    public static string[] Names(YamlMappingNode m) => ((YamlSequenceNode)m["proxies"]).Children.Cast<YamlMappingNode>().Select(x => x["name"].ToString()).Where(x => !x.StartsWith(Prefix)).ToArray();
    public static Preferences Defaults(string profile, string script, string? mainGroup = null)
    {
        var p = new Preferences { Profile = profile, Script = script };
        if (!string.IsNullOrWhiteSpace(mainGroup))
            p.Main = mainGroup;
        foreach (var a in AppInfo.All)
            p.Apps[a.Key] = a.Key is "Edge" or "QQ" or "Weixin" ? new("直连") : a.Web ? new("智能分流") : new("代理");
        return p;
    }
    public static object Plan(Preferences p)
    {
        var top = new List<string>();
        var web = new List<string>();
        foreach (var a in AppInfo.All)
        {
            foreach (string exe in a.Exes)
            {
                if (a.Web && p.Apps[a.Key].Mode != "直连")
                {
                    top.Add($"AND,((PROCESS-NAME,{exe}),(RULE-SET,{Provider})),DIRECT");
                    web.Add($"PROCESS-NAME,{exe},{a.Group}");
                }
                else
                    top.Add($"PROCESS-NAME,{exe},{a.Group}");
            }
            if (a.Key == "AGY")
                top.Add("PROCESS-NAME-REGEX,(?i)^agy[.]exe[.]old[.].+$,MyVPN-AGY");
        }
        web.Add("MATCH," + p.Main);
        var groups = AppInfo.All.Select(a => new { name = a.Group, want = p.Desired(a), @base = a.Web && p.Apps[a.Key].Mode == "直连" ? new[] { "DIRECT" } : a.Web ? new[] { p.Main, "REJECT" } : new[] { p.Main, "REJECT", "DIRECT", "PASS" } }).ToArray();
        return new
        {
            main = p.Main,
            top,
            groups,
            providers = new Dictionary<string, object> { { Provider, new { type = "inline", behavior = "classical", format = "yaml", payload = p.Domains.Select(d => (d.Subs ? "DOMAIN-SUFFIX," : "DOMAIN,") + d.Host).ToArray() } } },
            sub = new Dictionary<string, List<string>> { { Web, web } },
            relay = new Dictionary<string, string> { { "name", Relay }, { "type", "rematch" }, { "target-sub-rule", Web } }
        };
    }
    public static string Extension(Preferences p, bool legacy = false)
    {
        using var s = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("MyVPN.extend.js")!);
        var data = JsonSerializer.Serialize(Plan(p));
        if (legacy && p.Domains.Count == 0)
            data = data.Replace("\"type\":\"inline\",\"behavior\":\"classical\",\"format\":\"yaml\",\"payload\":[]", "\"type\":\"file\",\"behavior\":\"classical\",\"format\":\"yaml\",\"path\":\"./myvpn-sites.yaml\"");
        return s.ReadToEnd().Replace("__PLAN__", data);
    }

    static void Unpatch(YamlMappingNode m, Preferences p)
    {
        var proxies = (YamlSequenceNode)m["proxies"];
        var groups = (YamlSequenceNode)m["proxy-groups"];
        if (!m.Children.TryGetValue("rule-providers", out var prov) || !((YamlMappingNode)prov).Children.ContainsKey(Provider))
            return;
        foreach (var seq in new[] { groups, proxies })
            foreach (YamlNode n in seq.Children.Where(n => n["name"].ToString().StartsWith(Prefix)).ToArray())
                seq.Children.Remove(n);
        foreach (var (field, key) in new[] { ("rule-providers", Provider), ("sub-rules", Web) })
        {
            var map = (YamlMappingNode)m[field];
            map.Children.Remove(key);
            if (map.Children.Count == 0)
                m.Children.Remove(field);
        }
        var top = JsonSerializer.SerializeToElement(Plan(p)).GetProperty("top").EnumerateArray().Select(x => x.GetString()).ToHashSet();
        // The on-disk YAML can still contain the previous browser mode after a live change.
        foreach (var browser in AppInfo.All.Where(a => a.Web))
            foreach (var exe in browser.Exes)
            {
                top.Add($"PROCESS-NAME,{exe},{browser.Group}");
                top.Add($"AND,((PROCESS-NAME,{exe}),(RULE-SET,{Provider})),DIRECT");
            }
        var rules = (YamlSequenceNode)m["rules"];
        foreach (YamlScalarNode n in rules.Children.ToArray())
        {
            if (top.Contains(n.Value))
                rules.Children.Remove(n);
            else if (n.Value!.Contains("," + Relay))
                n.Value = n.Value.Replace("," + Relay, "," + p.Main);
        }
    }
    public static string Compose(string raw, Preferences p, bool install)
    {
        var m = Map(raw);
        Unpatch(m, p);
        if (!install)
            return Dump(m);
        var groups = (YamlSequenceNode)m["proxy-groups"];
        if (!groups.Any(g => g["name"].ToString() == p.Main))
            throw new Exception($"未找到主代理组「{p.Main}」。首次接入请设置 MYVPN_MAIN_GROUP 后重新打开。");
        var nodes = Names(m);
        if (groups.Any(g => g["name"].ToString().StartsWith(Prefix)))
            throw new Exception("代理组名称冲突");
        var plan = JsonSerializer.SerializeToElement(Plan(p));
        foreach (var g in plan.GetProperty("groups").EnumerateArray())
        {
            var wanted = g.Str("want");
            var choices = g.GetProperty("base").EnumerateArray().Select(x => x.GetString()!).Concat(nodes).Distinct().ToArray();
            var order = choices.Contains(wanted) ? new[] { wanted }.Concat(choices).Distinct().ToArray() : new[] { "REJECT" };
            groups.Add(Map(JsonSerializer.Serialize(new
            {
                name = g.Str("name"),
                type = "select",
                proxies = order,
                hidden = true
            })));
        }
     ((YamlSequenceNode)m["proxies"]).Add(Map(plan.GetProperty("relay").GetRawText()));
        foreach (var (key, part) in new[] { ("rule-providers", "providers"), ("sub-rules", "sub") })
        {
            if (!m.Children.ContainsKey(key))
                m.Add(key, new YamlMappingNode());
            foreach (var kv in Map(plan.GetProperty(part).GetRawText()).Children)
                ((YamlMappingNode)m[key]).Add(kv.Key, kv.Value);
        }
        var rules = (YamlSequenceNode)m["rules"];
        int count = 0;
        foreach (YamlScalarNode n in rules.Children)
        {
            var s = n.Value!;
            if (s.EndsWith("," + p.Main) || s.EndsWith("," + p.Main + ",no-resolve"))
            {
                n.Value = s.Replace("," + p.Main, "," + Relay);
                count++;
            }
        }
        if (count == 0)
            throw new Exception("没有找到普通代理规则。");
        foreach (var x in plan.GetProperty("top").EnumerateArray().Reverse())
            rules.Children.Insert(0, new YamlScalarNode(x.GetString()));
        return Dump(m);
    }
}
