using Avalonia.Threading;
using Tmds.DBus.Protocol;

namespace Tailwatch.Linux;

// Own one tray panel per desktop session. Launching Tailwatch again opens it.
internal sealed class TraySession : IPathMethodHandler, IDisposable
{
    const string Service = "io.github.willherr72.Tailwatch";
    const string Watcher = "org.kde.StatusNotifierWatcher";
    readonly DBusConnection bus;
    readonly TaskCompletionSource<Action> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    TraySession(string address) => bus = new DBusConnection(address);

    public enum Startup { Window, Tray, Activated }

    public static TraySession? Connect(string[] args) =>
        !args.Contains("--window") && DBusAddress.Session is { Length: > 0 } address ? new(address) : null;

    public async Task<Startup> StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await bus.ConnectAsync();
            // At login the desktop may still be starting the watcher or registering its host.
            while (!await HostReadyAsync()) await Task.Delay(200, cancellationToken);

            bus.AddMethodHandler(this);
            if (await bus.TryRequestNameAsync(Service, RequestNameOptions.None)) return Startup.Tray;

            await bus.CallMethodAsync(OpenPanel());
            return Startup.Activated;
        }
        catch (DBusExceptionBase)
        {
            return Startup.Window;
        }
    }

    async Task<bool> HostReadyAsync()
    {
        try
        {
            return await bus.CallMethodAsync(CheckHost(), static (reply, _) =>
                reply.GetBodyReader().ReadVariantValue().GetBool());
        }
        catch (DBusErrorReplyException ex) when (ex.ErrorName is
            "org.freedesktop.DBus.Error.ServiceUnknown" or "org.freedesktop.DBus.Error.NameHasNoOwner" or
            "org.freedesktop.DBus.Error.UnknownObject" or "org.freedesktop.DBus.Error.UnknownMethod")
        {
            return false;
        }
    }

    MessageBuffer CheckHost()
    {
        using var host = bus.GetMessageWriter();
        host.WriteMethodCallHeader(Watcher, "/StatusNotifierWatcher", "org.freedesktop.DBus.Properties", "Get", "ss");
        host.WriteString(Watcher);
        host.WriteString("IsStatusNotifierHostRegistered");
        return host.CreateMessage();
    }

    MessageBuffer OpenPanel()
    {
        using var activate = bus.GetMessageWriter();
        activate.WriteMethodCallHeader(Service, Path, Service, "Open");
        return activate.CreateMessage();
    }

    public void SetOpenHandler(Action show) => ready.SetResult(show);
    public string Path => "/io/github/willherr72/Tailwatch";
    public bool HandlesChildPaths => false;

    public async ValueTask HandleMethodAsync(MethodContext context)
    {
        if (context.Request.InterfaceAsString != Service || context.Request.MemberAsString != "Open") return;
        var show = await ready.Task;
        Dispatcher.UIThread.Post(show);
        using var reply = context.CreateReplyWriter(null);
        context.Reply(reply.CreateMessage());
    }

    public void Dispose() => bus.Dispose();
}
