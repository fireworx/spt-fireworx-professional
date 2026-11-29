using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using BepInEx.Bootstrap;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// Bug report (author 2026-11-27): a zip with the logs of this run (the client log with its context files, the end of the server log), the version of the mod and the game and the list of plugins, in the
/// folder "reports" next to the plugin; the folder opens. The player attaches the zip to an issue on GitHub. The logs are only written when "Write Log File" is on in the settings (Debug).
/// </summary>
internal static class BugReport
{
    public static async void Create()
    {
        try
        {
            var logPath = Plugin.LogPath;
            if (logPath == null || !File.Exists(logPath))
            {
                NotificationGate.Warn("No log yet: switch on \"Write Log File\" (Debug), restart the game, repeat the problem, then press BUG REPORT.");
                return;
            }

            var dir = Path.Combine(Path.GetDirectoryName(logPath) ?? ".", "reports");
            Directory.CreateDirectory(dir);
            var zipPath = Path.Combine(dir, "FireWorx-PRO-report-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".zip");
            string serverName = "server.log", serverText = "";
            try
            {
                var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/log/export", "{}"));
                serverName = (string)reply["Name"] ?? serverName;
                serverText = (string)reply["Text"] ?? "";
            }
            catch (Exception e)
            {
                serverText = "The server log could not be read: " + e.Message;
            }

            var info = new StringBuilder();
            info.AppendLine("FireWorx-PRO bug report, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            info.AppendLine("Game version: " + Application.version + ", system: " + SystemInfo.operatingSystem);
            info.AppendLine("Plugins:");
            foreach (var plugin in Chainloader.PluginInfos.Values.OrderBy(x => x.Metadata.Name))
            {
                info.AppendLine("  " + plugin.Metadata.Name + " " + plugin.Metadata.Version);
            }

            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                Add(zip, "info.txt", info.ToString());
                Add(zip, Path.GetFileName(logPath), ReadShared(logPath));
                var runFolder = Path.Combine(Path.GetDirectoryName(logPath) ?? ".", "logs", Path.GetFileNameWithoutExtension(logPath).Substring("FireWorx-PRO.client.".Length));
                if (Directory.Exists(runFolder))
                {
                    foreach (var file in Directory.GetFiles(runFolder, "*.log"))
                    {
                        Add(zip, "client-by-topic/" + Path.GetFileName(file), ReadShared(file));
                    }
                }

                Add(zip, serverName, serverText);
            }

            Plugin.Log("Bug report written: " + zipPath);
            NotificationGate.Message("Bug report: " + Path.GetFileName(zipPath) + " (opens). Attach it to an issue on GitHub.");
            System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + zipPath + "\"");
        }
        catch (Exception e)
        {
            Plugin.LogError("Bug report failed: " + e.Message);
            NotificationGate.Warn("The bug report failed, see the BepInEx log.");
        }
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
