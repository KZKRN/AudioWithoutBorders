using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Text.Json;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

namespace AWB;

internal class Preferences
{
    public bool Host {get;set;}=true;
    public bool Auto {get;set;}=true;
    public bool Active {get;set;}
    public string Address {get;set;}="";
    public string Remote {get;set;}="";
    public string Local {get;set;}="";
    public byte[] Identity {get;set;}=[];
    public string Output {get;set;}="";
    public string Capture {get;set;}="";
    public int Delay {get;set;}=1;
    static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AudioWithoutBorders");
    static readonly string FileName=Path.Combine(Folder,"settings.dat");
    public static Preferences Load()=>File.Exists(FileName)?JsonSerializer.Deserialize<Preferences>(
        ProtectedData.Unprotect(File.ReadAllBytes(FileName),null,DataProtectionScope.CurrentUser))!:new();
    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(FileName+".tmp",ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this),null,DataProtectionScope.CurrentUser));
        File.Move(FileName+".tmp",FileName,true);
    }
}

public partial class Main:Window
{
    [STAThread]
    public static int MainEntry(string[] args)
    {
        using var mutex=new Mutex(true,args.Contains("--check")?null:"Local\\AudioWithoutBordersDesktop",out bool first);
        if(!first) return 2;
        try
        {
            var app=new Application();
            var window=new Main(args.Contains("--check"));
            return app.Run(window);
        }
        catch(Exception error)
        {
            if(args.Contains("--check")) Console.Error.WriteLine(error);
            else MessageBox.Show(error.Message,"AWB");
            return 1;
        }
    }

