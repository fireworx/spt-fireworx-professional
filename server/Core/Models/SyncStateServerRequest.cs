using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server.Core.Models;

public sealed class SyncStateServerRequest : IRequestData
{
    public bool? InRaid { get; set; }
}