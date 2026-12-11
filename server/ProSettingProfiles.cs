using System.Text.Json;

namespace Professional.Server;

public sealed class SettingProfileRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    public string Name { get; set; } = "";
    /// <summary>The settings of the profile (save): "section|key" and the value as text, the way BepInEx writes it.</summary>
    public Dictionary<string, string> Values { get; set; } = new();
}

public sealed class SettingProfileEntry
{
    public string Name { get; set; } = "";
    /// <summary>A profile that comes with the mod (config/settingprofiles): it can be loaded but not deleted.</summary>
    public bool Shipped { get; set; }
}

public sealed class SettingProfileResponse
{
    public bool Ok { get; set; }
    public string Error { get; set; } = "";
    public List<SettingProfileEntry> Names { get; set; } = [];
    public Dictionary<string, string> Values { get; set; } = new();
}

/// <summary>
/// Profiles of the BepInEx settings (author 2026-11-28): the player saves all settings of the mod menu under a name of his own on the server and loads them again. The profiles are files in
/// settingprofiles next to the server mod; the profiles that come with the mod (config/settingprofiles, chosen by the author for a release) are listed too and cannot be deleted.
/// </summary>
public static class ProSettingProfiles
{
    private static string UserFolder => System.IO.Path.Combine(ProLog.Folder, "settingprofiles");
    private static string ShippedFolder => System.IO.Path.Combine(ProLog.Folder, "config", "settingprofiles");

    private static string Clean(string name)
    {
        var text = new string((name ?? "").Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_').ToArray()).Trim();
        return text.Length > 40 ? text[..40].Trim() : text;
    }

    /// <summary>The name of the profile that the host of a Fika group fills with his current settings (PLAN-FIKA step 2).</summary>
    public const string FikaName = "FIKA";

    /// <summary>Saves; the profile FIKA is announced at once on the open websocket of every player (a ping with the extra field pro), so the others fetch it without asking all the time.</summary>
    public static SettingProfileResponse SaveAndTell(SettingProfileRequest request, SPTarkov.Server.Core.Servers.Ws.SptWebSocketConnectionHandler webSockets)
    {
        var response = Save(request);
        if (response.Ok && string.Equals(Clean(request.Name), FikaName, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var ping = new SPTarkov.Server.Core.Models.Eft.Ws.WsPing { EventType = SPTarkov.Server.Core.Models.Eft.Ws.NotificationEventType.ping };
                ping.ExtensionData["pro"] = "fika-settings";
                _ = webSockets.SendMessageToAll(ping);
            }
            catch (Exception e)
            {
                ProLog.Error("Fika settings announcement", e);
            }
        }

        return response;
    }

    public static SettingProfileResponse List()
    {
        var response = new SettingProfileResponse { Ok = true };
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(UserFolder))
            {
                foreach (var file in Directory.GetFiles(UserFolder, "*.json").OrderBy(f => f))
                {
                    var name = System.IO.Path.GetFileNameWithoutExtension(file);
                    if (seen.Add(name))
                    {
                        response.Names.Add(new SettingProfileEntry { Name = name });
                    }
                }
            }

            if (Directory.Exists(ShippedFolder))
            {
                foreach (var file in Directory.GetFiles(ShippedFolder, "*.json").OrderBy(f => f))
                {
                    var name = System.IO.Path.GetFileNameWithoutExtension(file);
                    if (seen.Add(name))
                    {
                        response.Names.Add(new SettingProfileEntry { Name = name, Shipped = true });
                    }
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("setting profiles list", e);
            return new SettingProfileResponse { Error = e.Message };
        }

        return response;
    }

    public static SettingProfileResponse Save(SettingProfileRequest request)
    {
        try
        {
            var name = Clean(request.Name);
            if (name.Length == 0)
            {
                return new SettingProfileResponse { Error = "Give the profile a name (letters, digits, space, - and _)." };
            }

            if (request.Values.Count == 0)
            {
                return new SettingProfileResponse { Error = "There are no settings to save." };
            }

            Directory.CreateDirectory(UserFolder);
            File.WriteAllText(System.IO.Path.Combine(UserFolder, name + ".json"), JsonSerializer.Serialize(request.Values, new JsonSerializerOptions { WriteIndented = true }));
            ProLog.Info("TEST setting profile: '" + name + "' saved with " + request.Values.Count + " setting(s) - ok.");
            return List();
        }
        catch (Exception e)
        {
            ProLog.Error("setting profile save", e);
            return new SettingProfileResponse { Error = e.Message };
        }
    }

    public static SettingProfileResponse Load(SettingProfileRequest request)
    {
        try
        {
            var name = Clean(request.Name);
            foreach (var folder in new[] { UserFolder, ShippedFolder })
            {
                var file = System.IO.Path.Combine(folder, name + ".json");
                if (File.Exists(file))
                {
                    var values = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? new();
                    ProLog.Info("TEST setting profile: '" + name + "' read, " + values.Count + " setting(s) - ok.");
                    return new SettingProfileResponse { Ok = true, Values = values };
                }
            }

            return new SettingProfileResponse { Error = "There is no profile with that name." };
        }
        catch (Exception e)
        {
            ProLog.Error("setting profile load", e);
            return new SettingProfileResponse { Error = e.Message };
        }
    }

    public static SettingProfileResponse Delete(SettingProfileRequest request)
    {
        try
        {
            var file = System.IO.Path.Combine(UserFolder, Clean(request.Name) + ".json");
            if (!File.Exists(file))
            {
                return new SettingProfileResponse { Error = "Only your own profiles can be deleted." };
            }

            File.Delete(file);
            return List();
        }
        catch (Exception e)
        {
            ProLog.Error("setting profile delete", e);
            return new SettingProfileResponse { Error = e.Message };
        }
    }
}
