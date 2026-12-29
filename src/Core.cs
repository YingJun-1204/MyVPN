global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.IO;
global using System.Text;
global using System.Text.Json;
global using System.Threading.Tasks;
global using System.Text.RegularExpressions;
using System.IO.Pipes;
using System.Net.Http;
using System.Globalization;
using System.Net;
using System.Threading;

namespace MyVPN;
public record Domain(string Host, bool Subs = true)
{
    public static Domain Parse(string input, bool subs)
    {
        var s = input.Trim().TrimEnd('.');
        if (!s.Contains("://"))
            s = "https://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.UserInfo != "" || u.HostNameType != UriHostNameType.Dns)
            throw new Exception("请填写有效域名或网址，例如 lib.example.edu.cn");
        var h = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(u.Host.TrimEnd('.')).ToLowerInvariant();
        if (h.Length > 253 || !h.Contains('.') || h.Split('.').Any(x => x.Length == 0 || x.Length > 63) || Regex.IsMatch(h, @"^(com|org|gov|edu|net|ac|co)\.(cn|hk|tw|uk|jp|au)$"))
            throw new Exception("请填写完整网站域名，不要只填公共后缀。");
        return new(h, subs);
    }
    public bool Matches(string host) => host.Equals(Host, StringComparison.OrdinalIgnoreCase) || (Subs && host.EndsWith("." + Host, StringComparison.OrdinalIgnoreCase));
}
public record Choice(string Mode, string Node = "");
public record AppInfo(string Key, string Name, string[] Exes, bool Web = false)
{
    public string Group => "MyVPN-" + Key;
    public static readonly AppInfo[] All ={
 new("Chrome","Chrome",new[]{"chrome.exe"},true), new("Edge","Edge",new[]{"msedge.exe"},true),
 new("Codex","Codex",new[]{"codex.exe","ChatGPT.exe"}),new("AGY","Antigravity",new[]{"Antigravity IDE.exe","Antigravity.exe","agy.exe","language_server_windows_x64.exe","language_server.exe"}),
 new("QQ","QQ",new[]{"QQ.exe","QQApp.exe","QQExternal.exe"}),new("Weixin","微信",new[]{"Weixin.exe","WeChat.exe","WeChatAppEx.exe","WeixinAppEx.exe","WeChatBrowser.exe"})};
    public static AppInfo? Find(string exe) => All.FirstOrDefault(a => a.Exes.Contains(exe, StringComparer.OrdinalIgnoreCase) || a.Key == "AGY" && exe.StartsWith("agy.exe.old.", StringComparison.OrdinalIgnoreCase));
}
public class Preferences
{
    public string Profile { get; set; } = "";
    public string Main { get; set; } = "🔰 选择节点";
    public string Script { get; set; } = "";
    public bool Enabled
    {
        get; set;
    }
    public List<Domain> Domains { get; set; } = new();
    public Dictionary<string, Choice> Apps { get; set; } = new();
    public string Desired(AppInfo a)
    {
        var c = Apps[a.Key];
        return c.Mode switch
        {
            "直连" => "DIRECT",
            "跟随 Clash" => "PASS",
            _ => c.Node == "" ? Main : c.Node
        };
    }
    public Preferences Copy() => JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(this))!;
}
public static class Disk
{
    public static string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "io.github.clash-verge-rev.clash-verge-rev");
    public static string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyVPN");
    public static string Config => Path.Combine(Home, "clash-verge.yaml");
    public static string State => Path.Combine(Data, "settings.json");

    public static void Write(string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            File.Move(tmp, file, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    public static void Save(Preferences p) => Write(State, JsonSerializer.Serialize(p, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    public static Preferences? Load() => File.Exists(State) ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(State)) : null;
    public static string Field(string s, string name) => Regex.Match(s, "(?m)^" + Regex.Escape(name) + @":[ \t]*(.*)$").Groups[1].Value.Trim().Trim('"', '\'');
    public static string Profile => Field(File.ReadAllText(Path.Combine(Home, "profiles.yaml")), "current");
}
public class Core : IDisposable
{
    readonly HttpClient client;
    public Core(string? testPipe = null)
    {
        string raw = File.ReadAllText(Disk.Config);
        string pipe = Disk.Field(raw, "external-controller-pipe").Replace(@"\\.\pipe\", "");
        if (testPipe == null && !Regex.IsMatch(pipe, "^verge-mihomo-[a-zA-Z0-9-]+$"))
            throw new Exception("无法识别 Clash Verge 控制管道");
        string[] candidates = testPipe != null ? new[] { testPipe } : new[] { pipe.Replace("sidecar-release-", "production-"), pipe };
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectCallback = async (_, ct) =>
            {
                foreach (var n in candidates)
                {
                    var s = new NamedPipeClientStream(".", n, PipeDirection.InOut, PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
                    try
                    {
                        await s.ConnectAsync(1400, ct);
                        return s;
                    }
                    catch { s.Dispose(); ct.ThrowIfCancellationRequested(); }
                }
                throw new IOException("请先启动 Clash Verge。");
            }
        };
        client = new(handler)
        {
            BaseAddress = new Uri("http://localhost"),
            Timeout = TimeSpan.FromSeconds(15)
        };
        if (testPipe == null)
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + Disk.Field(raw, "secret"));
    }
    public async Task<JsonElement> Call(string path, string method = "GET", object? body = null)
    {
        using var req = new HttpRequestMessage(new HttpMethod(method), path);
        if (body != null)
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await client.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            throw new Exception($"Clash 操作失败 {method} {path.Split('?')[0]} · {(int)res.StatusCode}");
        var json = await res.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(json) ? default : JsonSerializer.Deserialize<JsonElement>(json);
    }
    public async Task<JsonElement> Nodes() => (await Call("/proxies")).GetProperty("proxies");
    public async Task<JsonElement[]> Connections()
    {
        var a = (await Call("/connections")).GetProperty("connections");
        return a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToArray() : Array.Empty<JsonElement>();
    }
    public Task Select(string group, string name) => Call("/proxies/" + Uri.EscapeDataString(group), "PUT", new { name });
    public Task Apply(string yaml) => Call("/configs?force=false", "PUT", new { payload = yaml });
    public async Task<bool> Probe(string name)
    {
        try
        {
            return (await Call("/proxies/" + Uri.EscapeDataString(name) + "/delay?timeout=7500&url=https%3A%2F%2Fwww.gstatic.com%2Fgenerate_204")).GetProperty("delay").GetInt32() > 0;
        }
        catch { return false; }
    }
    public void Dispose() => client.Dispose();
}
static class ReadJson
{
    public static string Str(this JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? v.ToString() : "";
    public static string Now(this JsonElement e, string key) => e.TryGetProperty(key, out var v) ? v.Str("now") : "";
}
