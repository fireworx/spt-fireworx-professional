using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;

namespace Professional;

/// <summary>
/// Asks the server part of the mod (author 2026-12-11, refactoring: 140 places wrote the same post and parse). The answer as JSON object; a failed request throws as before, so the
/// try/catch of the caller decides what happens then.
/// </summary>
internal static class ProServer
{
    internal static async Task<JObject> Ask(string path, string body = "{}") => JObject.Parse(await RequestHandler.PostJsonAsync(path, body));
}
