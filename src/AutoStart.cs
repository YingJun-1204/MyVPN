using Microsoft.Win32;
namespace MyVPN;

internal static class AutoStart
{
    const string PathKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "MyVPN";
    static string Command => "\"" + Environment.ProcessPath + "\" --tray";
    public static bool Enabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(PathKey);
                return string.Equals(key?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }
    public static void Set(bool enable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(PathKey);
        if (key.GetValue(Name) is string existing && !string.Equals(existing, Command, StringComparison.OrdinalIgnoreCase))
            throw new IOException("已有其他路径的 MyVPN 自启项，请先核对 Windows 启动设置。");
        if (enable)
            key.SetValue(Name, Command, RegistryValueKind.String);
        else
            key.DeleteValue(Name, false);
        if (Enabled != enable)
            throw new IOException("登录自启未同步，请检查 Windows 设置。");
    }
}
