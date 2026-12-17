using System.ComponentModel;
using System.Diagnostics;

namespace Tailwatch.Core;

// Both desktop hosts drive this from their UI thread. Keep discovery independent
// of slow polls, and discard any discovery that predates an account switch.
public sealed class ViewerSession : IDisposable
{
    readonly HttpClient http = new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(2), MaxConnectionsPerServer = 2
    }) { Timeout = Timeout.InfiniteTimeSpan };
    readonly CancellationTokenSource lifetime = new();
    readonly LocalAgentSupervisor agent;
    readonly Func<bool> foreground;
    bool busy, disposed;
    int generation;
    DateTime next;
    public TailwatchMonitor Monitor { get; }
    public CancellationToken Token { get; }
    public bool Switching { get; private set; }
    public event Action<ProfileSettings>? ProfileChanged;
    public event Action? Updated;
    readonly AppSettings settings;

    public ViewerSession(AppSettings settings, Func<bool> foreground, LocalAgentSupervisor? localAgent = null, Action<string>? log = null)
    {
        this.settings = settings;
        this.foreground = foreground;
        Token = lifetime.Token;
        Monitor = new(http, settings);
        agent = localAgent ?? new(() => new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,
            OperatingSystem.IsWindows() ? "tailwatch-agent.exe" : "tailwatch-agent"))
        {
            ArgumentList = { "run", "--local-only" }
        }, log: log);
        agent.SetNetworkAvailable(false);
    }

    public IReadOnlyList<MachineState> Machines => Monitor.Machines.Select(row =>
        row.Peer.IsSelf && row.Status != "Live" && agent.Status is not ("Local agent responding" or "Using externally managed local agent")
            ? row with { FailureReason = string.Join(". ", new[] { row.FailureReason, agent.Status }.Where(s => !string.IsNullOrEmpty(s))) }
            : row).ToList();

    public void Start()
    {
        agent.Start();
        _ = RefreshAsync(true);
    }

    public async Task<string?> SwitchAsync(TailscaleAccount account)
    {
        if (disposed || Switching || account.Selected) return null;
        Switching = true;
        generation++;
        agent.SetNetworkAvailable(false);
        Monitor.Disconnect("Switching tailnet…");
        Updated?.Invoke();
        try
        {
            await Tailscale.SwitchAccountAsync(account.Id, Token);
            return null;
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { return null; }
        catch (Exception e) when (IsDiscoveryError(e))
        {
            return e switch
            {
                ProtocolException => e.Message,
                OperationCanceledException => "The account switch timed out. Check the active account in Tailscale.",
                _ => "Could not switch accounts. Check that Tailscale is running."
            };
        }
        finally
        {
            Switching = false;
            // Recheck the active connection even on timeout. The daemon may still switch.
            await RefreshAsync(true);
        }
    }

    static bool IsDiscoveryError(Exception e) => e is IOException or ProtocolException or OperationCanceledException or Win32Exception;

    public async Task RefreshAsync(bool force = false)
    {
        if (disposed || Switching || busy || (!force && DateTime.UtcNow < next)) return;
        int request = generation;
        busy = true;
        try
        {
            var directory = await Tailscale.ReadAsync(Token);
            if (disposed || request != generation) return;
            bool changed = directory.Key != Monitor.NetworkKey;
            Monitor.SetDirectory(directory);
            agent.SetNetworkAvailable(true);
            if (changed) ProfileChanged?.Invoke(settings.For(directory.Key));
            Updated?.Invoke();
            _ = PollAsync(force);
        }
        catch (Exception e) when (IsDiscoveryError(e))
        {
            if (disposed || request != generation) return;
            agent.SetNetworkAvailable(false);
            var message = e is ProtocolException ? e.Message : "Tailscale is unavailable. Check that it is running.";
            if (e is ProtocolException { Disconnected: true }) Monitor.Disconnect(message);
            else Monitor.DiscoveryFailed(message);
            Updated?.Invoke();
        }
        finally
        {
            busy = false;
            if (!disposed) next = request != generation ? DateTime.MinValue : DateTime.UtcNow.AddSeconds(foreground() ? 2 : 15);
        }
    }

    async Task PollAsync(bool force)
    {
        try
        {
            await Monitor.PollAsync(force, Token);
            if (!disposed) Updated?.Invoke();
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lifetime.Cancel();
        // The supervisor never captures the UI context. Reap only our own helper.
        agent.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Monitor.Dispose();
        http.Dispose();
        lifetime.Dispose();
    }

    public static IEnumerable<MachineState> Filter(IEnumerable<MachineState> machines, string query, bool reportingOnly, string sort)
    {
        query = query.Trim();
        var shown = machines.Where(m => (!reportingOnly || m.Status == "Live") &&
            (m.Peer.Name + " " + m.Peer.Os + " " + string.Join(" ", m.Snapshot?.Gpus.Select(g => g.Name) ?? []))
            .Contains(query, StringComparison.OrdinalIgnoreCase));
        double? Load(MachineState m) => sort switch { "CPU" => m.Cpu, "GPU" => m.Gpu, "RAM" => m.Ram, _ => null };
        return sort == "Name" ? shown.OrderByDescending(m => m.Peer.Online).ThenBy(m => m.Peer.Name)
            : shown.OrderByDescending(Load).ThenBy(m => m.Peer.Name);
    }
}
