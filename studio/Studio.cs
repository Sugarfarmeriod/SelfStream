using System;
using System.IO;
using System.Text;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Forms.Integration;
using System.Linq;
using System.Collections.Generic;
using System.ComponentModel;
using System.Media;
using Forms=System.Windows.Forms;
using Brush=System.Windows.Media.Brush;
using Path=System.IO.Path;

internal class Studio {
    static readonly EventWaitHandle wake=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\SelfStreamPortable.ShowChat");
    void OpenChat(){
        if(win.WindowState==WindowState.Minimized)win.WindowState=WindowState.Normal;
        win.Activate();
        if(reply.IsEnabled){reply.Focus();Keyboard.Focus(reply);}
    }
    static Brush Color(string hex){return (Brush)new BrushConverter().ConvertFromString(hex);}
    static Brush Frozen(string hex){var b=Color(hex);b.Freeze();return b;}
    static string Cache(){
        var file=Assembly.GetExecutingAssembly().Location;
        string hash;
        using(var sha=SHA256.Create())using(var f=File.OpenRead(file))hash=BitConverter.ToString(sha.ComputeHash(f)).Replace("-","").Substring(0,16);
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SelfStreamPortable","Runtime",hash);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir,"SelfStream.exe");
    }
    internal static void CopyInvite(string link){
        var data=new Forms.DataObject();
        data.SetText(link);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing",false,new MemoryStream(new byte[4]));
        data.SetData("CanIncludeInClipboardHistory",false,new MemoryStream(new byte[4]));
        data.SetData("CanUploadToCloudClipboard",false,new MemoryStream(new byte[4]));
        Forms.Clipboard.SetDataObject(data,true,10,100);
        if(Forms.Clipboard.GetText()!=link)throw new IOException();
    }
    [STAThread] static int Main(string[] args){
        if(args.Length==1&&(args[0]=="--copy-view"||args[0]=="--copy-chat")){
            try{
                Room.Ensure();
                var link=Room.Invite();
                CopyInvite(args[0]=="--copy-chat"?link.Replace("/private#","/private?chat#"):link);
                return 0;
            }catch{MessageBox.Show("加密链接尚未就绪，请确认旧直播已结束，并重新打开主播端。","SelfStream");return 1;}
        }
        try{
            var mode=args.Length==1&&(args[0]=="--5M"||args[0]=="--9M"||args[0]=="--6M"||args[0]=="--2K")?args[0]:"";
            var exe=Assembly.GetExecutingAssembly().Location;
            string runtime=Cache();
            if(!String.Equals(exe,runtime,StringComparison.OrdinalIgnoreCase)){
                var helper=Path.Combine(Engine.Root(),"bin","64bit","obs-amf-test.exe");
                if(!File.Exists(helper))throw new InvalidOperationException("OBS 中找不到 AMD 编码器检测工具。");
                using(var gate=new Mutex(false,@"Local\SelfStreamPortable.Controller")){
                    if(!gate.WaitOne(0)){wake.Set();return 0;}
                    try{
                        File.Copy(exe,runtime,true);
                        File.Copy(helper,Path.Combine(Path.GetDirectoryName(runtime),"obs-amf-test.exe"),true);
                    }finally{gate.ReleaseMutex();}
                }
                Process.Start(new ProcessStartInfo(runtime,mode){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(runtime)});
                return 0;
            }
            using(var gate=new Mutex(false,@"Local\SelfStreamPortable.Controller")){
                if(!gate.WaitOne(0)){wake.Set();return 0;}
                if(!File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SelfStreamPortable","connection.json"))){
                    MessageBox.Show("尚未配置本机连接。请先完成 SelfStream 本地配置。","SelfStream");return 1;
                }
                var app=new Application();
                var studio=new Studio();
                if(mode!="")studio.SelectQuality(mode=="--5M"?"1080p5":mode=="--9M"?"1080p9":mode=="--2K"?"1440p12":"1080p6",false);
                try{app.Run(studio.win);}finally{studio.Shutdown();gate.ReleaseMutex();}
            }
            return 0;
        }catch(Exception e){
            MessageBox.Show("无法启动主播端。请检查 OBS Studio 33、.NET Framework 4.8 和本地运行目录。\n"+e.GetType().Name,"SelfStream");
            return 1;
        }
    }
    readonly Window win;
    readonly Engine engine=new Engine();
    readonly Room room=new Room();
    readonly DispatcherTimer tick=new DispatcherTimer();
    readonly DispatcherTimer resizeTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(55)};
    readonly Stopwatch clock=new Stopwatch();
    System.Windows.Media.Imaging.BitmapSource frostCache;
    Brush bakedBackdrop;
    readonly List<Action> lensUpdaters=new List<Action>();
    readonly List<Tuple<Border,Brush>> glassCards=new List<Tuple<Border,Brush>>();
    static readonly Brush dragBg=Frozen("#0C1930"),dragCard=Frozen("#172844");
    bool resizing,dragHadCanvas;
    readonly Forms.Panel panel=new Forms.Panel();
    readonly WindowsFormsHost canvas;
    readonly ComboBox sources,inputs,outputs,quality;
    readonly Button live;
    readonly CheckBox sound,mic,hdr,pingShow,pingSound;
    readonly TextBox reply;
    QualityPreset activeQuality=Engine.Presets[2];
    bool windowMode=true,started,stopping,closed,loaded,stable,quitting;
    Window pingOverlay;
    Canvas pingCanvas;
    static readonly byte[] chimeLook=BuildChime(false),chimeAlert=BuildChime(true);
    int unread;
    readonly Forms.NotifyIcon tray=new Forms.NotifyIcon();
    int waitTicks,validTicks,monitorMethod=2;
    ulong lastBytes;
    long sampleTime;
    DateTime lastSend=DateTime.MinValue;
    string problem;
    T Get<T>(string name) where T:class {return (T)win.FindName(name);}
    TextBlock Text(string name){return Get<TextBlock>(name);}
    Button Btn(string name){return Get<Button>(name);}
    void Info(string text){Text("Status").Text=text; Text("Status").ToolTip=text;}
    void Fail(Exception e){
        Info(e is InvalidOperationException?e.Message:"操作失败，请检查 OBS 33 和 SelfStream 配置 · "+e.GetType().Name);
    }
    Studio(){
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Studio.xaml"))win=(Window)XamlReader.Load(stream);
        try{
            using(var iconStream=Assembly.GetExecutingAssembly().GetManifestResourceStream("app.png")){
                if(iconStream!=null){
                    var bmp=new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();bmp.StreamSource=iconStream;bmp.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;bmp.EndInit();bmp.Freeze();
                    win.Icon=bmp;
                    var img=Get<Image>("LogoImg");if(img!=null)img.Source=bmp;
                }
            }
        }catch{}
        canvas=Get<WindowsFormsHost>("CanvasHost");sources=Get<ComboBox>("Sources");
        inputs=Get<ComboBox>("Inputs");outputs=Get<ComboBox>("Outputs");quality=Get<ComboBox>("Quality");
        quality.ItemsSource=Engine.Presets;
        SelectQuality(prefs.Quality,false);
        quality.SelectionChanged+=delegate{
            if(restoring||started)return;
            var preset=quality.SelectedItem as QualityPreset;
            if(preset==null)return;
            ApplyQuality(preset,true);
        };
        Btn("DeviceSettings").Click+=delegate{try{Process.Start(new ProcessStartInfo("ms-settings:sound"){UseShellExecute=true});}catch{Info("请在 Windows 设置中打开系统 → 声音");}};
        hdr=Get<CheckBox>("Hdr");
        pingShow=Get<CheckBox>("PingShow");
        pingSound=Get<CheckBox>("PingSound");
        var faceMute=Get<CheckBox>("FaceMute");
        var presenceSound=Get<CheckBox>("PresenceSound");
        presenceSound.IsChecked=prefs.PresenceSound;
        presenceSound.Click+=delegate{prefs.PresenceSound=presenceSound.IsChecked==true;SavePrefs();};
        faceMute.IsChecked=!(prefs.FaceSound??prefs.PingSound);
        faceMute.Click+=delegate{prefs.FaceSound=faceMute.IsChecked!=true;SavePrefs();};
        var popup=Get<CheckBox>("ChatPopup");
        popup.IsChecked=prefs.ChatPopup;
        popup.Click+=delegate{prefs.ChatPopup=popup.IsChecked==true;SavePrefs();};
        restoring=true;
        try{
            hdr.IsChecked=prefs.Hdr;
            if(pingShow!=null)pingShow.IsChecked=prefs.PingShow;
            if(pingSound!=null)pingSound.IsChecked=!prefs.PingSound;
        }finally{restoring=false;}
        hdr.Click+=delegate{prefs.Hdr=hdr.IsChecked==true;SavePrefs();if(!started&&engine.Current!=null)Select();};
        if(pingShow!=null)pingShow.Click+=delegate{prefs.PingShow=pingShow.IsChecked==true;SavePrefs();};
        if(pingSound!=null)pingSound.Click+=delegate{if(!prefs.FaceSound.HasValue)prefs.FaceSound=prefs.PingSound;prefs.PingSound=pingSound.IsChecked!=true;SavePrefs();};
        live=Btn("Live");sound=Get<CheckBox>("Sound");mic=Get<CheckBox>("Mic");reply=Get<TextBox>("Reply");
        var volume=Get<Slider>("MicVolume");
        volume.ValueChanged+=delegate{
            engine.SetMicPercent(volume.Value);
            if(!restoring){prefs.Volume=(int)volume.Value;SavePrefs();}
            Text("MicPercent").Text=volume.Value.ToString("0")+"%";
            AudioStatus();
        };
        Btn("ResetGain").Click+=delegate{volume.Value=100;};
        panel.BackColor=System.Drawing.Color.Black;canvas.Child=panel;
        resizeTimer.Tick+=delegate{
            resizeTimer.Stop();
            if(loaded&&!resizing&&canvas.Visibility==Visibility.Visible)engine.Resize(panel.ClientSize.Width,panel.ClientSize.Height);
            foreach(var u in lensUpdaters)u();
        };
        panel.Resize+=delegate{if(loaded&&!resizing&&canvas.Visibility==Visibility.Visible){resizeTimer.Stop();resizeTimer.Start();}};
        Get<Grid>("Surface").SizeChanged+=delegate{if(canvas.Visibility==Visibility.Visible)Fit();};
        win.SourceInitialized+=delegate{
            var src=HwndSource.FromHwnd(new WindowInteropHelper(win).Handle);
            if(src!=null){
                // Bypass .NET 4.8 WPF D3D9Ex swapchain stall during resize on modern GPUs / 4K HDR displays (OBS D3D11 preview stays hardware-accelerated).
                if(src.CompositionTarget!=null)src.CompositionTarget.RenderMode=RenderMode.SoftwareOnly;
                src.AddHook(delegate(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,ref bool handled){
                    // Engage lightweight drag proxy ONLY on WM_SIZING (0x0214), so dragging title bar to move keeps full glass & live preview.
                    if(msg==0x0214&&!resizing){resizing=true;resizeTimer.Stop();SetDragProxy(true);}
                    else if(msg==0x0232&&resizing){resizing=false;SetDragProxy(false);}
                    return IntPtr.Zero;
                });
            }
        };
        win.SizeChanged+=delegate{if(!resizing){resizeTimer.Stop();resizeTimer.Start();}};
        Btn("Windows").Click+=delegate{Mode(true,true);};
        Btn("Screens").Click+=delegate{Mode(false,true);};
        Btn("Refresh").Click+=delegate{Mode(windowMode,false);};
        Btn("Apply").Click+=delegate{Select();};
        Btn("Clear").Click+=delegate{Clear();};
        sources.SelectionChanged+=delegate{if(loaded&&!started&&engine.Current!=null&&sources.SelectedItem!=engine.Current)Clear();};
        outputs.SelectionChanged+=delegate{
            if(restoring||Device(outputs)==null)return;
            sound.IsEnabled=true;
            if(engine.Current!=null&&sound.IsChecked==true)UpdatePlayback();
            RememberSound();AudioStatus();
        };
        inputs.SelectionChanged+=delegate{
            if(restoring||Device(inputs)==null)return;
            mic.IsEnabled=true;
            if(engine.MicOn){
                engine.SetMic(false);
                try{engine.SetMic(true,Device(inputs));}
                catch(Exception ex){mic.IsChecked=false;Fail(ex);}
                AudioStatus();
            }
            RememberMic();AudioStatus();
        };
        sound.Click+=delegate{
            UpdatePlayback();RememberSound();
        };
        mic.Click+=delegate{
            try{if(engine.Ready||mic.IsChecked!=true)engine.SetMic(mic.IsChecked==true,Device(inputs));RememberMic();}
            catch(Exception ex){mic.IsChecked=false;Fail(ex);}
            AudioStatus();
        };
        live.Click+=delegate{if(started)Stop(null);else Start();};
        Btn("PreviewWeb").Click+=async delegate{
            Btn("PreviewWeb").IsEnabled=false;
            try{
                if(!room.Online)throw new IOException();
                var link=await Task.Run(()=>Room.PreviewInvite());
                Process.Start(new ProcessStartInfo(link){UseShellExecute=true});
                Info("已用「自测预览」独立身份在浏览器打开，不会串朋友昵称");
            }catch{Info("无法打开自测预览，请确认加密连接已就绪");}
            finally{Btn("PreviewWeb").IsEnabled=true;}
        };
        Btn("Copy").Click+=async delegate{
            Btn("Copy").IsEnabled=false;
            try{
                if(!room.Online)throw new IOException();
                var link=await Task.Run(()=>Room.Invite());
                CopyInvite(link);
                Btn("Copy").Content="已复制";
                await Task.Delay(1700);Btn("Copy").Content="复制观看链接";
            }catch{Info("复制失败，请检查加密连接和剪贴板");}
            finally{Btn("Copy").IsEnabled=true;}
        };
        Btn("Send").Click+=async delegate{await Reply();};
        reply.KeyDown+=async delegate(object sender,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;await Reply();}};
        room.State=delegate(string s){Text("ChatState").Text=s;reply.IsEnabled=Btn("Send").IsEnabled=room.Online;if(!room.Online){Text("People").Text="离线";ShowPeers(null);}};
        room.Count=n=>Text("People").Text=n+" 位观众";
        room.Peers=ShowPeers;
        room.Reset=delegate{var lines=Get<StackPanel>("Messages");lines.Children.Clear();lines.Children.Add(new TextBlock{Text="最近 120 条 · 每个客户端独立身份 · 停播后也可聊天",Foreground=Color("#B8CBE4"),FontSize=12,Margin=new Thickness(2,2,2,6)});};
        room.OnMessage=ShowMessage;
        room.OnPing=ShowPing;
        win.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.L && Keyboard.Modifiers==ModifierKeys.Control && reply.IsEnabled){e.Handled=true;reply.Focus();Keyboard.Focus(reply);}};
        win.ContentRendered+=OnReady;
        win.Closing+=Closing;
        tray.Icon=System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        tray.Text="SelfStream · 双击打开主播聊天";
        tray.Visible=true;
        tray.DoubleClick+=delegate{OpenChat();};
        tray.BalloonTipClicked+=delegate{OpenChat();};
        win.Activated+=delegate{unread=0;UpdateTitle();tray.Text="SelfStream · 双击打开主播聊天";};
        win.StateChanged+=delegate{
            if(engine.display!=IntPtr.Zero)Native.obs_display_set_enabled(engine.display,(byte)(win.WindowState==WindowState.Minimized?0:1));
        };
        tick.Interval=TimeSpan.FromMilliseconds(250);tick.Tick+=Tick;
        if(SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast){
            foreach(string name in new[]{"PreviewWeb","Copy","Apply","Refresh","Clear","Live","Send","Windows","Screens","DeviceSettings","ResetGain"}){
                var button=Btn(name);
                if(button==null)continue;
                button.MouseMove+=delegate(object sender,MouseEventArgs e){
                    var b=(Button)sender;
                    var shine=(Border)b.Template.FindName("shine",b);
                    var pt=e.GetPosition(b);
                    var center=new Point(pt.X/Math.Max(1,b.ActualWidth),pt.Y/Math.Max(1,b.ActualHeight));
                    if(shine!=null)shine.Background=new RadialGradientBrush(System.Windows.Media.Color.FromArgb(125,226,254,255),System.Windows.Media.Color.FromArgb(0,152,216,255)){Center=center,GradientOrigin=center,RadiusX=.72,RadiusY=1.15};
                };
                button.MouseLeave+=delegate(object sender,MouseEventArgs e){var b=(Button)sender;var shine=(Border)b.Template.FindName("shine",b);if(shine!=null)shine.ClearValue(Border.BackgroundProperty);};
            }
        }
    }
    void UpdateTitle(){
        win.Title="SelfStream · "+activeQuality.Short;
        if(!started)Text("Stats").Text=activeQuality.Short+"  ·  AMD  ·  AAC 192 kbps";
    }
    void SelectQuality(string id,bool save){
        var preset=Engine.Presets.FirstOrDefault(x=>x.Id==id)??Engine.Presets[2];
        restoring=true;
        try{quality.SelectedItem=preset;}finally{restoring=false;}
        ApplyQuality(preset,save);
    }
    void ApplyQuality(QualityPreset preset,bool save){
        var previous=activeQuality;
        try{
            engine.SetQuality(preset.Width,preset.Height,preset.Kbps);
            activeQuality=preset;
            if(save){prefs.Quality=preset.Id;SavePrefs();}
            UpdateTitle();
            if(loaded)Info("画质已切换为 "+preset.Label+(preset.Height>=1440?" · 2K 高清需要更高上行带宽":""));
        }catch(Exception ex){
            restoring=true;
            try{quality.SelectedItem=previous;}finally{restoring=false;}
            Fail(ex);
        }
    }
    async void OnReady(object o,EventArgs e){
        win.ContentRendered-=OnReady;
        // The controller is excluded from monitor capture before an entire display can be selected.
        Btn("Copy").ToolTip="复制端到端加密分享链接（每个打开的客户端保持独立昵称与身份）";
        var chat=room.Connect();
        Lens(Get<Border>("HeaderGlass"),"IceSoft");
        Lens(Get<Border>("SourceGlass"),"Ice");
        Lens(Get<Border>("ChatGlass"),"Ice");
        Lens(Get<Border>("FooterGlass"),"IceSoft");
        try{
            engine.Init();Fit();
            engine.Preview(panel.Handle,Math.Max(1,panel.Width),Math.Max(1,panel.Height));
            loaded=true;Mode(prefs.WindowMode,false);tick.Start();
        }catch(Exception ex){Fail(ex);foreach(var id in new[]{"Windows","Screens","Apply","Refresh","Live"})Btn(id).IsEnabled=false;}
        await chat;
    }
    System.Windows.Media.Imaging.BitmapSource BakeFrost(){
        if(frostCache!=null)return frostCache;
        var backdrop=Get<Grid>("Backdrop");
        // Bake the static aurora backdrop ONCE into a frozen texture so resize draws a single GPU quad instead of 4 huge radial gradients.
        const int bgW=768,bgH=480,tw=384,th=240,pad=24;
        double bw=Math.Max(1,backdrop.ActualWidth),bh=Math.Max(1,backdrop.ActualHeight);
        var dv=new DrawingVisual();
        using(var dc=dv.RenderOpen())dc.DrawRectangle(new VisualBrush(backdrop){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,bw,bh),Stretch=Stretch.Fill},null,new Rect(0,0,bgW,bgH));
        var bgTex=new System.Windows.Media.Imaging.RenderTargetBitmap(bgW,bgH,96,96,PixelFormats.Pbgra32);
        bgTex.Render(dv);bgTex.Freeze();
        backdrop.Children.Clear();
        bakedBackdrop=new ImageBrush(bgTex){Stretch=Stretch.Fill};bakedBackdrop.Freeze();
        backdrop.Background=bakedBackdrop;
        // Pre-blur an oversized copy and crop the clean interior (no transparent edge halo) for all 4 glass cards.
        var blurImg=new Image{
            Source=bgTex,Width=tw+pad*2,Height=th+pad*2,Stretch=Stretch.Fill,
            Effect=new System.Windows.Media.Effects.BlurEffect{Radius=18,RenderingBias=System.Windows.Media.Effects.RenderingBias.Performance}
        };
        var host=new Canvas{Width=tw,Height=th,ClipToBounds=true};
        Canvas.SetLeft(blurImg,-pad);Canvas.SetTop(blurImg,-pad);
        host.Children.Add(blurImg);
        host.Measure(new Size(tw,th));host.Arrange(new Rect(0,0,tw,th));
        var rtb=new System.Windows.Media.Imaging.RenderTargetBitmap(tw,th,96,96,PixelFormats.Pbgra32);
        rtb.Render(host);rtb.Freeze();
        frostCache=rtb;
        return frostCache;
    }
    void Lens(Border card,string tintKey){
        if(card==null||SystemParameters.HighContrast||!SystemParameters.ClientAreaAnimation)return;
        var backdrop=Get<Grid>("Backdrop");
        var img=BakeFrost();
        var lensBrush=new ImageBrush(img){ViewboxUnits=BrushMappingMode.RelativeToBoundingBox,Stretch=Stretch.Fill};
        var layers=new DrawingGroup();
        layers.Children.Add(new GeometryDrawing(lensBrush,null,new RectangleGeometry(new Rect(0,0,1,1))));
        layers.Children.Add(new GeometryDrawing((Brush)win.Resources[tintKey],null,new RectangleGeometry(new Rect(0,0,1,1))));
        layers.Children.Add(new GeometryDrawing((Brush)win.Resources["TopGlint"],null,new RectangleGeometry(new Rect(0,0,1,1))));
        var glassBrush=new DrawingBrush(layers){Stretch=Stretch.Fill};
        card.Background=glassBrush;
        glassCards.Add(Tuple.Create(card,(Brush)glassBrush));
        Action paint=()=>{
            double bw=backdrop.ActualWidth,bh=backdrop.ActualHeight;
            if(card.ActualWidth<10||bw<10||bh<10)return;
            Point p=card.TranslatePoint(new Point(),backdrop);
            double x=Math.Max(0,Math.Min(1,(p.X+card.ActualWidth*.032)/bw));
            double y=Math.Max(0,Math.Min(1,(p.Y+card.ActualHeight*.032)/bh));
            double w=Math.Max(0.01,Math.Min(1-x,(card.ActualWidth*.936)/bw));
            double h=Math.Max(0.01,Math.Min(1-y,(card.ActualHeight*.936)/bh));
            lensBrush.Viewbox=new Rect(x,y,w,h);
        };
        lensUpdaters.Add(paint);
        paint();
    }
    void SetDragProxy(bool active){
        var backdrop=Get<Grid>("Backdrop");
        if(active){
            dragHadCanvas=canvas.Visibility==Visibility.Visible;
            if(dragHadCanvas){
                if(engine.display!=IntPtr.Zero)Native.obs_display_set_enabled(engine.display,0);
                canvas.Visibility=Visibility.Hidden;
            }
            if(backdrop!=null)backdrop.Background=dragBg;
            foreach(var item in glassCards)item.Item1.Background=dragCard;
        }else{
            if(backdrop!=null&&bakedBackdrop!=null)backdrop.Background=bakedBackdrop;
            foreach(var item in glassCards)item.Item1.Background=item.Item2;
            foreach(var u in lensUpdaters)u();
            if(dragHadCanvas){
                dragHadCanvas=false;
                if(engine.Current!=null){
                    canvas.Visibility=Visibility.Visible;
                    Fit();
                    canvas.UpdateLayout();
                    if(loaded)engine.Resize(panel.ClientSize.Width,panel.ClientSize.Height);
                }
                if(engine.display!=IntPtr.Zero&&win.WindowState!=WindowState.Minimized)Native.obs_display_set_enabled(engine.display,1);
            }
        }
    }
    void Fit(){
        var box=Get<Grid>("Surface");
        double w=Math.Max(1,Math.Min(box.ActualWidth,box.ActualHeight*16/9));
        canvas.Width=w;canvas.Height=w*9/16;
    }
    async Task Reply(){
        string text=reply.Text.Trim();
        if(!room.Online)return;
        if(text.Length==0){reply.Focus();return;}
        if((DateTime.UtcNow-lastSend).TotalMilliseconds<560){Text("ChatState").Text="稍后再发 · 已保留草稿";return;}
        lastSend=DateTime.UtcNow;
        try{await room.Send(text);if(reply.Text.Trim()==text)reply.Clear();Text("ChatState").Text="主播已验证  ·  端到端加密";reply.Focus();}
        catch{Text("ChatState").Text="发送失败，请重试";}
    }
    static readonly string[] PeerPalette=new[]{"#9EE6FF","#CBB8FF","#8FF7D4","#FFD199","#FFAEDB","#A4C8FF","#E7F59E","#95F0FF"};
    static Brush ClientColor(string cid,bool preview){
        if(preview)return Color("#7CEBFF");
        if(String.IsNullOrEmpty(cid))return Color("#B8D4FF");
        int h=0;foreach(char ch in cid)h=(h*31+ch)&0x7fffffff;
        return Color(PeerPalette[h%PeerPalette.Length]);
    }
    internal sealed class Presence {
        readonly HashSet<string> current=new HashSet<string>(),known=new HashSet<string>();
        readonly Dictionary<string,long> missing=new Dictionary<string,long>();
        bool synced;
        internal void Update(List<PeerInfo> peers){
            current.Clear();
            if(peers==null){synced=false;known.Clear();missing.Clear();return;}
            foreach(var p in peers){
                if(p.Preview||String.IsNullOrEmpty(p.ClientId))continue;
                current.Add(p.ClientId);
                missing.Remove(p.ClientId);
            }
            if(!synced){known.UnionWith(current);synced=true;}
        }
        internal int Poll(long now,bool enabled){
            if(!synced)return 0;
            if(!enabled){
                known.Clear();known.UnionWith(current);missing.Clear();return 0;
            }
            bool joined=false;
            foreach(var id in current)if(known.Add(id))joined=true;
            foreach(var id in known)if(!current.Contains(id)&&!missing.ContainsKey(id))missing[id]=now;
            if(joined)return 1;
            string departed=null;
            foreach(var pair in missing)if(now-pair.Value>=5000){departed=pair.Key;break;}
            if(departed!=null){known.Remove(departed);missing.Remove(departed);return -1;}
            return 0;
        }
    }
    readonly Presence presence=new Presence();
    void ShowPeers(List<PeerInfo> peers){
        presence.Update(peers);
        var panel=Get<WrapPanel>("PeerList");
        if(panel==null)return;
        panel.Children.Clear();
        if(peers==null||peers.Count==0){panel.Visibility=Visibility.Collapsed;return;}
        panel.Visibility=Visibility.Visible;
        foreach(var peer in peers){
            var pill=new Border{
                CornerRadius=new CornerRadius(10),
                Background=Color(peer.Preview?"#46184459":"#3E162B47"),
                BorderBrush=Color(peer.Preview?"#807CEBFF":"#559CC8F0"),
                BorderThickness=new Thickness(1),
                Padding=new Thickness(8,3,8,3),
                Margin=new Thickness(0,0,6,5)
            };
            var row=new StackPanel{Orientation=Orientation.Horizontal};
            row.Children.Add(new System.Windows.Shapes.Ellipse{Width=6,Height=6,Fill=ClientColor(peer.ClientId,peer.Preview),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,5,0)});
            string label=peer.Name;
            if(!String.IsNullOrEmpty(peer.Device)&&label.IndexOf(peer.Device,StringComparison.OrdinalIgnoreCase)<0)label+=" · "+peer.Device;
            row.Children.Add(new TextBlock{Text=label,FontSize=11.5,Foreground=Color("#EAF4FF"),VerticalAlignment=VerticalAlignment.Center});
            pill.Child=row;
            if(!String.IsNullOrEmpty(peer.ClientId))pill.ToolTip=(peer.Preview?"自测预览 · ":"观众 · ")+"客户端 #"+peer.ClientId;
            panel.Children.Add(pill);
        }
    }
    void ShowMessage(ChatEntry m){
        int reaction=ReactionIndex(m);
        if(reaction>=0)ShowCue(new PingEvent{X=m.FxX,Y=m.FxY,Quiet=m.Quiet},reaction);
        if(!m.Host&&!m.Replay&&!win.IsActive){
            unread++;
            tray.Text=win.Title="SelfStream · "+unread+" 条新消息";
            if(prefs.ChatPopup&&unread==1)tray.ShowBalloonTip(3000,"SelfStream","收到新消息，双击托盘图标回复。",Forms.ToolTipIcon.Info);
        }
        var list=Get<StackPanel>("Messages");
        var scroll=Get<ScrollViewer>("ChatScroll");
        bool follow=scroll.ScrollableHeight-scroll.VerticalOffset<32;
        var bubble=new Border{
            CornerRadius=new CornerRadius(12),
            Background=Color(m.Host?"#3067B858":m.Preview?"#2E205872":"#29192D4A"),
            BorderBrush=Color(m.Host?"#66BEFF88":m.Preview?"#5C7CEBFF":"#389BC6F0"),
            BorderThickness=new Thickness(1),
            Padding=new Thickness(9,6,9,6),
            Margin=new Thickness(0,3,0,4)
        };
        var line=new TextBlock{TextWrapping=TextWrapping.Wrap,LineHeight=22};
        if(m.Ts>0){
            var sent=DateTimeOffset.FromUnixTimeMilliseconds(m.Ts).LocalDateTime;
            line.Inlines.Add(new System.Windows.Documents.Run(sent.ToString(sent.Date==DateTime.Today?"HH:mm  ":"MM/dd HH:mm  ")){Foreground=Color("#A5BCD8"),FontSize=11.5});
        }
        line.Inlines.Add(new System.Windows.Documents.Run(m.Name){Foreground=m.Host?Color("#C4FF86"):ClientColor(m.ClientId,m.Preview),FontWeight=FontWeights.Bold});
        if(!m.Host){
            string tag="";
            if(m.Preview)tag="自测";
            if(!String.IsNullOrEmpty(m.Device)&&m.Name.IndexOf(m.Device,StringComparison.OrdinalIgnoreCase)<0)tag=tag.Length>0?tag+"·"+m.Device:m.Device;
            if(tag.Length>0)line.Inlines.Add(new System.Windows.Documents.Run(" ["+tag+"]"){Foreground=Color("#9EB8D8"),FontSize=11.5});
        }
        line.Inlines.Add(new System.Windows.Documents.Run("  "+m.Body){Foreground=Color("#F4F8FF")});
        bubble.Child=line;
        list.Children.Add(bubble);
        if(list.Children.Count>120)list.Children.RemoveAt(0);
        if(follow)scroll.ScrollToEnd();
    }
    internal sealed class Preferences {
        public bool WindowSound,ScreenSound,Mic,ChatPopup;
        public bool? FaceSound;
        public bool PresenceSound=true;
        public bool WindowMode=true,Hdr=true,PingShow=true,PingSound=true;
        public string WindowDevice,ScreenDevice,Input;
        public int Volume=100;
        public string Quality="1080p6";
        public Preferences(){}
    }
    static byte[] BuildChime(bool alert){
        const int sr=44100;
        int len=(int)(sr*(alert?0.155:0.11));
        var ms=new MemoryStream(44+len*2);
        var bw=new BinaryWriter(ms);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));bw.Write(36+len*2);bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        bw.Write(16);bw.Write((short)1);bw.Write((short)1);bw.Write(sr);bw.Write(sr*2);bw.Write((short)2);bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));bw.Write(len*2);
        for(int i=0;i<len;i++){
            double t=(double)i/sr,sample=0;
            if(!alert){
                double env=Math.Min(1,t/0.004)*Math.Exp(-t*34);
                sample=(0.68*Math.Sin(2*Math.PI*1318.5*t)+0.32*Math.Sin(2*Math.PI*1975.5*t))*env*0.16;
            }else{
                double e1=Math.Min(1,t/0.004)*Math.Exp(-t*42);
                double t2=t-0.058;
                double e2=t2>0?Math.Min(1,t2/0.004)*Math.Exp(-t2*36):0;
                sample=(Math.Sin(2*Math.PI*987.8*t)*e1*0.15)+(Math.Sin(2*Math.PI*1318.5*Math.Max(0,t2))*e2*0.17);
            }
            short pcm=(short)Math.Max(-32767,Math.Min(32767,(int)(sample*32767)));
            bw.Write(pcm);
        }
        return ms.ToArray();
    }
    static void PlayChime(bool alert){
        var wav=alert?chimeAlert:chimeLook;
        Task.Run(()=>{try{using(var s=new MemoryStream(wav))using(var p=new SoundPlayer(s))p.PlaySync();}catch{}});
    }
    bool TryTargetRect(out int rx,out int ry,out int rw,out int rh){
        rx=ry=rw=rh=0;
        var c=engine.Current;
        if(c!=null){
            if(c.Window&&Native.IsWindow(c.Handle)&&!Native.IsIconic(c.Handle)){
                Native.Rect cr;
                if(Native.GetClientRect(c.Handle,out cr)&&cr.right>cr.left&&cr.bottom>cr.top){
                    var pt=new Native.Pt{x=0,y=0};
                    if(Native.ClientToScreen(c.Handle,ref pt)){rx=pt.x;ry=pt.y;rw=cr.right-cr.left;rh=cr.bottom-cr.top;return true;}
                }
            }else if(!c.Window){
                foreach(var sc in Forms.Screen.AllScreens){
                    bool hit=String.Equals(sc.DeviceName,c.Id,StringComparison.OrdinalIgnoreCase);
                    if(!hit){
                        var dd=new Native.DisplayDevice{cb=System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.DisplayDevice))};
                        for(uint idx=0;Native.EnumDisplayDevices(sc.DeviceName,idx,ref dd,1);idx++){
                            if(String.Equals(dd.DeviceID,c.Id,StringComparison.OrdinalIgnoreCase)){hit=true;break;}
                        }
                    }
                    if(hit){var b=sc.Bounds;rx=b.Left;ry=b.Top;rw=b.Width;rh=b.Height;return true;}
                }
                var pb=Forms.Screen.PrimaryScreen.Bounds;rx=pb.Left;ry=pb.Top;rw=pb.Width;rh=pb.Height;return true;
            }
        }
        if(win.IsVisible&&win.WindowState!=WindowState.Minimized&&canvas.ActualWidth>40&&canvas.ActualHeight>40){
            var pt=canvas.PointToScreen(new Point(0,0));
            var end=canvas.PointToScreen(new Point(canvas.ActualWidth,canvas.ActualHeight));
            rx=(int)pt.X;ry=(int)pt.Y;rw=(int)(end.X-pt.X);rh=(int)(end.Y-pt.Y);
            return rw>20&&rh>20;
        }
        return false;
    }
    void EnsureOverlay(){
        if(pingOverlay!=null)return;
        pingCanvas=new Canvas{IsHitTestVisible=false,ClipToBounds=false};
        pingOverlay=new Window{
            WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,
            Topmost=true,ShowInTaskbar=false,ShowActivated=false,IsHitTestVisible=false,
            ResizeMode=ResizeMode.NoResize,Content=pingCanvas
        };
        pingOverlay.SourceInitialized+=delegate{
            var hwnd=new WindowInteropHelper(pingOverlay).Handle;
            int ex=Native.GetWindowLong(hwnd,-20);
            Native.SetWindowLong(hwnd,-20,ex|0x20|0x80|0x08000000);
            Native.SetWindowDisplayAffinity(hwnd,0x11u);
        };
    }
    static readonly string[] icons={"😂","👏","👎","🥳","😄","😑","🤢","😢","🥺","🔥","❤️","👍","🖕","💖"};
    static int ReactionIndex(ChatEntry m){
        return m.Host||m.Replay||m.ReactionCopy?-1:Array.IndexOf(icons,m.Body);
    }
    static readonly int[,] notes={{330,294,330},{247,294,247},{294,220,196},{262,330,392},{294,370,440},{247,247,220},{262,233,196},{330,294,247},{294,330,294},{220,294,349},{262,330,392},{294,370,440},{294,220,196},{294,330,294}};
    // A continuous pitch glide with a short rounded onset and a soft delayed halo.
    static byte[] PresenceCue(bool join){
        const int sr=44100;
        const double tau=2*Math.PI;
        int n=(int)(sr*(join?.47:.54));
        var dry=new double[n];
        double phase=0,body=0;
        for(int i=0;i<n;i++){
            double t=(double)i/sr;
            double u=Math.Max(0,Math.Min(1,(t-.034)/(join?.132:.19)));
            double smooth=u*u*(3-2*u);
            double hz=join?286+218*smooth+34*Math.Exp(-t*65):438-194*smooth+18*Math.Exp(-t*60);
            phase+=tau*hz/sr;
            body+=tau*(join?188:169)/sr;
            double attack=1-Math.Exp(-t*105);
            double pulse=Math.Exp(-Math.Pow((t-.036)/.039,2));
            double tail=Math.Exp(-Math.Max(0,t-(join?.165:.19))*(join?15:13));
            double env=attack*tail*(.36+.46*pulse+.53*smooth);
            double tone=Math.Sin(phase+(.12+.24*pulse)*Math.Sin(phase*1.5));
            dry[i]=.061*env*tone+.026*attack*Math.Exp(-t*26)*Math.Sin(body);
        }
        using(var ms=new MemoryStream())
        using(var w=new BinaryWriter(ms)){
            w.Write(Encoding.ASCII.GetBytes("RIFF"));w.Write(36+n*2);w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16);w.Write((short)1);w.Write((short)1);w.Write(sr);w.Write(sr*2);w.Write((short)2);w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data"));w.Write(n*2);
            for(int i=0;i<n;i++){
                double sample=dry[i]+(i>=1720?.11*dry[i-1720]:0)+(i>=3021?.052*dry[i-3021]:0);
                double fade=.5-.5*Math.Cos(Math.PI*Math.Min(1,(n-1-i)/3200.0));
                w.Write((short)(32767*sample*fade));
            }
            return ms.ToArray();
        }
    }
    static readonly byte[] entrySound=PresenceCue(true),exitSound=PresenceCue(false);
    static byte[] SoftCue(int index){
        if(index<0)return index==-1?entrySound:exitSound;
        const int sr=44100,n=sr*7/10;
        using(var ms=new MemoryStream())
        using(var bw=new BinaryWriter(ms)){
            bw.Write(Encoding.ASCII.GetBytes("RIFF"));bw.Write(36+n*2);bw.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            bw.Write(16);bw.Write((short)1);bw.Write((short)1);bw.Write(sr);bw.Write(sr*2);bw.Write((short)2);bw.Write((short)16);
            bw.Write(Encoding.ASCII.GetBytes("data"));bw.Write(n*2);
            for(int i=0;i<n;i++){
                double sample=0;
                for(int j=0;j<3;j++){
                    double t=i/(double)sr-j*.135;
                    if(t<=0||t>=.43)continue;
                    double rise=Math.Min(1,t/.032),fall=(t-.032)/.398;
                    double gain=.5-.5*Math.Cos(Math.PI*rise);
                    if(fall>0)gain*=.5+.5*Math.Cos(Math.PI*fall);
                    int hz=notes[index,j];
                    sample+=.042*gain*Math.Exp(-t*4)*Math.Sin(2*Math.PI*hz*t);
                }
                bw.Write((short)(32767*sample));
            }
            return ms.ToArray();
        }
    }
    static int sounding;
    static bool PlayReaction(int index){
        if(Interlocked.CompareExchange(ref sounding,1,0)!=0)return false;
        Task.Run(()=>{try{
            using(var stream=new MemoryStream(SoftCue(index)))
            using(var player=new SoundPlayer(stream)){player.Load();player.PlaySync();}
        }catch{}finally{Interlocked.Exchange(ref sounding,0);}});
        return true;
    }
    static Border ReactionBadge(int index){
        return new Border{Width=66,Height=66,RenderTransformOrigin=new Point(.5,.5),
            Child=new TextBlock{Text=icons[index],FontFamily=new FontFamily("Segoe UI Emoji"),FontSize=46,Foreground=Brushes.White,TextAlignment=TextAlignment.Center}};
    }
    static void FloatReaction(Canvas surface,int index,double x,double y,double w,double h,Action done){
        var badge=ReactionBadge(index);
        Canvas.SetLeft(badge,Math.Max(0,Math.Min(w-66,x-33)));
        Canvas.SetTop(badge,Math.Max(0,Math.Min(h-66,y-33)));
        var scale=new ScaleTransform(.7,.7);
        var move=new TranslateTransform();
        var group=new TransformGroup();group.Children.Add(scale);group.Children.Add(move);
        badge.RenderTransform=group;
        while(surface.Children.Count>=12)surface.Children.RemoveAt(0);
        surface.Children.Add(badge);
        var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
        var pop=new DoubleAnimation(.72,1,TimeSpan.FromMilliseconds(280)){EasingFunction=ease};
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,pop.Clone());
        move.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(0,y<47?Math.Min(10,Math.Max(0,h-66)):-12,TimeSpan.FromMilliseconds(730)){BeginTime=TimeSpan.FromMilliseconds(1230),EasingFunction=ease});
        var fade=new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(190))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1230))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1960))));
        fade.Completed+=delegate{surface.Children.Remove(badge);done();};
        badge.BeginAnimation(UIElement.OpacityProperty,fade);
    }
    void ShowPing(PingEvent e){
        if(e!=null&&e.Kind=="reaction"){
            int index=Array.IndexOf(icons,e.Icon);
            if(index>=0)ShowCue(e,index);
            return;
        }
        ShowCue(e,-1);
    }
    static bool CueAudible(bool quiet,bool isFace,bool pingSound,bool? faceSound){
        return !quiet&&(isFace?(faceSound??pingSound):pingSound);
    }
    void ShowCue(PingEvent e,int index){
        if(closed||e==null)return;
        if(CueAudible(e.Quiet,index>=0,prefs.PingSound,prefs.FaceSound)){
            if(index>=0)PlayReaction(index);else PlayChime(e.Kind=="alert");
        }
        if(!prefs.PingShow)return;
        int rx,ry,rw,rh;
        if(!TryTargetRect(out rx,out ry,out rw,out rh))return;
        // Map 16:9 canvas normalized coords onto actual captured source (compensating OBS_BOUNDS_SCALE_INNER letterboxing).
        double ux=e.X,uy=e.Y;
        if(engine.source!=IntPtr.Zero){
            uint sw=Native.obs_source_get_width(engine.source),sh=Native.obs_source_get_height(engine.source);
            if(sw>0&&sh>0){
                double cw=engine.VideoW,ch=engine.VideoH;
                double sc=Math.Min(cw/sw,ch/sh),dw=sw*sc,dh=sh*sc,ox=(cw-dw)/2,oy=(ch-dh)/2;
                ux=Math.Max(0,Math.Min(1,(e.X*cw-ox)/dw));
                uy=Math.Max(0,Math.Min(1,(e.Y*ch-oy)/dh));
            }
        }
        double px=rx+ux*rw,py=ry+uy*rh;
        EnsureOverlay();
        var src=PresentationSource.FromVisual(win);
        var toDip=src!=null&&src.CompositionTarget!=null?src.CompositionTarget.TransformFromDevice:Matrix.Identity;
        var originDip=toDip.Transform(new Point(rx,ry));
        var endDip=toDip.Transform(new Point(rx+rw,ry+rh));
        var ptDip=toDip.Transform(new Point(px,py));
        pingOverlay.Left=originDip.X;pingOverlay.Top=originDip.Y;
        pingOverlay.Width=Math.Max(1,endDip.X-originDip.X);
        pingOverlay.Height=Math.Max(1,endDip.Y-originDip.Y);
        if(!pingOverlay.IsVisible)pingOverlay.Show();
        double lx=ptDip.X-originDip.X,ly=ptDip.Y-originDip.Y;
        if(index>=0){
            FloatReaction(pingCanvas,index,lx,ly,pingOverlay.Width,pingOverlay.Height,delegate{
                if(!closed&&pingCanvas.Children.Count==0)pingOverlay.Hide();
            });
            return;
        }
        bool alert=e.Kind=="alert";
        var accent=(SolidColorBrush)Color(e.Tint);
        var coreColor=alert?Color("#FFF2C9"):Color("#E6FCFF");
        var hostGrid=new Canvas{Width=0,Height=0,IsHitTestVisible=false};
        Canvas.SetLeft(hostGrid,lx);Canvas.SetTop(hostGrid,ly);
        var easeOut=new CubicEase{EasingMode=EasingMode.EaseOut};

        // 0. Subtle liquid-droplet impact caustic bloom
        var bloomBrush=new RadialGradientBrush(
            System.Windows.Media.Color.FromArgb(145,accent.Color.R,accent.Color.G,accent.Color.B),
            System.Windows.Media.Color.FromArgb(0,accent.Color.R,accent.Color.G,accent.Color.B));
        var bloom=new Ellipse{Width=20,Height=20,Fill=bloomBrush,Opacity=0.72,RenderTransformOrigin=new Point(0.5,0.5)};
        Canvas.SetLeft(bloom,-10);Canvas.SetTop(bloom,-10);
        var bScale=new ScaleTransform(0.45,0.45);bloom.RenderTransform=bScale;
        hostGrid.Children.Add(bloom);

        // 1. Dual concentric water-surface ripples (小范围水面涟漪)
        var r1=new Ellipse{Width=22,Height=22,Stroke=accent,StrokeThickness=1.5,Opacity=0.76,RenderTransformOrigin=new Point(0.5,0.5)};
        Canvas.SetLeft(r1,-11);Canvas.SetTop(r1,-11);
        var s1=new ScaleTransform(0.35,0.35);r1.RenderTransform=s1;
        hostGrid.Children.Add(r1);
        var r2=new Ellipse{Width=22,Height=22,Stroke=accent,StrokeThickness=1.0,Opacity=0,RenderTransformOrigin=new Point(0.5,0.5)};
        Canvas.SetLeft(r2,-11);Canvas.SetTop(r2,-11);
        var s2=new ScaleTransform(0.45,0.45);r2.RenderTransform=s2;
        hostGrid.Children.Add(r2);

        // 2. Precision HUD reticle: 4-corner optical lock (look) or rotated tactical diamond (alert)
        var retWrap=new Canvas{Width=0,Height=0,Opacity=0};
        var retScale=new ScaleTransform(1.62,1.62);
        var retRot=new RotateTransform(alert?15:0);
        var retGroup=new TransformGroup();retGroup.Children.Add(retScale);retGroup.Children.Add(retRot);
        retWrap.RenderTransform=retGroup;
        if(alert){
            var dia=new Rectangle{Width=18,Height=18,RadiusX=2.5,RadiusY=2.5,Stroke=accent,StrokeThickness=1.65,Fill=Color("#20FFD479"),Opacity=0.90};
            Canvas.SetLeft(dia,-9);Canvas.SetTop(dia,-9);
            retWrap.Children.Add(dia);
        }else{
            var brackets=new System.Windows.Shapes.Path{
                Data=Geometry.Parse("M -11,-5 L -11,-11 L -5,-11 M 5,-11 L 11,-11 L 11,-5 M 11,5 L 11,11 L 5,11 M -5,11 L -11,11 L -11,5"),
                Stroke=accent,StrokeThickness=1.65,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,Opacity=0.88
            };
            retWrap.Children.Add(brackets);
        }
        hostGrid.Children.Add(retWrap);

        // 3. Crystal center diamond pip
        var pip=new Rectangle{Width=5.4,Height=5.4,RadiusX=1,RadiusY=1,Fill=coreColor,Stroke=accent,StrokeThickness=0.8,Opacity=0,RenderTransformOrigin=new Point(0.5,0.5)};
        Canvas.SetLeft(pip,-2.7);Canvas.SetTop(pip,-2.7);
        var pipScale=new ScaleTransform(0.30,0.30);
        var pipGrp=new TransformGroup();pipGrp.Children.Add(pipScale);pipGrp.Children.Add(new RotateTransform(45));
        pip.RenderTransform=pipGrp;
        hostGrid.Children.Add(pip);

        // 4. Micro frosted glass callout tag
        var tag=new Border{
            CornerRadius=new CornerRadius(8),Background=Color("#8A091628"),
            BorderBrush=accent,BorderThickness=new Thickness(0.95),
            Padding=new Thickness(6.5,2,6.5,2),Opacity=0,
            Child=new TextBlock{Text=e.Name+(alert?" · 注意":""),FontSize=11,FontWeight=FontWeights.SemiBold,Foreground=alert?Color("#FFF3D6"):Color("#ECF8FF"),FontFamily=new FontFamily("Microsoft YaHei UI")}
        };
        var tagShift=new TranslateTransform(0,5);
        tag.RenderTransform=tagShift;
        Canvas.SetLeft(tag,lx>pingOverlay.Width-124?-98:14);
        Canvas.SetTop(tag,ly>pingOverlay.Height-48?-28:11);
        hostGrid.Children.Add(tag);

        if(pingCanvas.Children.Count>=3)pingCanvas.Children.RemoveAt(0);
        pingCanvas.Children.Add(hostGrid);

        // Water ripples + droplet impact bloom (single continuous animation per property)
        bScale.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(0.45,1.65,TimeSpan.FromMilliseconds(240)){EasingFunction=easeOut});
        bScale.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(0.45,1.65,TimeSpan.FromMilliseconds(240)){EasingFunction=easeOut});
        bloom.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0.72,0,TimeSpan.FromMilliseconds(260)){EasingFunction=easeOut});

        s1.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(0.35,2.45,TimeSpan.FromMilliseconds(560)){EasingFunction=easeOut});
        s1.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(0.35,2.45,TimeSpan.FromMilliseconds(560)){EasingFunction=easeOut});
        r1.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0.76,0,TimeSpan.FromMilliseconds(580)){EasingFunction=easeOut});
        var d2=TimeSpan.FromMilliseconds(120);
        s2.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(0.45,2.0,TimeSpan.FromMilliseconds(500)){BeginTime=d2,EasingFunction=easeOut});
        s2.BeginAnimation(ScaleTransform.ScaleYProperty,new DoubleAnimation(0.45,2.0,TimeSpan.FromMilliseconds(500)){BeginTime=d2,EasingFunction=easeOut});
        r2.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0.48,0,TimeSpan.FromMilliseconds(520)){BeginTime=d2,EasingFunction=easeOut});

        // Unified single-timeline keyframe animations (no second BeginAnimation overwriting the first!)
        Func<double[],int[],DoubleAnimationUsingKeyFrames> track=(vals,ms)=>{
            var a=new DoubleAnimationUsingKeyFrames();
            var sp=new KeySpline(0.22,0.88,0.32,1.0);
            var spExit=new KeySpline(0.4,0.0,0.2,1.0);
            for(int i=0;i<vals.Length;i++){
                var kt=KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms[i]));
                if(i==0)a.KeyFrames.Add(new DiscreteDoubleKeyFrame(vals[i],kt));
                else if(i==vals.Length-1)a.KeyFrames.Add(new SplineDoubleKeyFrame(vals[i],kt,spExit));
                else a.KeyFrames.Add(new SplineDoubleKeyFrame(vals[i],kt,sp));
            }
            return a;
        };

        var retScaleAnim=track(new[]{1.62,0.97,1.0,1.0,1.22},new[]{0,220,320,980,1650});
        retScale.BeginAnimation(ScaleTransform.ScaleXProperty,retScaleAnim);
        retScale.BeginAnimation(ScaleTransform.ScaleYProperty,retScaleAnim.Clone());
        if(alert)retRot.BeginAnimation(RotateTransform.AngleProperty,track(new[]{15.0,47.0,45.0,45.0,57.0},new[]{0,220,320,980,1650}));
        var retOp=track(new[]{0.0,0.88,0.88,0.0},new[]{0,150,980,1650});
        retOp.Completed+=delegate{
            pingCanvas.Children.Remove(hostGrid);
            if(pingCanvas.Children.Count==0&&pingOverlay!=null&&pingOverlay.IsVisible)pingOverlay.Hide();
        };
        retWrap.BeginAnimation(UIElement.OpacityProperty,retOp);

        var pipScaleAnim=track(new[]{0.30,1.10,1.0,1.0,0.55},new[]{0,190,290,980,1650});
        pipScale.BeginAnimation(ScaleTransform.ScaleXProperty,pipScaleAnim);
        pipScale.BeginAnimation(ScaleTransform.ScaleYProperty,pipScaleAnim.Clone());
        pip.BeginAnimation(UIElement.OpacityProperty,track(new[]{0.0,0.94,0.94,0.0},new[]{0,130,980,1650}));

        tagShift.BeginAnimation(TranslateTransform.YProperty,track(new[]{5.0,5.0,0.0,0.0,-2.0},new[]{0,75,240,980,1630}));
        tag.BeginAnimation(UIElement.OpacityProperty,track(new[]{0.0,0.0,0.86,0.86,0.0},new[]{0,75,240,980,1630}));
    }
    static string settingsPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SelfStreamPortable","audio-v1.json");
    Preferences prefs=ReadPrefs();
    bool restoring;
    static Preferences ReadPrefs(){
        try{return new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(settingsPath))??new Preferences();}
        catch{return new Preferences();}
    }
    void SavePrefs(){
        if(restoring)return;
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
            var tmp=settingsPath+".tmp";
            File.WriteAllText(tmp,new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(prefs));
            if(File.Exists(settingsPath))File.Replace(tmp,settingsPath,null);else File.Move(tmp,settingsPath);
        }catch{Info("无法保存声音偏好，本次设置仍有效");}
    }
    void RestoreAudio(List<Choice> devices,List<Choice> microphones){
        restoring=true;
        try{
            string selected=windowMode?prefs.WindowDevice:prefs.ScreenDevice;
            outputs.ItemsSource=devices;
            outputs.SelectedIndex=selected==null?(devices.Count>0?0:-1):devices.FindIndex(x=>String.Equals(x.Id,selected,StringComparison.OrdinalIgnoreCase));
            inputs.ItemsSource=microphones;
            inputs.SelectedIndex=prefs.Input==null?(microphones.Count>0?0:-1):microphones.FindIndex(x=>String.Equals(x.Id,prefs.Input,StringComparison.OrdinalIgnoreCase));
            sound.IsEnabled=outputs.SelectedIndex>=0;
            sound.IsChecked=sound.IsEnabled&&(windowMode?prefs.WindowSound:prefs.ScreenSound);
            mic.IsEnabled=inputs.SelectedIndex>=0;
            mic.IsChecked=mic.IsEnabled&&prefs.Mic;
            Get<Slider>("MicVolume").Value=Math.Max(0,Math.Min(200,prefs.Volume));
        }finally{restoring=false;}
    }
    void Mode(bool window,bool save=false){
        if(!loaded||started)return;
        Clear();
        windowMode=window;
        if(save){prefs.WindowMode=window;SavePrefs();}
        sources.IsEditable=window;
        Native.SetWindowDisplayAffinity(new WindowInteropHelper(win).Handle,window?0u:0x11u);
        Btn("Windows").Background=Color(window?"#6E4EA2C9":"#344D6585");
        Btn("Screens").Background=Color(!window?"#6E4EA2C9":"#344D6585");
        sound.IsChecked=false;
        try{
            var devices=engine.Devices(false);
            if(window)devices.Insert(0,new Choice{Id="app",Name="仅此应用声音（推荐）"});

            var microphones=engine.Devices(true);
            RestoreAudio(devices,microphones);
        }catch(Exception ex){mic.IsChecked=mic.IsEnabled=sound.IsEnabled=false;inputs.ItemsSource=outputs.ItemsSource=null;Fail(ex);}
        AudioStatus();
        Text("Prompt").Text=window?"选择一个窗口，再点「预览」":"选择一台显示器，再点「预览」";
        try{
            sources.ItemsSource=engine.List(window);sources.SelectedIndex=-1;sources.Text="";
            Info(window?"窗口模式 · 切换标签页会直播新标签内容，请勿打开私人页面":"整屏模式 · 显示器上的通知和其他程序也会被看到");
        }catch(Exception ex){Fail(ex);}
    }
    static string Device(ComboBox box){var choice=box.SelectedItem as Choice;return choice==null?null:choice.Id;}
    string OutputDevice(){
        string id=Device(outputs);
        if(sound.IsChecked==true&&id==null)throw new InvalidOperationException("请选择直播声音来源");
        return id=="app"?null:id;
    }
    void RememberSound(){
        if(windowMode){prefs.WindowSound=sound.IsChecked==true;prefs.WindowDevice=Device(outputs);}
        else{prefs.ScreenSound=sound.IsChecked==true;prefs.ScreenDevice=Device(outputs);}
        SavePrefs();
    }
    void RememberMic(){
        prefs.Mic=mic.IsChecked==true;prefs.Input=Device(inputs);SavePrefs();
    }
    void UpdatePlayback(){
        try{
            if(engine.Current!=null)engine.SetPlayback(sound.IsChecked==true,OutputDevice());
        }catch(Exception ex){sound.IsChecked=false;engine.SetPlayback(false,null);Fail(ex);}
        AudioStatus();
    }
    void AudioStatus(){
        string soundInfo=sound.IsChecked==true?(Device(outputs)=="app"?"应用声音":"设备全部声音"):"播放声关";
        float level=engine.MicPeak;
        bool signal=engine.MicOn&&!float.IsNaN(level);
        bool muted=Get<Slider>("MicVolume").Value==0;
        bool hot=signal&&!muted&&level>=-1;
        Get<ProgressBar>("Level").Foreground=Color(hot?"#FF887E":"#BEF888");
        Get<ProgressBar>("Level").Value=signal&&!muted?Math.Min(60,Math.Max(0,60+level)):0;
        mic.Foreground=Color(engine.MicOn?"#BFFF87":"#FFFFFF");
        if((Device(inputs)==null&&prefs.Input!=null)||(Device(outputs)==null&&(windowMode?prefs.WindowDevice:prefs.ScreenDevice)!=null)){Text("AudioHint").Text="上次设备不可用，请重新选择空白项";return;}
        Text("AudioHint").Text=soundInfo+"  ·  "+(!engine.MicOn?(mic.IsChecked==true?"开播时开启麦克风":"麦克风关闭"):muted?"麦克风静音 · 仍在采集":hot?"人声过响，请调低":!signal?"麦克风已开，未收到音频":level< -60?"麦克风已开，电平低":String.Format("麦克风已开  {0:0} dB",level));
    }
    void CloseMic(){
        engine.SetMic(false);mic.IsEnabled=!stopping&&Device(inputs)!=null;AudioStatus();
    }
    void Clear(){
        if(started)return;
        CloseMic();engine.Clear();canvas.Visibility=Visibility.Hidden;Get<StackPanel>("Empty").Visibility=Visibility.Visible;
        Text("Current").Text="尚未采集";Text("Current").ToolTip=null;
        live.IsEnabled=Btn("Clear").IsEnabled=false;
        validTicks=waitTicks=0;
        Info("预览已清除 · 未采集");
    }
    void Select(){
        if(started)return;
        var c=sources.SelectedItem as Choice;
        if(c==null){
            var match=sources.Items.Cast<Choice>().Where(x=>sources.Text.Trim().Length>0&&x.Name.IndexOf(sources.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            if(match.Length==1)c=match[0];
        }
        if(c==null){Info("请选择唯一的采集来源，再点击预览");return;}
        Clear();
        try{
            sources.SelectedItem=c;
            if(c.Window && !engine.List(true).Any(x=>x.Id==c.Id&&x.Handle==c.Handle&&x.Pid==c.Pid))throw new InvalidOperationException("目标窗口已变化或重名，请刷新再选择");
            if(!c.Window&&!engine.List(false).Any(x=>x.Id==c.Id))throw new InvalidOperationException("显示器连接已变化，请刷新后重新选择");
            monitorMethod=2;
            engine.Select(c,sound.IsChecked==true,monitorMethod,OutputDevice(),hdr.IsChecked==true);
            Get<StackPanel>("Empty").Visibility=Visibility.Hidden;
            canvas.Visibility=Visibility.Visible;
            Fit();
            canvas.UpdateLayout();
            engine.Resize(panel.ClientSize.Width,panel.ClientSize.Height);
            Text("Current").Text=(c.Window?"窗口  ·  ":"显示器  ·  ")+c.Name;
            Text("Current").ToolTip=Text("Current").Text;
            Btn("Clear").IsEnabled=true;
            Info(c.Window?"正在获取本地预览…":"正在获取显示器画面 · Windows 图形捕获");
        }catch(Exception ex){Clear();Fail(ex);}
    }
    void Lock(bool value){
        foreach(string id in new[]{"Windows","Screens","Refresh","Apply","Clear"})Btn(id).IsEnabled=!value;
        sources.IsEnabled=hdr.IsEnabled=quality.IsEnabled=!value;
        outputs.IsEnabled=outputs.Items.Count>0;sound.IsEnabled=Device(outputs)!=null;
        mic.IsEnabled=engine.Ready&&Device(inputs)!=null;
    }
    void Start(){
        if(!loaded||started||!engine.Ready||engine.Current==null)return;
        if(!engine.Current.Matches(true)||sources.SelectedItem!=engine.Current||(windowMode&&sources.Text!=engine.Current.Name)){Info("请重新确认来源并预览");return;}
        if(!engine.Current.Window&&MessageBox.Show(win,"将直播此显示器上的全部内容，包括其他窗口和通知。确认已检查预览？","确认整屏直播",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try{
            if(!room.Online)throw new InvalidOperationException("请等待加密服务连接成功后再开播");
            if(mic.IsChecked==true&&!engine.MicOn)engine.SetMic(true,Device(inputs));
            engine.Start();clock.Restart();started=true;stable=stopping=false;problem=null;lastBytes=0;sampleTime=0;Lock(true);
            live.Content="停止直播";live.Background=Color("#FF887E");
            Text("State").Text="●  连接中";Text("State").Foreground=Color("#FFCF83");Info("正在连接直播服务…");
        }catch(Exception ex){CloseMic();Fail(ex);}
    }
    void Stop(string why){
        if(!started||stopping)return;
        stopping=true;CloseMic();problem=why;live.IsEnabled=false;engine.Stop();
        Text("State").Text="●  停播中";
        if(why!=null)engine.Clear();
    }
    void Finish(){
        engine.ReleaseStream();clock.Stop();started=stopping=false;Lock(false);
        live.Content="开始直播";live.Background=(Brush)win.Resources["AccentLime"];live.IsEnabled=engine.Ready;mic.IsEnabled=engine.Ready&&Device(inputs)!=null;
        Text("State").Text="●  未开播";Text("State").Foreground=Color("#E4F0FF");
        Text("Duration").Text="00:00:00";UpdateTitle();
        if(problem!=null)Clear();
        Info(problem??"直播已停止 · 当前画面仅在本机预览");
        if(quitting)win.Close();
    }
    int pendingPresence;
    void Tick(object sender,EventArgs args){
        if(closed)return;
        bool audible=started&&stable&&!stopping&&room.Online&&prefs.PresenceSound;
        int change=presence.Poll(clock.ElapsedMilliseconds,audible);
        if(!audible)pendingPresence=0;
        else{
            if(change!=0)pendingPresence=change;
            if(pendingPresence!=0&&PlayReaction(pendingPresence>0?-1:-2))pendingPresence=0;
        }
        if(engine.MicOn)AudioStatus();
        if(wake.WaitOne(0))OpenChat();
        if(stopping){if(!engine.Active)Finish();return;}
        var c=engine.Current;
        if(c==null)return;
        if(!c.Matches(validTicks>0||engine.Ready)||(!engine.Ready&&validTicks>0)){
            const string reason="来源已关闭、最小化或画面丢失，已停止采集。请刷新后重新选择。";
            if(started)Stop(reason);else{Clear();Info(reason);}return;
        }
        if(c.Window&&validTicks>0){
            var title=new StringBuilder(4096);Native.GetWindowText(c.Handle,title,title.Capacity);
            var label="窗口  ·  "+title.ToString();
            if(Text("Current").Text!=label){Text("Current").Text=label;Text("Current").ToolTip=label;}
        }
        if(!engine.Ready){
            waitTicks++;
            if(!c.Window&&!started&&monitorMethod==2&&waitTicks>=12){
                try{
                    monitorMethod=1;waitTicks=0;
                    engine.Select(c,sound.IsChecked==true,monitorMethod,OutputDevice(),hdr.IsChecked==true);
                    Info("尚未收到画面，正在切换到 DXGI · 仍使用同一显示器");
                }catch(Exception ex){Clear();Fail(ex);}
            }else if(waitTicks>=24&&!c.Window&&!started){
                Clear();
                Text("Prompt").Text="未收到显示器画面，请刷新重试";
                Info("两种显示器捕获方式均未就绪，已停止采集。也可以切换到指定窗口。");
            }else if(waitTicks==24)Info("暂时没有画面，请检查窗口是否最小化或受保护");
            return;
        }
        if(!started){
            if(++validTicks==3){live.IsEnabled=true;mic.IsEnabled=Device(inputs)!=null;Info("仅本地预览 · "+(c.Window?"窗口":monitorMethod==2?"Windows 图形捕获":"DXGI")+" · "+Native.obs_source_get_width(engine.source)+" × "+Native.obs_source_get_height(engine.source));}
            return;
        }
        if(engine.RelayFailed){Stop("加密转发中断，已停播");return;}
        var ms=clock.ElapsedMilliseconds;
        if(!engine.Active&&(stable||ms>3500)){Stop("推流连接已断开，请检查服务及网络");return;}
        if(!stable&&ms>15000){Stop("连接超时，已停止推流");return;}
        if(!stable&&engine.RelayReady&&engine.Active&&engine.Bytes>0&&engine.Frames>0){
            if(reply.IsEnabled){reply.Focus();Keyboard.Focus(reply);}
            stable=true;Text("State").Text="●  直播中";Text("State").Foreground=Color("#FF9D96");Info("端到端加密 · 已锁定采集来源");
        }
        if(stable&&ms-sampleTime>950){
            ulong bytes=engine.Bytes;
            Text("Duration").Text=clock.Elapsed.ToString(@"hh\:mm\:ss");
            Text("Stats").Text=String.Format("{0}  ·  {1:0.0} Mbps  ·  丢帧 {2}",activeQuality.Short,8.0*(bytes-lastBytes)/(ms-sampleTime)/1000.0,engine.Dropped);
            lastBytes=bytes;sampleTime=ms;
        }
    }
    void Closing(object sender,CancelEventArgs e){
        if(started){
            e.Cancel=true;
            if(!stopping&&MessageBox.Show(win,"停止当前直播并退出？","SelfStream",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes){quitting=true;Stop(null);}
            return;
        }
        Shutdown();
    }
    void Shutdown(){if(closed)return;closed=true;resizeTimer.Stop();try{if(pingOverlay!=null)pingOverlay.Close();}catch{}tray.Visible=false;tray.Dispose();tick.Stop();room.Dispose();engine.Dispose();}
}
