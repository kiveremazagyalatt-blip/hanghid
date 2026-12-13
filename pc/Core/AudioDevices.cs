using NAudio.CoreAudioApi;

namespace HangHid;

internal sealed record DeviceInfo(string Id, string Name, bool IsVirtualCable)
{
    public override string ToString() => Name;
}

public sealed record DiagnosticIssue(string Title, string Detail, string? FixLabel = null, Action? Fix = null, bool IsError = false);

internal static class AudioDevices
{
    public static bool IsVirtualCable(string name) =>
        name.Contains("VB-Audio Virtual Cable", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("CABLE Input", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("CABLE Output", StringComparison.OrdinalIgnoreCase);

    public static bool IsCableInput(string name) =>
        name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase);

    public static List<DeviceInfo> RenderDevices()
    {
        var result = new List<DeviceInfo>();
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (d)
                {
                    string name = d.FriendlyName;
                    result.Add(new DeviceInfo(d.ID, name, IsVirtualCable(name)));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Hangeszközök listázása sikertelen: {ex.Message}");
        }
        return result;
    }

    public static DeviceInfo? DefaultRender(Role role = Role.Multimedia)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var d = en.GetDefaultAudioEndpoint(DataFlow.Render, role);
            return new DeviceInfo(d.ID, d.FriendlyName, IsVirtualCable(d.FriendlyName));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A PC hang forrása: a mentett, vagy az alapértelmezett (ha az nem virtuális kábel), vagy az első valódi kimenet.</summary>
    public static DeviceInfo? ResolveSource(string? savedId, List<DeviceInfo> devices)
    {
        var saved = devices.FirstOrDefault(d => d.Id == savedId && !d.IsVirtualCable);
        if (saved != null) return saved;
        var def = DefaultRender();
        if (def != null && !def.IsVirtualCable) return devices.FirstOrDefault(d => d.Id == def.Id) ?? def;
        return devices.FirstOrDefault(d => !d.IsVirtualCable);
    }

    /// <summary>A mikrofon kimenete: mentett, vagy automatikusan a CABLE Input. "" = kikapcsolva.</summary>
    public static DeviceInfo? ResolveMicOutput(string? savedId, List<DeviceInfo> devices)
    {
        if (savedId == "") return null;
        var saved = devices.FirstOrDefault(d => d.Id == savedId);
        if (saved != null) return saved;
        return devices.FirstOrDefault(d => IsCableInput(d.Name));
    }

    // "Az eszköz figyelése" (Listen to this device) kapcsoló a felvevő eszköz tulajdonságai között.
    private static readonly PropertyKey ListenEnabledKey = new(new Guid("24dbb0fc-9311-4b3d-9cf0-18ff155639d4"), 1);

    /// <summary>
    /// Megkeresi a tipikus okokat, amiért a saját hangodat visszahallod a fülhallgatóban.
    /// </summary>
    public static List<DiagnosticIssue> Diagnose(DeviceInfo? source, DeviceInfo? micOutput, List<DeviceInfo> renderDevices)
    {
        var issues = new List<DiagnosticIssue>();

        if (!renderDevices.Any(d => IsCableInput(d.Name)))
        {
            issues.Add(new DiagnosticIssue(
                "Nincs telepítve a VB-Audio Virtual Cable",
                "Enélkül a telefon mikrofonja nem jelenik meg mikrofonként a Windowsban. Telepítés után indítsd újra a gépet.",
                "Letöltés", () => Shell.Open("https://vb-audio.com/Cable/")));
        }

        if (source == null)
        {
            issues.Add(new DiagnosticIssue("Nincs hangkimenet", "Nem találtam olyan hangkimenetet, aminek a hangját küldeni lehetne.", IsError: true));
        }

        if (source != null && micOutput != null && source.Id == micOutput.Id)
        {
            issues.Add(new DiagnosticIssue(
                "A forrás és a mikrofon kimenete ugyanaz",
                "Így a mikrofonod egyenesen visszamegy a telefonra. Válassz mást az egyiknél.",
                IsError: true));
        }

        // 1) A Windows alapértelmezett kimenete a virtuális kábel -> minden hang (a mikrofonod is) belekeveredik.
        var defaults = new[] { Role.Multimedia, Role.Communications }
            .Select(r => (Role: r, Device: DefaultRender(r)))
            .Where(x => x.Device is { IsVirtualCable: true })
            .ToList();
        if (defaults.Count > 0 && source != null && !source.IsVirtualCable)
        {
            string which = defaults.Count == 2 ? "alapértelmezett és kommunikációs" : defaults[0].Role == Role.Multimedia ? "alapértelmezett" : "kommunikációs";
            var target = source;
            issues.Add(new DiagnosticIssue(
                $"A Windows {which} hangkimenete a „CABLE Input”",
                "Emiatt a gép hangja – és a saját mikrofonod is – a virtuális kábelbe megy, ezért visszahallod magad. " +
                $"A javítás visszaállítja erre: {target.Name}.",
                "Javítás", () =>
                {
                    if (PolicyConfig.SetDefaultDevice(target.Id))
                        Log.Write($"Alapértelmezett kimenet visszaállítva: {target.Name}");
                    else
                        Shell.Open("control", "mmsys.cpl,,0");
                },
                IsError: true));
        }

        // 2) "Az eszköz figyelése" be van kapcsolva a CABLE Output-on -> a mikrofon kijön a hangszórón / a loopbackben.
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var capture in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using var _ = capture;
                string name = capture.FriendlyName;
                if (!IsVirtualCable(name)) continue;
                var store = capture.Properties;
                if (store.Contains(ListenEnabledKey) && store[ListenEnabledKey].Value is bool listening && listening)
                {
                    issues.Add(new DiagnosticIssue(
                        "Be van kapcsolva „Az eszköz figyelése” a CABLE Output-on",
                        "Ez a mikrofonodat a hangszóróra is kijátssza, onnan pedig visszakerül a telefonra. " +
                        "A megnyíló ablakban: CABLE Output → Tulajdonságok → Figyelés fül → vedd ki a pipát „Az eszköz figyelése” elől.",
                        "Beállítások megnyitása", () => Shell.Open("control", "mmsys.cpl,,1"),
                        IsError: true));
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"A felvevő eszközök ellenőrzése nem sikerült: {ex.Message}");
        }

        return issues;
    }
}
