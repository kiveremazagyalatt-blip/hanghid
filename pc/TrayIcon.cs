using Forms = System.Windows.Forms;

namespace HangHid;

/// <summary>Tálcaikon (WinForms NotifyIcon) menüvel: megnyitás, némítás, kilépés.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon icon;
    private readonly Forms.ToolStripMenuItem muteItem;
    private readonly AudioEngine engine;

    public TrayIcon(AudioEngine engine, Action show, Action exit)
    {
        this.engine = engine;

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Megnyitás", null, (_, _) => show());
        muteItem = new Forms.ToolStripMenuItem("Mikrofon némítása", null, (_, _) => engine.ToggleMute());
        menu.Items.Add(muteItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Kilépés", null, (_, _) => exit());
        menu.Opening += (_, _) => muteItem.Checked = engine.Settings.MicMuted;

        icon = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "HangHíd",
            ContextMenuStrip = menu,
            Visible = true,
        };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) show();
        };
    }

    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            if (Environment.ProcessPath is { } exe)
            {
                var extracted = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                if (extracted != null) return extracted;
            }
        }
        catch { /* alapértelmezett ikon */ }
        return System.Drawing.SystemIcons.Application;
    }

    public void SetToolTip(string text)
    {
        // A NotifyIcon szövege legfeljebb 63 karakter lehet.
        string full = $"HangHíd – {text}";
        icon.Text = full.Length > 63 ? full[..63] : full;
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
    }
}
