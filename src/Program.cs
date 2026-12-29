using System.Diagnostics;
namespace MyVPN;
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] is "--status" or "--check" or "--sandbox")
        {
            using var w = new StreamWriter(args[1], false, new UTF8Encoding(false)) { AutoFlush = true };
            try
            {
                Run(args[0], w).GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception ex) { w.WriteLine(ex.ToString().Substring(0, Math.Min(1500, ex.ToString().Length))); return 1; }
        }
        bool toTray = args.Length == 1 && args[0] == "--tray";
        using var instance = new System.Threading.Mutex(true, @"Local\MyVPN-Desktop-1", out bool owner);
        using var show = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, @"Local\MyVPN-Reopen-1");
        if (!owner)
        {
            if (!toTray)
                show.Set();
            return 0;
        }
        var app = new System.Windows.Application();
        var win = new MainWindow();
        var registration = System.Threading.ThreadPool.RegisterWaitForSingleObject(show, (_, _) => win.Dispatcher.BeginInvoke(new Action(() => { win.Show(); win.WindowState = System.Windows.WindowState.Normal; win.Activate(); })), null, -1, false);
        app.MainWindow = win;
        if (!toTray)
            win.Show();
        app.Dispatcher.BeginInvoke(new Action(win.StartMonitoring));
        var result = app.Run();
        registration.Unregister(null);
        return result;
    }
    static async Task Run(string action, TextWriter w)
    {
        if (action == "--sandbox")
        {
            await Sandbox.Run(w);
            return;
        }
        using var engine = new Engine();
        engine.Guard();
        var api = engine.Api;
        var nodes = await api.Nodes();
        w.WriteLine($"profile active, nodes={engine.Nodes.Length}, main={nodes.Now(engine.P.Main)}, enabled={engine.P.Enabled}, domains={engine.P.Domains.Count}");
        if (action == "--check")
        {
            var raw = File.ReadAllText(Disk.Config);
            var full = Routing.Compose(raw, engine.P, true);

            await engine.Validate(full);
            w.WriteLine("runtime YAML validated");
            var restored = Routing.Compose(full, engine.P, false);
            await engine.Validate(restored);
            w.WriteLine("rollback YAML validated");

        }

        if (engine.P.Enabled)
        {
            nodes = await api.Nodes();
            foreach (var a in AppInfo.All)
                w.WriteLine(a.Key + " " + nodes.Now(a.Group));
            w.WriteLine("rules=" + await engine.Count());
        }
    }
}
