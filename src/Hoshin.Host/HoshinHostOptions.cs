namespace Hoshin.Host;

/// <summary>Everything the sidecar needs to start: where its store lives, the per-launch token, and the loopback port.</summary>
public sealed record HoshinHostOptions(string StoreRoot, string Token, int Port);