    readonly Preferences prefs;
    X509Certificate2 cert=null!;
    readonly CancellationTokenSource shutdown=new();
    CancellationTokenSource? session;
    Room room=new();
    Audio engine=new();
    readonly Forms.NotifyIcon tray=new(){Text="Audio Without Borders"};
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    bool hosting;
    readonly List<Action> meters=[];
    Track[] displayed=[];
    record Nearby(string Pin,string Name,string IP)
    {
        public override string ToString()=>Name+"   "+IP;
    }
    public Main(bool check)
    {
        InitializeComponent();
        var iconUri=new Uri("pack://application:,,,/AWB.ico");
        Icon=System.Windows.Media.Imaging.BitmapFrame.Create(iconUri);
        tray.Icon=new System.Drawing.Icon(Application.GetResourceStream(iconUri).Stream,32,32);
        Deactivated+=(_,_)=>HideKey();
        prefs=check?new():Preferences.Load();
        if(prefs.Identity.Length==0) NewIdentity();
        else cert=X509CertificateLoader.LoadPkcs12(prefs.Identity,"",X509KeyStorageFlags.UserKeySet);
        Auto.IsChecked=prefs.Auto;
        Buffer.SelectedIndex=prefs.Delay;
        IP.Text=prefs.Address;
        Client.IsChecked=!prefs.Host;
        using(var key=Registry.CurrentUser.OpenSubKey(RunKey)) Boot.IsChecked=key?.GetValue("AudioWithoutBorders")!=null;
        Boot.Click+=(_,_)=>Guard(()=>{
            using var key=Registry.CurrentUser.CreateSubKey(RunKey);
            if(Boot.IsChecked==true) key.SetValue("AudioWithoutBorders",$"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("AudioWithoutBorders",false);
        });
        Host.Checked+=(_,_)=>Mode();
        Client.Checked+=(_,_)=>Mode();
        Mode();
        Devices.DropDownOpened+=(_,_)=>Fill();
        Devices.SelectionChanged+=(_,_)=>{
            if(Devices.SelectedItem is Endpoint device)
            {
                engine.Selected=device.Id;
                if(hosting) prefs.Output=device.Id;else prefs.Capture=device.Id;
            }
        };
        Auto.Click+=(_,_)=>room.Retry=Auto.IsChecked==true;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(200)};
        timer.Tick+=(_,_)=>Refresh();
        timer.Start();
        if(check)
        {
            ContentRendered+=(_,_)=>{
                if(Masked.Password!=prefs.Local || KeyBox.Text!="") throw new InvalidOperationException();
                ToggleKey(this,new());
                if(KeyBox.Text!=prefs.Local) throw new InvalidOperationException();
                HideKey();
                Client.IsChecked=true;
                Masked.Password="test";
                ToggleKey(this,new());
                KeyBox.Text+="2";
                HideKey();
                if(Masked.Password!="test2" || KeyBox.Text!="") throw new InvalidOperationException();
                Close();
            };
            return;
        }
        tray.ContextMenuStrip=new();
        tray.ContextMenuStrip.Items.Add("打开",null,(_,_)=>Restore());
        tray.ContextMenuStrip.Items.Add("退出",null,(_,_)=>Close());
        tray.DoubleClick+=(_,_)=>Restore();
        tray.Visible=true;
        Closed+=(_,_)=>{
            Save();
            shutdown.Cancel();
            session?.Cancel();
            tray.Dispose();
        };
        _=Task.Run(()=>Discovery.Listen((pin,name,address)=>Dispatcher.InvokeAsync(()=>{
            if(!Found.Items.Cast<Nearby>().Any(entry=>entry.IP==address && entry.Pin==pin) && Found.Items.Count<100)
                Found.Items.Add(new Nearby(pin,name,address));
            if(!hosting && CurrentKey.StartsWith(pin,StringComparison.Ordinal) && room.Rtt<0 && Auto.IsChecked==true)
                room.Address=IP.Text=address;
        }),shutdown.Token));
        if(prefs.Auto && prefs.Active) Loaded+=(_,_)=>Toggle(this,new());
    }
    void Guard(Action action)
    {
        try{action();}catch(Exception error){Error.Text=error.Message;}
    }
    void NewIdentity()
    {
        cert?.Dispose();
        cert=Pair.Create();
        prefs.Identity=cert.Export(X509ContentType.Pfx,"");
        prefs.Local=Pair.Code(cert);
    }
    void Rotate(object sender,RoutedEventArgs args)
    {
        NewIdentity();
        HideKey();
        Masked.Password=prefs.Local;
        Save();
    }
    void Restore(){Show();WindowState=WindowState.Normal;Activate();}
    void ToTray(object sender,RoutedEventArgs args)=>Hide();
    void Pick(object sender,SelectionChangedEventArgs args)
    {
        if(Found.SelectedItem is Nearby entry) IP.Text=entry.IP;
    }
    string CurrentKey=>KeyBox.Visibility==Visibility.Visible?KeyBox.Text:Masked.Password;
    void CopyKey(object sender,RoutedEventArgs args)=>Guard(()=>Clipboard.SetText(CurrentKey));
    void HideKey()
    {
        if(KeyBox.Visibility!=Visibility.Visible) return;
        Masked.Password=KeyBox.Text;
        KeyBox.Clear();
        KeyBox.Visibility=Visibility.Collapsed;
        Masked.Visibility=Visibility.Visible;
        Reveal.Content="显示";
    }
    void ToggleKey(object sender,RoutedEventArgs args)
    {
        if(KeyBox.Visibility==Visibility.Visible){HideKey();return;}
        KeyBox.Text=Masked.Password;
        Masked.Visibility=Visibility.Collapsed;
        KeyBox.Visibility=Visibility.Visible;
        Reveal.Content="隐藏";
    }
    void Save()=>Guard(()=>{
        prefs.Host=hosting;
        prefs.Auto=Auto.IsChecked==true;
        prefs.Delay=Buffer.SelectedIndex;
        prefs.Address=IP.Text;
        if(!hosting) prefs.Remote=CurrentKey.Trim();
        prefs.Save();
    });
    void Fill()=>Guard(()=>{
        var devices=Audio.List().ToList();
        var id=hosting?prefs.Output:prefs.Capture;
        if(devices.All(device=>device.Id!=id)) devices.Add(new(id,"已选设备离线 · 等待恢复"));
        Devices.ItemsSource=devices;
        Devices.SelectedItem=devices.First(device=>device.Id==id);
    });
    void Mode()
    {
        HideKey();
        if(!hosting) prefs.Remote=CurrentKey.Trim();
        hosting=Host.IsChecked==true;
        KeyBox.IsReadOnly=hosting;
        Masked.IsEnabled=!hosting;
        Masked.Password=hosting?prefs.Local:prefs.Remote;
        Search.Visibility=hosting?Visibility.Collapsed:Visibility.Visible;
        Reset.Visibility=Copy.Visibility=hosting?Visibility.Visible:Visibility.Collapsed;
        Start.Content=hosting?"创建房间":"连接主机";
        DeviceLabel.Text=hosting?"播放设备":"采集设备";
        Buffer.IsEnabled=hosting;
        Channels.Text=hosting?"设备混音":"发送状态";
        Empty.Text=hosting?"从机连接后，可在这里单独调节音量和静音。":"连接后将发送本机的系统声音。";
        Hint.Text=hosting?"本机 IP   "+string.Join("   /   ",Discovery.Addresses())+"    ·    仅向可信设备分享密钥":"正在搜索附近的主机。选择主机或填写 IPv4，再粘贴完整密钥。";
        Fill();
    }
    async void Toggle(object sender,RoutedEventArgs args)
    {
        if(session!=null)
        {
            prefs.Active=false;
            Start.IsEnabled=false;
            session.Cancel();
            return;
        }
        Save();
        if(!hosting && (prefs.Remote.Length!=36 || !IPAddress.TryParse(prefs.Address,out var ip) || ip.AddressFamily!=AddressFamily.InterNetwork))
        {Error.Text="请选择主机或输入 IPv4，并填写 36 位配对密钥。";return;}
        Roles.IsEnabled=Reset.IsEnabled=Search.IsEnabled=Buffer.IsEnabled=false;
        HideKey();
        Masked.IsEnabled=false;
        KeyBox.IsReadOnly=true;
        Start.Content=hosting?"关闭房间":"断开连接";
        prefs.Active=true;
        Save();
        Error.Text="";
        room=new(){Address=prefs.Address,Retry=prefs.Auto,Baseline=new[]{2,3,5,8}[prefs.Delay]};
        engine=new(){Selected=hosting?prefs.Output:prefs.Capture};
        using var scope=session=new();
        var token=scope.Token;
        try
        {
            await Task.Run(async ()=>{
                if(!hosting)
                    await room.Join(prefs.Remote,Environment.MachineName,(sender,stop)=>engine.Run(room,sender,stop),token);
                else
                {
                    var play=engine.Run(room,null,token);
                    try {await room.Host(cert,prefs.Local,token);}
                    finally{scope.Cancel();await play.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
                }
            });
        }
        catch(OperationCanceledException){}
        catch(Exception error){Error.Text=error.Message;}
        finally
        {
            if(!shutdown.IsCancellationRequested)
            {
                if(!hosting && !room.Retry) prefs.Active=false;
                session=null;
                Roles.IsEnabled=Reset.IsEnabled=Search.IsEnabled=Start.IsEnabled=true;
                State.Text="待连接";
                Stats.Text="";
                BuildRows([]);
                if(!hosting && room.Network!="") Error.Text=room.Network;
                Mode();
                Save();
            }
        }
    }
    void BuildRows(Track[] tracks)
    {
        displayed=tracks;
        Rows.Children.Clear();
        meters.Clear();
        Empty.Visibility=tracks.Length==0?Visibility.Visible:Visibility.Collapsed;
        foreach(var track in tracks)
        {
            var row=new DockPanel{Margin=new(0,4,0,6)};
            var details=new StackPanel{Width=326};
            details.Children.Add(new TextBlock{Text=track.Name+"   ·   在线",FontWeight=FontWeights.Bold});
            var readout=new TextBlock{FontSize=12};
            details.Children.Add(readout);
            row.Children.Add(details);
            var cut=new Button{Content="断开",Margin=new(8,0,0,0)};
            cut.Click+=(_,_)=>{track.Dismissed=true;cut.IsEnabled=false;};
            DockPanel.SetDock(cut,Dock.Right);
            row.Children.Add(cut);
            var mute=new Button{Content=track.Gain.Muted?"恢复":"静音"};
            mute.Click+=(_,_)=>{track.Gain.Muted=!track.Gain.Muted;mute.Content=track.Gain.Muted?"恢复":"静音";};
            DockPanel.SetDock(mute,Dock.Right);
            row.Children.Add(mute);
            var level=new ProgressBar{Height=5,Maximum=1};
            details.Children.Add(level);
            var slider=new Slider{Maximum=1,Value=track.Gain.Volume,Margin=new(12,0,12,0),VerticalAlignment=VerticalAlignment.Center};
            slider.ValueChanged+=(_,_)=>track.Gain.Volume=(float)slider.Value;
            row.Children.Add(slider);
            Rows.Children.Add(row);
            meters.Add(()=>{
                level.Value=track.Peak;
                readout.Text=$"RTT {track.Rtt} ms   丢包 {track.Missing*100.0/Math.Max(1,track.Played):F2}%   缓冲 {track.Depth*5}/{track.Target*5} ms   {slider.Value:P0}";
                readout.ToolTip=$"收到 {track.Received} 包，跳过积压 {track.Overflows} 次";
            });
        }
    }
    void Refresh()
    {
        if(session==null) return;
        State.Text=room.Status;
        if(displayed!=room.Mix.Inputs) BuildRows(room.Mix.Inputs);
        foreach(var refresh in meters) refresh();
        if(!hosting)
        {
            Empty.Text=$"{Environment.MachineName}   ·   已发送 {room.Sent} 包    峰值 {engine.Peak:P0}";
            engine.Peak*=.65f;
        }
        Stats.Text=(hosting?$"{displayed.Length} 台在线   ·   UDP 5 ms / 包":$"网络 RTT {(room.Rtt<0?"—":room.Rtt)} ms")+"   ·   "+engine.Info;
        Error.Text=(room.Network+" "+engine.Fault).Trim();
    }
}
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)=>AWB.Main.MainEntry(args);
}
