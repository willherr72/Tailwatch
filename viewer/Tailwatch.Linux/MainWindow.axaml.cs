using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Threading;
using Tailwatch.Core;

namespace Tailwatch.Linux;

public partial class MainWindow : Window
{
    static readonly string[] Sorts = ["Name", "CPU", "GPU", "RAM"];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData,
        Environment.SpecialFolderOption.DoNotVerify), "Tailwatch", "settings.json");
    readonly AppSettings settings;
    readonly ViewerSession session;
    readonly Dictionary<string, MachineCard> cards = [];
    bool loading, listingAccounts;

    public MainWindow()
    {
        InitializeComponent();
        settings = AppSettings.Load(path);
        session = new(settings, () => IsVisible && WindowState != WindowState.Minimized, log: Console.Error.WriteLine);
        session.ProfileChanged += profile =>
        {
            loading = true;
            Cards.Children.Clear();
            cards.Clear();
            Sort.SelectedItem = Sorts.Contains(profile.Sort) ? profile.Sort : "Name";
            Reporting.IsChecked = profile.ReportingOnly;
            loading = false;
        };
        Sort.ItemsSource = Sorts;
        Sort.SelectedIndex = 0;
        Sort.SelectionChanged += (_, _) => SaveFilters();
        Reporting.IsCheckedChanged += (_, _) => SaveFilters();
        Search.TextChanged += (_, _) => RenderMachines();
        Refresh.Click += (_, _) => { Notice.IsVisible = false; _ = session.RefreshAsync(true); };
        Accounts.Click += async (_, _) => await ListAccountsAsync();
        session.Updated += RenderMachines;
        timer.Tick += async (_, _) => await session.RefreshAsync();
        Closed += (_, _) => Stop();
        PropertyChanged += (_, change) =>
        {
            if (change.Property == WindowStateProperty && WindowState != WindowState.Minimized) _ = session.RefreshAsync(true);
        };
    }

    public void Start()
    {
        timer.Start();
        session.Start();
    }

    public void EnableTrayPanel()
    {
        X11Properties.SetNetWmWindowType(this, X11NetWmWindowType.Utility);
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Dismiss.IsVisible = true;
        Dismiss.Click += (_, _) => Hide();
        Opened += (_, _) =>
        {
            _ = session.RefreshAsync(true);
            var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
            if (screen == null) return;
            var work = screen.WorkingArea;
            var size = PixelSize.FromSize(ClientSize, RenderScaling);
            Position = new PixelPoint(Math.Max(work.X, work.Right - size.Width - 12),
                work.Y > screen.Bounds.Y ? work.Y + 12 : Math.Max(work.Y, work.Bottom - size.Height - 12));
        };
        // With focus-follows-mouse, moving from the bar to the panel can briefly
        // focus the window underneath. Cancel dismissal when the pointer arrives.
        var dismissTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        dismissTimer.Tick += (_, _) =>
        {
            dismissTimer.Stop();
            if (IsVisible && !IsActive && OwnedWindows.Count == 0) Hide();
        };
        Activated += (_, _) => dismissTimer.Stop();
        Deactivated += (_, _) => { if (IsVisible) dismissTimer.Start(); };
        Closing += (_, e) =>
        {
            if (e.IsProgrammatic || e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            Hide();
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Q && e.KeyModifiers == KeyModifiers.Control) Close();
        else if (e.Key == Key.Escape && Dismiss.IsVisible) { Hide(); e.Handled = true; }
        else base.OnKeyDown(e);
    }

    public void Stop()
    {
        timer.Stop();
        session.Dispose();
    }

    void ShowNotice(string text)
    {
        Notice.Text = text;
        Notice.IsVisible = true;
    }

    async Task ListAccountsAsync()
    {
        listingAccounts = true;
        Accounts.IsEnabled = false;
        Notice.IsVisible = false;
        try
        {
            var accounts = await Tailscale.ReadAccountsAsync(session.Token);
            if (session.Token.IsCancellationRequested) return;
            var menu = new ContextMenu();
            foreach (var account in accounts)
            {
                var item = new MenuItem { Header = (account.Selected ? "✓ " : "") + account.Label, IsEnabled = !account.Selected };
                item.Click += async (_, _) =>
                {
                    var error = await session.SwitchAsync(account);
                    if (error != null) ShowNotice(error);
                };
                menu.Items.Add(item);
            }
            if (!IsVisible) return;
            if (accounts.Count > 0) menu.Open(Accounts);
            else ShowNotice("No saved accounts. Sign in with tailscale up.");
        }
        catch (Exception ex) when (ex is IOException or ProtocolException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            ShowNotice("Could not list accounts. Check tailscale switch --list and your Tailscale permissions.");
        }
        finally { listingAccounts = false; Accounts.IsEnabled = !session.Switching; }
    }

    void SaveFilters()
    {
        if (loading || session.Monitor.NetworkKey.Length == 0) return;
        var profile = settings.For(session.Monitor.NetworkKey);
        profile.Sort = Sort.SelectedItem as string ?? "Name";
        profile.ReportingOnly = Reporting.IsChecked == true;
        Save();
        RenderMachines();
    }

    void Save()
    {
        try { settings.Save(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice("Could not save settings. " + ex.Message);
        }
    }

    void RenderMachines()
    {
        if (loading || session.Token.IsCancellationRequested) return;
        var monitor = session.Monitor;
        var rows = session.Machines;
        int live = rows.Count(m => m.Status == "Live");
        Title = $"Tailwatch · {live} reporting";
        Network.Text = monitor.NetworkName.Length > 0 ? monitor.NetworkName : "Tailscale";
        Refresh.IsEnabled = !session.Switching;
        Accounts.IsEnabled = !session.Switching && !listingAccounts;
        Search.IsEnabled = Sort.IsEnabled = Reporting.IsEnabled = rows.Count > 0;
        var self = rows.FirstOrDefault(m => m.Peer.IsSelf);
        Address.Text = self == null || monitor.Error != null ? "Check your connection with tailscale status." :
            "Viewer IP   " + string.Join("   ·   ", self.Peer.Addresses);
        var shown = ViewerSession.Filter(rows, Search.Text ?? "", Reporting.IsChecked == true, Sort.SelectedItem as string ?? "Name").ToList();
        Summary.Text = monitor.Error ?? (shown.Count == 0 ? "No matching machines. Check the search and reporting filter." :
            $"{live} reporting   ·   {rows.Count(m => m.Peer.Online)} online   ·   {rows.Count} machines");

        // Keep expanded cards and pending port edits intact across polls.
        var present = rows.Select(m => m.Peer.Id).ToHashSet();
        foreach (var id in cards.Keys.Where(id => !present.Contains(id)).ToList()) cards.Remove(id);
        var visible = shown.Select(m => m.Peer.Id).ToHashSet();
        foreach (var card in Cards.Children.OfType<MachineCard>().Where(c => !visible.Contains(c.Id)).ToList())
            Cards.Children.Remove(card);
        for (int i = 0; i < shown.Count; i++)
        {
            var row = shown[i];
            if (!cards.TryGetValue(row.Peer.Id, out var card))
                cards[row.Peer.Id] = card = new(row, session, Save, ShowNotice);
            card.Update(row);
            if (i < Cards.Children.Count && Cards.Children[i] == card) continue;
            Cards.Children.Remove(card);
            Cards.Children.Insert(i, card);
        }
    }
}
