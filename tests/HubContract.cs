using System.Runtime.CompilerServices;
using System.Text.Json;
using SentinelCore.Ipc;

internal static class HubContract
{
    [ModuleInitializer]
    internal static void Check()
    {
        const string id = "SentinelAtlas";
        var r = HubDirectory.Find(id) ?? throw new InvalidDataException("No Sentinel Hub registration");
        using var doc = JsonDocument.Parse(r.Describe());
        var meta = doc.RootElement;
        if (r.Adapter != "Summary" || r.Command != "/satlas" || r.Summary != "Sentinel." + id + ".Summary.v1" ||
            r.OpenSettings != "Sentinel." + id + ".OpenSettings.v1" || !meta.GetProperty("Profiles").GetBoolean() ||
            !meta.GetProperty("Dashboard").GetBoolean() || !meta.GetProperty("QuickLaunch").GetBoolean() ||
            meta.GetProperty("Actions").GetArrayLength() != 1 || meta.GetProperty("Actions")[0].GetString() != "OpenSettings")
            throw new InvalidDataException("Invalid Hub contract");
        Console.WriteLine($"PASS {id} registration, dashboard, Quick Launch, settings-only route and Profiles");
    }
}
