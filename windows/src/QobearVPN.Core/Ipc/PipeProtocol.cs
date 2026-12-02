using System.Text.Json;
using QobearVPN.Core.Models;

namespace QobearVPN.Core.Ipc;

public static class PipeConstants
{
    public const string ServicePipeName = "QobearVPN.Service.v2";
    public const string ServiceName = "QobearVPNService";
}

public sealed record PipeConnectCommand(
    string ProfileId,
    string ProfileName,
    string EffectiveConfig,
    string Username,
    string Password,
    string? AccountId,
    BypassRegion BypassRegion,
    ConnectionMode ConnectionMode,
    int ProxyPort,
    bool AutoSystemProxy,
    bool LanBypass,
    bool AutoReconnect,
    bool DpiBypassEnabled,
    bool AdBlockEnabled,
    SplitTunnelMode SplitMode,
    IReadOnlyList<string> SplitRules,
    IReadOnlyList<string> DnsServers,
    bool SupportsTcpRelay,
    IReadOnlyList<string> RelayEndpoints,
    int RelayTargetPort,
    bool ForceTcpForTunnelBear
);

public sealed record PipeRequest(
    string Type,
    PipeConnectCommand? Connect = null
);

public sealed record PipeEnvelope(
    string Kind, // "state", "log", "pong", "error", "proxy_action"
    OpenVpnConnection? Connection = null,
    string? LogTag = null,
    string? LogMessage = null,
    bool LogIsError = false,
    string? ErrorCode = null,
    bool? EnableSystemProxy = null,
    string? SystemProxyEndpoint = null,
    bool? AccountVerified = null,
    string? AccountId = null
);

public static class PipeJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}
