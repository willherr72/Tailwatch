using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Tailwatch.Core;

namespace Tailwatch.Linux;

internal sealed class SetupWindow : Window
{
    public SetupWindow(ViewerSession session, Peer peer)
    {
        Title = "Agent setup · " + peer.Name;
        Width = 540;
        Height = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var monitor = session.Monitor;
        var key = monitor.NetworkKey;
        var self = monitor.Machines.First(m => m.Peer.IsSelf).Peer;
        var platform = new ComboBox
        {
            ItemsSource = new[] { "Windows x64", "Linux x64", "Apple silicon" },
            SelectedIndex = peer.Os.ToLowerInvariant() switch { "linux" => 1, "macos" or "darwin" => 2, _ => 0 }
        };
        var update = new CheckBox { Content = "Update an existing agent" };
        var guidance = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var download = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightSkyBlue };
        var command = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var copy = new Button { Content = "Copy command" };
        Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 12,
            Children = { platform, update, guidance, download, command, copy }
        } };

        bool Matches(string network, Peer? viewer) => network == key && viewer != null && self.Addresses.SequenceEqual(viewer.Addresses);
        void Validate()
        {
            if (monitor.Error != null || !Matches(monitor.NetworkKey, monitor.Machines.FirstOrDefault(m => m.Peer.IsSelf)?.Peer))
                Close();
        }
        void Render()
        {
            var instructions = AgentSetup.Create((AgentPlatform)platform.SelectedIndex, self.Addresses, monitor.GetPort(peer.Id), update.IsChecked == true);
            guidance.Text = instructions.Guidance;
            download.Text = instructions.Download.AbsoluteUri;
            command.Text = instructions.Command;
            copy.IsEnabled = instructions.Command.Length != 0;
            copy.Content = "Copy command";
        }
        platform.SelectionChanged += (_, _) => Render();
        update.IsCheckedChanged += (_, _) => Render();
        bool closed = false;
        copy.Click += async (_, _) =>
        {
            copy.IsEnabled = false;
            try
            {
                var directory = await Tailscale.ReadAsync(session.Token);
                if (closed) return;
                if (monitor.Error != null || !Matches(directory.Key, directory.Self) || monitor.NetworkKey != key)
                {
                    Close();
                    return;
                }
                if (Clipboard == null) throw new InvalidOperationException();
                await Clipboard.SetTextAsync(command.Text);
                copy.Content = "Copied";
            }
            catch (Exception ex) when (ex is IOException or ProtocolException or OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                copy.Content = "Could not verify or copy. Retry";
            }
            finally { copy.IsEnabled = !string.IsNullOrEmpty(command.Text); }
        };
        session.Updated += Validate;
        Closed += (_, _) => { closed = true; session.Updated -= Validate; };
        Render();
    }
}
