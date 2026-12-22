using System.Reflection;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Callbacks;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;

namespace Professional.Server;

/// <summary>
/// The language the game is set to (author 2026-12-12: "some things are in German, use the game's language"): the server's own language follows the system (German here), but the game asks for its
/// texts with its language in the address (/client/locale/en). That language is kept, and the names PRO sends (quests, items) are read in it.
/// </summary>
public static class ProLanguage
{
    /// <summary>The language of the game, null until the game has asked for its texts.</summary>
    public static string? Game { get; internal set; }
}

public sealed class LanguageLocalePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(DataCallbacks).GetMethod("GetLocalesGlobal", [typeof(string), typeof(EmptyRequestData), typeof(MongoId)])!;
    }

    [PatchPrefix]
    public static void Prefix(string url)
    {
        try
        {
            var language = url?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Split('?')[0];
            if (!string.IsNullOrEmpty(language) && language != ProLanguage.Game)
            {
                ProLanguage.Game = language;
                ProLog.Info("TEST language: the game asks for its texts in '" + language + "', PRO names quests and items in it - ok.");
            }
        }
        catch (Exception)
        {
        }
    }
}
