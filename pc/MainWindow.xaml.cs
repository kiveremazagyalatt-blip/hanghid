using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace HangHid;

public partial class MainWindow : Window
{
    private const int HotkeyId = 0x4848;

    private readonly AudioEngine engine;
    private readonly DispatcherTimer meterTimer;
    private readonly DispatcherTimer statsTimer;
    private readonly DispatcherTimer saveTimer;
    private readonly IntPtr hwnd;
    private readonly DeviceInfo micOffItem = new("", "Kikapcsolva", false);

    private bool allowClose;
    private bool loading;
    private float pcDisplay;
    private float micDisplay;
    private int tickCount;
    private string deviceSignature = "";
    private string lastStatus = "";

    /// <summary>Az állapotszöveg (a tálcaikon súgójához).</summary>
    internal event Action<string>? StatusTextChanged;

    internal MainWindow(AudioEngine engine)
    {
        this.engine = engine;
        InitializeComponent();

        // Ablakkezelő már az első megjelenítés előtt kell (gyorsbillentyű, sötét címsor).
        var helper = new WindowInteropHelper(this);
        hwnd = helper.EnsureHandle();
        NativeMethods.UseDarkTitleBar(hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);

        LogPathText.Text = $"Naplófájl: {Log.FilePath}";
        VersionText.Text = $"HangHíd {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)} · UDP {Protocol.Port}";

        LoadValues();
        WireEvents();
        RefreshDevices(AudioDevices.RenderDevices());
        RefreshDiagnostics();
        ApplyHotkey();
        UpdateMuteUi(engine.Settings.MicMuted);
        UpdateAddress();

        LogBox.Text = string.Join(Environment.NewLine, Log.Snapshot()) + Environment.NewLine;
        Log.LineAdded += line => Dispatcher.InvokeAsync(() => AppendLog(line));
        engine.MuteChanged += muted => Dispatcher.InvokeAsync(() => UpdateMuteUi(muted));

        meterTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Background, (_, _) => UpdateMeters(), Dispatcher);
        statsTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => UpdateStats(), Dispatcher);
        saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        saveTimer.Tick += (_, _) =>
        {
            saveTimer.Stop();
            engine.Settings.Save();
        };
        meterTimer.Start();
        statsTimer.Start();
    }

    // ===================== Beállítások betöltése, események =====================

    private void LoadValues()
    {
        loading = true;
        var s = engine.Settings;
        PcGainSlider.Value = Math.Round(s.PcGain * 100);
        MicGainSlider.Value = Math.Round(s.MicGain * 100);
        NsSwitch.IsChecked = s.NoiseSuppression;
        NsStrengthSlider.Value = Math.Round(s.NoiseStrength * 100);
        GateSwitch.IsChecked = s.VoiceGate;
        BufferSlider.Value = s.MicBufferMs;
        AutostartSwitch.IsChecked = Autostart.IsEnabled();
        HotkeySwitch.IsChecked = s.HotkeyEnabled;

        PcGainText.Text = $"{PcGainSlider.Value:0}%";
        MicGainText.Text = $"{MicGainSlider.Value:0}%";
        NsStrengthText.Text = $"{NsStrengthSlider.Value:0}%";
        BufferText.Text = $"{BufferSlider.Value:0} ms";
        UpdateNsEnabled();
        loading = false;
    }

    private void WireEvents()
    {
        PcGainSlider.ValueChanged += (_, e) =>
        {
            PcGainText.Text = $"{e.NewValue:0}%";
            if (loading) return;
            engine.SetPcGain((float)(e.NewValue / 100.0));
            ScheduleSave();
        };
        MicGainSlider.ValueChanged += (_, e) =>
        {
            MicGainText.Text = $"{e.NewValue:0}%";
            if (loading) return;
            engine.SetMicGain((float)(e.NewValue / 100.0));
            ScheduleSave();
        };
        NsStrengthSlider.ValueChanged += (_, e) =>
        {
            NsStrengthText.Text = $"{e.NewValue:0}%";
            if (loading) return;
            engine.SetNoiseStrength((float)(e.NewValue / 100.0));
            ScheduleSave();
        };
        BufferSlider.ValueChanged += (_, e) =>
        {
            BufferText.Text = $"{e.NewValue:0} ms";
            if (loading) return;
            engine.SetMicBuffer((int)e.NewValue);
            ScheduleSave();
        };

        NsSwitch.Checked += (_, _) => OnNsSwitch();
        NsSwitch.Unchecked += (_, _) => OnNsSwitch();
        GateSwitch.Checked += (_, _) => { if (!loading) engine.SetVoiceGate(true); };
        GateSwitch.Unchecked += (_, _) => { if (!loading) engine.SetVoiceGate(false); };

        AutostartSwitch.Checked += (_, _) => OnAutostart(true);
        AutostartSwitch.Unchecked += (_, _) => OnAutostart(false);
        HotkeySwitch.Checked += (_, _) => OnHotkeySwitch(true);
        HotkeySwitch.Unchecked += (_, _) => OnHotkeySwitch(false);

        SourceCombo.SelectionChanged += (_, _) =>
        {
            if (loading || SourceCombo.SelectedItem is not DeviceInfo d) return;
            engine.SetSource(d.Id);
            RefreshDiagnostics();
        };
        MicOutCombo.SelectionChanged += (_, _) =>
        {
            if (loading || MicOutCombo.SelectedItem is not DeviceInfo d) return;
            engine.SetMicOutput(d.Id);
            RefreshDiagnostics();
        };
    }

    private void ScheduleSave()
    {
        saveTimer.Stop();
        saveTimer.Start();
    }

    private void OnNsSwitch()
    {
        UpdateNsEnabled();
        if (!loading) engine.SetNoiseSuppression(NsSwitch.IsChecked == true);
    }

    private void UpdateNsEnabled()
    {
        bool on = NsSwitch.IsChecked == true;
        NsStrengthSlider.IsEnabled = on;
        GateSwitch.IsEnabled = on;
    }

    private void OnAutostart(bool enabled)
    {
        if (loading) return;
        Autostart.Set(enabled);
        engine.Settings.StartWithWindows = enabled;
        engine.Settings.Save();
    }

    private void OnHotkeySwitch(bool enabled)
    {
        if (loading) return;
        engine.Settings.HotkeyEnabled = enabled;
        engine.Settings.Save();
        ApplyHotkey();
    }

    // ===================== Eszközök, diagnosztika =====================

    private void RefreshDevices(List<DeviceInfo> devices)
    {
        loading = true;
        deviceSignature = string.Join("|", devices.Select(d => d.Id));

        var sources = devices.Where(d => !d.IsVirtualCable).ToList();
        SourceCombo.ItemsSource = sources;
        SourceCombo.SelectedItem = sources.FirstOrDefault(d => d.Id == engine.SourceDevice?.Id);

        var micTargets = new List<DeviceInfo> { micOffItem };
        micTargets.AddRange(devices.OrderByDescending(d => AudioDevices.IsCableInput(d.Name)));
        MicOutCombo.ItemsSource = micTargets;
        MicOutCombo.SelectedItem = engine.MicOutputDevice == null
            ? micOffItem
            : micTargets.FirstOrDefault(d => d.Id == engine.MicOutputDevice.Id);

        loading = false;
    }

    private void RefreshDiagnostics(List<DeviceInfo>? devices = null)
    {
        devices ??= AudioDevices.RenderDevices();
        var issues = AudioDevices.Diagnose(engine.SourceDevice, engine.MicOutputDevice, devices);

        if (engine.SourceError != null)
            issues.Add(new DiagnosticIssue("A PC hang felvétele nem indult el", engine.SourceError, "Újrapróbálás", () => engine.OpenDevices(), true));
        if (engine.MicOutputError != null)
            issues.Add(new DiagnosticIssue("A mikrofon kimenete nem nyitható meg", engine.MicOutputError, "Újrapróbálás", () => engine.OpenDevices(), true));

        IssuesList.ItemsSource = issues;
        IssuesList.Visibility = issues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (engine.Mic.NoiseSuppressionAvailable == false)
        {
            NsErrorText.Text = engine.Mic.NoiseSuppressionError;
            NsErrorText.Visibility = Visibility.Visible;
        }
    }

    private void FixButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DiagnosticIssue issue })
        {
            issue.Fix?.Invoke();
            // Az eszközállapot kis késéssel frissül a Windowsban.
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                RefreshDevices(AudioDevices.RenderDevices());
                RefreshDiagnostics();
            };
            t.Start();
        }
    }

    // ===================== Időzített frissítések =====================

    private static float ToMeter(float peak)
    {
        if (peak <= 0.0001f) return 0f;
        float db = 20f * MathF.Log10(peak);
        return Math.Clamp((db + 60f) / 60f, 0f, 1f);
    }

    private void UpdateMeters()
    {
        if (!IsVisible) return;

        pcDisplay = Math.Max(ToMeter(engine.TakePcLevel()), pcDisplay - 0.025f);
        micDisplay = Math.Max(ToMeter(engine.TakeMicLevel()), micDisplay - 0.025f);

        PcMeter.Value = pcDisplay;
        MicMeter.Value = micDisplay;
        PcMeter.Foreground = pcDisplay > 0.97f ? (Brush)FindResource("Warn") : (Brush)FindResource("Ok");
        MicMeter.Foreground = micDisplay > 0.97f ? (Brush)FindResource("Warn") : (Brush)FindResource("Ok");
    }

    private void UpdateStats()
    {
        tickCount++;
        var st = engine.Tick();

        string status = st.Connected ? $"Kapcsolódva: {st.PhoneAddress}" : "Várakozás a telefonra…";
        StatusText.Text = status;
        StatusDot.Fill = st.Connected ? (Brush)FindResource("Ok") : (Brush)FindResource("SubText");
        if (status != lastStatus)
        {
            lastStatus = status;
            StatusTextChanged?.Invoke(status);
        }

        PcRateText.Text = st.Connected && st.PhoneWantsAudio ? $"{st.TxPerSecond} csomag/s" : "";
        MicRateText.Text = st.Connected && st.PhoneSendsMic ? $"{st.RxPerSecond} csomag/s" : "";

        EchoBanner.Visibility = engine.Echo.Analyze() ? Visibility.Visible : Visibility.Collapsed;

        if (tickCount % 5 == 0)
        {
            // Eszközváltozás (pl. fülhallgató be/kihúzva) és a Windows beállításainak figyelése.
            var devices = AudioDevices.RenderDevices();
            string signature = string.Join("|", devices.Select(d => d.Id));
            if (signature != deviceSignature)
            {
                Log.Write("A hangeszközök listája megváltozott.");
                engine.OpenDevices();
                RefreshDevices(devices);
            }
            RefreshDiagnostics(devices);
        }
        if (tickCount % 15 == 0)
            UpdateAddress();
    }

    private void UpdateAddress()
    {
        var ips = NetInfo.LocalIPv4Addresses();
        AddressText.Text = ips.Count == 0
            ? "Nincs hálózati kapcsolat"
            : $"Telefonon ezt add meg: {string.Join("  vagy  ", ips.Take(2))}";
    }

    // ===================== Némítás, gyorsbillentyű =====================

    private void MuteButton_Click(object sender, RoutedEventArgs e) => engine.ToggleMute();

    private void UpdateMuteUi(bool muted)
    {
        MuteButton.Content = muted ? "Némítva" : "Némítás";
        MuteButton.Background = muted ? (Brush)FindResource("Danger") : (Brush)FindResource("Control");
        MuteButton.BorderBrush = muted ? (Brush)FindResource("Danger") : (Brush)FindResource("Line");
        MicMeter.Opacity = muted ? 0.3 : 1.0;
    }

    private void ApplyHotkey()
    {
        NativeMethods.UnregisterHotKey(hwnd, HotkeyId);
        if (!engine.Settings.HotkeyEnabled) return;

        bool ok = NativeMethods.RegisterHotKey(hwnd, HotkeyId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, NativeMethods.VK_M);
        if (!ok)
            Log.Write("A Ctrl+Shift+Alt+M gyorsbillentyűt már egy másik program használja.");
    }

    private IntPtr WndProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            engine.ToggleMute();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ===================== Napló =====================

    private void LogToggle_Click(object sender, RoutedEventArgs e)
    {
        bool show = LogBox.Visibility != Visibility.Visible;
        LogBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        LogToggle.Content = show ? "Elrejtés" : "Megjelenítés";
        if (show) LogBox.ScrollToEnd();
    }

    private void AppendLog(string line)
    {
        if (LogBox.LineCount > 300)
            LogBox.Text = string.Join(Environment.NewLine, Log.Snapshot()) + Environment.NewLine;
        else
            LogBox.AppendText(line + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    // ===================== Bezárás = tálcára =====================

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!allowClose)
        {
            e.Cancel = true;
            engine.Settings.Save();
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    internal void CloseForReal()
    {
        allowClose = true;
        meterTimer.Stop();
        statsTimer.Stop();
        NativeMethods.UnregisterHotKey(hwnd, HotkeyId);
        Close();
    }
}
