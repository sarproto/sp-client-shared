using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.Utils;

namespace Saturn.Core.Persistence;

public sealed class RuntimeState
{
    public bool IsConnected { get; set; }
    public Guid? ProfileId { get; set; }
    public ConnectionMode Mode { get; set; }
    public SystemProxySnapshot? ProxySnapshot { get; set; }
    public string? ConfigPath { get; set; }
    public DateTimeOffset? ConnectedAt { get; set; }
}

public sealed class RuntimeStateStore(IAppPaths paths)
{
    public RuntimeState Load() => JsonStore.Load(paths.StateFile, () => new RuntimeState());
    public void Save(RuntimeState state) => JsonStore.Save(paths.StateFile, state);
    public void Clear() => JsonStore.Save(paths.StateFile, new RuntimeState());
}
