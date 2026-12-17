using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Tailwatch.Linux;

internal sealed class Program : Application
{
    public static int Main(string[] args)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            Console.Error.WriteLine("Tailwatch needs a graphical session with X11 or XWayland. For headless monitoring, use tailwatch-agent.");
            return 1;
        }
        return AppBuilder.Configure<Program>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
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
            desktop.MainWindow = window;

            // Keep a normal taskbar window even on desktops without a tray host.
            void ShowWindow()
            {
                window.WindowState = WindowState.Normal;
                window.Activate();
            }
            var open = new NativeMenuItem("Open Tailwatch");
            var quit = new NativeMenuItem("Quit");
            open.Click += (_, _) => ShowWindow();
            quit.Click += (_, _) => window.Close();
            var tray = new TrayIcon
            {
                Icon = window.Icon, ToolTipText = "Tailwatch",
                Menu = new NativeMenu { Items = { open, quit } }, IsVisible = true
            };
            tray.Clicked += (_, _) => ShowWindow();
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
                tray.Dispose();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
