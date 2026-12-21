using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Tailwatch.Linux;

internal sealed class Program(TraySession? traySession) : Application
{
    public static int Main(string[] args)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            Console.Error.WriteLine("Tailwatch needs a graphical session with X11 or XWayland. For headless monitoring, use tailwatch-agent.");
            return 1;
        }
        using var session = TraySession.Connect(args);
        var mode = TraySession.Startup.Window;
        if (session != null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { mode = session.StartAsync(timeout.Token).WaitAsync(timeout.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { session.Dispose(); }
        }
        if (mode == TraySession.Startup.Activated) return 0;
        return AppBuilder.Configure(() => new Program(mode == TraySession.Startup.Tray ? session : null))
            .UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            using var stream = typeof(Program).Assembly.GetManifestResourceStream("Tailwatch.ico")!;
            var window = new MainWindow { Icon = new WindowIcon(stream) };
            if (traySession == null) desktop.MainWindow = window;
            else
            {
                window.EnableTrayPanel();
                traySession.SetOpenHandler(ShowWindow);
            }
            window.Start();

            void ShowWindow()
            {
                if (window.OwnedWindows.FirstOrDefault() is { } dialog)
                {
                    dialog.Activate();
                    return;
                }
                window.WindowState = WindowState.Normal;
                window.Show();
                window.Activate();
            }
            var open = new NativeMenuItem("Open Tailwatch");
            var quit = new NativeMenuItem("Quit");
            open.Click += (_, _) => ShowWindow();
            quit.Click += (_, _) => desktop.Shutdown();
            var tray = new TrayIcon
            {
                Icon = window.Icon, ToolTipText = "Tailwatch",
                Menu = new NativeMenu { Items = { open, quit } }, IsVisible = true
            };
            tray.Clicked += (_, _) =>
            {
                if (traySession != null && window.IsVisible && window.OwnedWindows.Count == 0) window.Hide();
                else ShowWindow();
            };
            TrayIcon.SetIcons(this, new TrayIcons { tray });
            void Quit(PosixSignalContext signal)
            {
                signal.Cancel = true;
                Dispatcher.UIThread.Post(() => desktop.Shutdown());
            }
            var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Quit);
            var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Quit);
            desktop.Exit += (_, _) =>
            {
                terminate.Dispose();
                interrupt.Dispose();
                window.Stop();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
