using SPTarkov.Server.Core.Models.Common;

namespace Professional.Server;

public sealed class SaveWatchResponse
{
    public bool Ok { get; set; }
    /// <summary>When SPT last wrote the profile file (unix milliseconds); 0 when the file was not found.</summary>
    public long Time { get; set; }
}

/// <summary>Tells the client when SPT saved the profile to disk, so it can say so ("Profile saved"): a watcher on the profile folder announces every written file at once over the websocket of its player (no asking).</summary>
public static class ProSaveWatch
{
    private static System.IO.FileSystemWatcher _watcher;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Threading.Timer> Pending = new();

    public static bool Start(SPTarkov.Server.Core.Servers.Ws.SptWebSocketConnectionHandler webSockets)
    {
        try
        {
            var folder = Path.GetFullPath(Path.Combine(ProLog.Folder, "..", "..", "profiles"));
            if (_watcher != null || !Directory.Exists(folder))
            {
                return false;
            }

            _watcher = new System.IO.FileSystemWatcher(folder, "*.json") { NotifyFilter = System.IO.NotifyFilters.LastWrite | System.IO.NotifyFilters.Size, EnableRaisingEvents = true };
            _watcher.Changed += (_, e) =>
            {
                // a write comes as several events: one announcement a second after the last
                var name = Path.GetFileNameWithoutExtension(e.Name ?? "");
                var timer = Pending.GetOrAdd(name, key => new System.Threading.Timer(_ => Announce(key, webSockets)));
                timer.Change(1000, System.Threading.Timeout.Infinite);
            };
            return true;
        }
        catch (Exception e)
        {
            ProLog.Error("save watch start", e);
            return false;
        }
    }

    private static void Announce(string session, SPTarkov.Server.Core.Servers.Ws.SptWebSocketConnectionHandler webSockets)
    {
        try
        {
            var ping = new SPTarkov.Server.Core.Models.Eft.Ws.WsPing { EventType = SPTarkov.Server.Core.Models.Eft.Ws.NotificationEventType.ping };
            ping.ExtensionData["pro"] = "profile-saved";
            _ = webSockets.SendMessageAsync(new MongoId(session), ping);
        }
        catch (Exception e)
        {
            ProLog.Error("save watch announce", e);
        }
    }

    public static SaveWatchResponse Check(MongoId sessionId)
    {
        var response = new SaveWatchResponse { Ok = true };
        try
        {
            // this mod lives in user/mods/<name>; the profiles are in user/profiles
            var file = Path.GetFullPath(Path.Combine(ProLog.Folder, "..", "..", "profiles", sessionId.ToString() + ".json"));
            if (File.Exists(file))
            {
                response.Time = new DateTimeOffset(File.GetLastWriteTimeUtc(file)).ToUnixTimeMilliseconds();
            }
        }
        catch (Exception e)
        {
            ProLog.Error("save watch", e);
        }

        return response;
    }
}

/// <summary>Starts the watcher of the profile folder when the server has loaded.</summary>
[SPTarkov.DI.Annotations.Injectable(TypePriority = SPTarkov.Server.Core.DI.OnLoadOrder.PostLoad + 210)]
public sealed class ProSaveWatchLoader(SPTarkov.Server.Core.Servers.Ws.SptWebSocketConnectionHandler webSockets) : SPTarkov.Server.Core.DI.IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        ProSaveWatch.Start(webSockets);
        return Task.CompletedTask;
    }
}
