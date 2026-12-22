using System.Threading.Tasks;
using Newtonsoft.Json;
using SPTushonka.Common.Http;
using Professional.Shared.Models;

namespace Professional.Core.Networking
{
    internal static class ApiClient
    {
        public static async Task<SyncStateResponse> SyncProfiState(SyncStateRequest body)
        {
            string payload =
                await RequestHandler.PostJsonAsync("/pro/sync/state", JsonConvert.SerializeObject(body));
            return JsonConvert.DeserializeObject<SyncStateResponse>(payload);
        }

        public static async Task<SyncExfilResponse> SyncExfilData(GetExfilDataRequest body)
        {
            string payload =
                await RequestHandler.PostJsonAsync("/pro/sync/exfils", JsonConvert.SerializeObject(body));
            return JsonConvert.DeserializeObject<SyncExfilResponse>(payload);
        }

        public static SyncStateResponse SyncProfiStateBlocking(SyncStateRequest body)
        {
            return JsonConvert.DeserializeObject<SyncStateResponse>(
                RequestHandler.PostJson("/pro/sync/state", JsonConvert.SerializeObject(body)));
        }

        public static SyncExfilResponse SyncExfilDataBlocking(GetExfilDataRequest body)
        {
            return JsonConvert.DeserializeObject<SyncExfilResponse>(RequestHandler.PostJson("/pro/sync/exfils",
                JsonConvert.SerializeObject(body)));
        }
    }
}
