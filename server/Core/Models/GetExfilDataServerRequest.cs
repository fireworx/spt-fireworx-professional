using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server.Core.Models;

public sealed class GetExfilDataServerRequest : IRequestData
{
    public int Version { get; set; }
}