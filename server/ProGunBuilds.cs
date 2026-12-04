using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class GunBuildPart
{
    /// <summary>The slots from the weapon to the part, by their ids, joined with '/': "mod_stock" or "mod_handguard/mod_foregrip".</summary>
    public string Key { get; set; } = "";
    public string Tpl { get; set; } = "";
}

public sealed class GunBuild
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string WeaponTpl { get; set; } = "";
    public List<GunBuildPart> Parts { get; set; } = [];
    public long Created { get; set; }
}

public sealed class GunBuildRequest : IRequestData
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string WeaponTpl { get; set; } = "";
    public List<GunBuildPart> Parts { get; set; } = [];
}

public sealed class GunBuildResponse
{
    public bool Ok { get; set; }
    public List<GunBuild> Builds { get; set; } = [];
    public string? Error { get; set; }
}

/// <summary>
/// The builds of the weapon builder (author 2026-12-03): a weapon template and the parts by slot, kept as a list of its own per profile (gunbuilds/&lt;profile id&gt;.json), independent of the game's
/// own weapon presets. A build may name parts the player does not own (a plan); the client puts the missing ones on the wishlist.
/// </summary>
public static class ProGunBuilds
{
    private static readonly object Lock = new();

    private static string FileOf(MongoId sessionId, ProfileHelper profiles) =>
        System.IO.Path.Combine(ProLog.Folder, "gunbuilds", (ProHideout.Prop(profiles.GetPmcProfile(sessionId), "Id")?.ToString() ?? "unknown") + ".json");

    private static List<GunBuild> Load(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                return System.Text.Json.JsonSerializer.Deserialize<List<GunBuild>>(File.ReadAllText(file)) ?? [];
            }
        }
        catch (Exception e)
        {
            ProLog.Error("gun builds (file)", e);
        }

        return [];
    }

    private static void Save(string file, List<GunBuild> builds)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(builds));
    }

    /// <summary>
    /// The old weapon builds of the profile (the ones saved in the game's builds, WISH and QUEST ones included) go into the builds of the builder once (author 2026-12-03) and are deleted from the profile;
    /// a copy of them as the profile held them is kept first (gunbuilds\{profile}.migrated.json). A marker file keeps it from running again.
    /// </summary>
    private static void MigrateOld(MongoId sessionId, ProfileHelper profiles)
    {
        try
        {
            var file = FileOf(sessionId, profiles);
            var marker = file + ".migrated";
            if (File.Exists(marker))
            {
                return;
            }

            var full = profiles.GetFullProfile(sessionId);
            var old = full?.UserBuildData?.WeaponBuilds;
            if (old == null || old.Count == 0)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                File.WriteAllText(marker, "0");
                return;
            }

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(System.IO.Path.ChangeExtension(file, ".migrated.json"), System.Text.Json.JsonSerializer.Serialize(old)); // the copy before anything is deleted
            var all = Load(file);
            var made = 0;
            foreach (var build in old)
            {
                var items = build.Items ?? [];
                var root = items.FirstOrDefault(i => i.Id == build.Root);
                if (root == null)
                {
                    continue;
                }

                var byId = items.ToDictionary(i => i.Id.ToString(), i => i);
                string PathOf(SPTarkov.Server.Core.Models.Eft.Common.Tables.Item item)
                {
                    var parts = new List<string>();
                    var current = item;
                    for (var step = 0; current != null && step < 12 && current.Id != root.Id; step++)
                    {
                        parts.Insert(0, current.SlotId ?? "");
                        current = current.ParentId != null && byId.TryGetValue(current.ParentId, out var up) ? up : null;
                    }

                    return string.Join("/", parts);
                }

                var gun = new GunBuild { Id = Guid.NewGuid().ToString("N"), Name = string.IsNullOrWhiteSpace(build.Name) ? "Build" : build.Name!, WeaponTpl = root.Template.ToString(), Created = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
                foreach (var item in items.Where(i => i.Id != root.Id && !string.IsNullOrEmpty(i.SlotId) && !i.SlotId!.StartsWith("patron_", StringComparison.OrdinalIgnoreCase)))
                {
                    var key = PathOf(item);
                    if (key.Length > 0)
                    {
                        gun.Parts.Add(new GunBuildPart { Key = key, Tpl = item.Template.ToString() });
                    }
                }

                all.Add(gun);
                made++;
            }

            Save(file, all);
            full!.UserBuildData!.WeaponBuilds = [];
            File.WriteAllText(marker, made.ToString());
            ProLog.Info("TEST gun builds: " + made + " old weapon build(s) of the profile moved into the builder and deleted from the profile (copy kept) - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("gun builds migration", e);
        }
    }

    public static GunBuildResponse List(MongoId sessionId, GunBuildRequest request, ProfileHelper profiles)
    {
        var response = new GunBuildResponse();
        try
        {
            MigrateOld(sessionId, profiles);
            lock (Lock)
            {
                var all = Load(FileOf(sessionId, profiles));
                response.Builds = string.IsNullOrEmpty(request.WeaponTpl) ? all : all.Where(b => b.WeaponTpl == request.WeaponTpl).ToList();
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("gun builds list", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    public static GunBuildResponse Save(MongoId sessionId, GunBuildRequest request, ProfileHelper profiles)
    {
        var response = new GunBuildResponse();
        try
        {
            if (string.IsNullOrWhiteSpace(request.WeaponTpl))
            {
                response.Error = "No weapon";
                return response;
            }

            lock (Lock)
            {
                var file = FileOf(sessionId, profiles);
                var all = Load(file);
                var id = string.IsNullOrEmpty(request.Id) ? Guid.NewGuid().ToString("N") : request.Id;
                all.RemoveAll(b => b.Id == id);
                all.Add(new GunBuild { Id = id, Name = string.IsNullOrWhiteSpace(request.Name) ? "Build" : request.Name, WeaponTpl = request.WeaponTpl, Parts = request.Parts, Created = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
                Save(file, all);
                response.Builds = all.Where(b => b.WeaponTpl == request.WeaponTpl).ToList();
            }

            response.Ok = true;
            ProLog.Info("TEST gun builds: build '" + request.Name + "' of " + request.WeaponTpl + " saved with " + request.Parts.Count + " part(s) - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("gun builds save", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    public static GunBuildResponse Delete(MongoId sessionId, GunBuildRequest request, ProfileHelper profiles)
    {
        var response = new GunBuildResponse();
        try
        {
            lock (Lock)
            {
                var file = FileOf(sessionId, profiles);
                var all = Load(file);
                all.RemoveAll(b => b.Id == request.Id);
                Save(file, all);
                response.Builds = string.IsNullOrEmpty(request.WeaponTpl) ? all : all.Where(b => b.WeaponTpl == request.WeaponTpl).ToList();
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("gun builds delete", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
