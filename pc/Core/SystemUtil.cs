using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;

namespace HangHid;

/// <summary>Indulás Windows-szal (HKCU\...\Run).</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "HangHid";

    public static bool IsEnabled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    public static void Set(bool enabled)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
                key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --minimized");
            else
                key.DeleteValue(ValueName, false);
        }
        catch (Exception ex)
        {
            Log.Write($"Az automatikus indítás beállítása nem sikerült: {ex.Message}");
        }
    }
}

internal static class NetInfo
{
    /// <summary>A gép IPv4 címei; az alapértelmezett átjáróval rendelkező (valódi) hálózatok elöl.</summary>
    public static List<string> LocalIPv4Addresses()
    {
        var withGateway = new List<string>();
        var others = new List<string>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            var props = ni.GetIPProperties();
            bool hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any));
            foreach (var addr in props.UnicastAddresses)
            {
                if (addr.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                (hasGateway ? withGateway : others).Add(addr.Address.ToString());
            }
        }
        return withGateway.Concat(others).Distinct().ToList();
    }
}

internal static class Shell
{
    public static void Open(string target, string? args = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { Arguments = args ?? "", UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Write($"Nem sikerült megnyitni: {target} ({ex.Message})");
        }
    }
}
