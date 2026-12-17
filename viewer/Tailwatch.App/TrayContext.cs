using System.Diagnostics;
using Microsoft.Win32;
using Tailwatch.Core;
namespace Tailwatch.App;
internal sealed class TrayContext : ApplicationContext
{
    readonly NotifyIcon icon;
    readonly Icon drawing;
    readonly TrayPanel panel=new();
    readonly System.Windows.Forms.Timer timer=new(){Interval=500};
    readonly EventWaitHandle show;
    readonly string settingsPath;
    readonly AppSettings settings;
    readonly TailwatchMonitor monitor;
    readonly ViewerSession session;
    bool ending,switching,disposed;
    int accountRequest;
    public TrayContext(EventWaitHandle show,LocalAgentSupervisor? localAgent=null,string? configurationPath=null)
    {
        settingsPath=configurationPath??Path.Combine(Log.Folder,"settings.json");
        this.show=show;settings=AppSettings.Load(settingsPath);
        session=new(settings,()=>panel.Visible,localAgent,Log.Write);
        monitor=session.Monitor;
        session.ProfileChanged+=profile=>{panel.SetSort(profile.Sort);panel.SetReportingOnly(profile.ReportingOnly);};
        session.Updated+=UpdatePanel;
        drawing=Theme.Icon();
        var menu=Theme.Menu();
        menu.Items.Add("Open",null,(_,_)=>Toggle(true));menu.Items.Add("Machines…",null,(_,_)=>OpenSettings());
        menu.Items.Add("Set up an agent…",null,(_,_)=>OpenSetup(null));
        menu.Items.Add("Downloads and updates…",null,(_,_)=>OpenDownloads());
        var startup=new ToolStripMenuItem("Start with Windows"){Checked=StartupEnabled(),CheckOnClick=true};
        startup.Click+=(_,_)=>{try{SetStartup(startup.Checked);}catch(Exception e){Log.Write(e.Message);startup.Checked=StartupEnabled();}};
        menu.Items.Add(startup);menu.Items.Add(new ToolStripSeparator());menu.Items.Add("Quit",null,(_,_)=>ExitThread());
        icon=new NotifyIcon{Icon=drawing,Text="Tailwatch · connecting",Visible=true,ContextMenuStrip=menu};
        icon.MouseClick+=(_,e)=>{if(e.Button==MouseButtons.Left)Toggle(!panel.Visible);};
        panel.RefreshRequested+=()=>{_=session.RefreshAsync(true);};
        panel.SettingsRequested+=OpenSettings;
        panel.OpenTailscaleRequested+=OpenTailscale;
        panel.SortChanged+=()=>{if(monitor.NetworkKey.Length>0){settings.For(monitor.NetworkKey).Sort=panel.SortValue;Save();}};
        panel.FilterChanged+=()=>{if(monitor.NetworkKey.Length>0){settings.For(monitor.NetworkKey).ReportingOnly=panel.ReportingOnly;Save();}};
        panel.AccountsRequested+=()=>_=LoadAccountsAsync();
        panel.AccountSwitchRequested+=account=>_=SwitchAccountAsync(account);
        timer.Tick+=async(_,_)=>{
            if(ending)return;
            if(show.WaitOne(0))Toggle(true);
            if(panel.Visible)UpdatePanel();
            await session.RefreshAsync();
        };
        timer.Start();session.Start();
    }
    void Save(){try{settings.Save(settingsPath);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){Log.Write("Could not save settings: "+e.Message);}}
    void Toggle(bool open)
    {
        if(ending)return;
        if(!open){panel.Hide();return;}
        UpdatePanel();panel.ShowNearTray();_=session.RefreshAsync(true);
    }
    void OpenSettings()
    {
        if(switching||ending)return;
        panel.Hide();using var dialog=new SettingsForm(monitor,Save,OpenSetup);dialog.ShowDialog();
        _=session.RefreshAsync(true);
    }
    void OpenSetup(string? machineId)
    {
        if(switching||ending)return;
        panel.Hide();using var dialog=new AgentSetupForm(monitor,machineId);dialog.ShowDialog();
    }
    void OpenDownloads()
    {
        try{using var process=Process.Start(new ProcessStartInfo(AgentSetup.Releases.AbsoluteUri){UseShellExecute=true});}
        catch(System.ComponentModel.Win32Exception){MessageBox.Show("Could not open your browser. Visit github.com/willherr72/Tailwatch/releases.","Tailwatch");}
    }
    void OpenTailscale()
    {
        var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Tailscale","tailscale-ipn.exe");
        try
        {
            if(!File.Exists(path))throw new FileNotFoundException("Install Tailscale for Windows to connect your machines.");
            using var process=Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
            panel.Hide();_=session.RefreshAsync(true);
        }
        catch(Exception e)when(e is IOException or System.ComponentModel.Win32Exception)
        {MessageBox.Show(panel,e.Message,"Could not open Tailscale",MessageBoxButtons.OK,MessageBoxIcon.Information);}
    }
    void UpdatePanel()
    {
        if(ending)return;
        var rows=session.Machines;
        panel.UpdateMachines(monitor.NetworkName,rows,monitor.Error);
        var live=rows.Count(m=>m.Status=="Live");
        icon.Text=$"Tailwatch · {live} reporting";
    }
    async Task LoadAccountsAsync()
    {
        if(ending)return;
        int request=++accountRequest;
        try
        {
            var accounts=await Tailscale.ReadAccountsAsync(session.Token);
            if(!ending&&request==accountRequest)panel.SetAccounts(accounts);
        }
        catch(OperationCanceledException)when(session.Token.IsCancellationRequested){}
        catch(Exception e)when(e is IOException or ProtocolException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if(!ending&&request==accountRequest)panel.SetAccounts(null,"Accounts unavailable. Open Tailscale below.");
        }
    }
    async Task SwitchAccountAsync(TailscaleAccount account)
    {
        if(switching||ending||account.Selected)return;
        switching=true;accountRequest++;
        panel.SetSwitching(account.Tailnet.Length>0?account.Tailnet:account.Nickname);
        var failure=await session.SwitchAsync(account);
        switching=false;
        if(ending)return;
        panel.SetSwitching(null);UpdatePanel();
        if(failure!=null)MessageBox.Show(panel,failure,"Could not switch tailnet",MessageBoxButtons.OK,MessageBoxIcon.Information);
    }
    static bool StartupEnabled()
    {
        using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return key?.GetValue("Tailwatch")!=null;
    }
    static void SetStartup(bool enabled)
    {
        using var key=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if(enabled)key.SetValue("Tailwatch","\""+Environment.ProcessPath+"\"");
        else key.DeleteValue("Tailwatch",false);
    }
    protected override void ExitThreadCore()
    {
        if(!ending){EndLifetime();Save();}
        base.ExitThreadCore();
    }
    void EndLifetime()
    {
        if(ending)return;
        ending=true;timer.Stop();icon.Visible=false;session.Dispose();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing&&!disposed)
        {
            disposed=true;EndLifetime();timer.Dispose();
            icon.ContextMenuStrip?.Dispose();icon.Dispose();drawing.Dispose();panel.Dispose();
        }
        base.Dispose(disposing);
    }
}
