using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

[assembly: AssemblyTitle("ProxyBridge")]
[assembly: AssemblyProduct("ProxyBridge")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace ProxyBridge {
    class Program {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);
        public static void DarkTitle(Window w) {
            int enabled=1;
            DwmSetWindowAttribute(new WindowInteropHelper(w).Handle,20,ref enabled,4);
        }
        [STAThread] public static int Main(string[] args) {
            try {
                string target=Environment.GetEnvironmentVariable("PROXYBRIDGE_PROMPT");
                if (!String.IsNullOrEmpty(target) && args.Length>0) return Ui.Ask(target,String.Join(" ",args));
                bool first;
                using (var single=new Mutex(true,@"Local\ProxyBridge.UI.v1",out first))
                using (var wake=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\ProxyBridge.Show.v1")) {
                    if (!first) { wake.Set(); return 0; }
                    var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                    Window window;
                    using (var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                        window=(Window)XamlReader.Load(source);
                    app.MainWindow=window;
                    var hub=new Hub(window,Settings.Load());
                    var listener=ThreadPool.RegisterWaitForSingleObject(wake,(s,t)=>app.Dispatcher.BeginInvoke(new Action(hub.Restore)),null,-1,false);
                    app.DispatcherUnhandledException+=(s,e)=>{hub.Log(e.Exception.Message);e.Handled=true;};
                    app.SessionEnding+=delegate {hub.Exit();};
                    if (!args.Contains("--tray")) hub.Restore();
                    app.Run();
                    listener.Unregister(null);
                    return 0;
                }
            } catch (Exception e) {
                MessageBox.Show(e.GetBaseException().Message+"\n\n"+AppDomain.CurrentDomain.BaseDirectory,"ProxyBridge",MessageBoxButton.OK,MessageBoxImage.Error);
                return 1;
            }
        }
    }

    class Hub {
        const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly Window window;
        readonly Forms.NotifyIcon tray;
        readonly List<Tunnel> tunnels=new List<Tunnel>();
        readonly Dictionary<Tunnel,Action> updates=new Dictionary<Tunnel,Action>();
        readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
        readonly TextBox log;
        Settings settings;
        bool closing,busy;
        int? systemPort;
        readonly string exe=Assembly.GetExecutingAssembly().Location;
        T Get<T>(string id) where T:class {return (T)window.FindName(id);}
        public Hub(Window w,Settings cfg) {
            window=w;settings=cfg;systemPort=Settings.SystemPort();
            log=Get<TextBox>("LogBox");
            window.SourceInitialized+=delegate {Program.DarkTitle(window);};
            window.Closing+=(s,e)=>{if (!closing){e.Cancel=true;window.Hide();}};
            var icon=System.Drawing.Icon.ExtractAssociatedIcon(exe);
            window.Icon=Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            Get<Image>("Mark").Source=window.Icon;
            tray=new Forms.NotifyIcon{Icon=icon,Text="ProxyBridge",Visible=true};
            tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left) Restore();};
            tray.ContextMenuStrip=new Forms.ContextMenuStrip();
            tray.ContextMenuStrip.Opening+=(s,e)=>{
                var menu=tray.ContextMenuStrip.Items;
                menu.Clear();
                menu.Add("打开 ProxyBridge",null,delegate {Restore();});
                menu.Add(new Forms.ToolStripSeparator());
                foreach (var item in tunnels) {
                    var t=item;
                    menu.Add((t.Active?"断开  ":"连接  ")+t.Device.name,null,delegate {Toggle(t);});
                }
                menu.Add(new Forms.ToolStripSeparator());
                menu.Add("退出应用",null,delegate {Exit();});
                e.Cancel=false;
            };
            Get<Button>("Quit").Click+=delegate {Exit();};
            Get<Button>("ClearLog").Click+=delegate {log.Clear();};
            Get<Button>("CopyLog").Click+=delegate {if(log.Text.Length>0) Clipboard.SetText(log.Text);};
            Get<Button>("Add").Click+=delegate {Edit(null);};
            Get<Button>("ToggleAll").Click+=delegate {
                bool stop=tunnels.All(t=>t.Active);
                foreach(var t in tunnels) {if (stop) t.Stop();else if (!t.Active) t.Start();}
            };
            Get<Button>("CheckLocal").Click+=delegate {CheckLocal();};
            var startup=Get<CheckBox>("Startup");
            using (var run=Registry.CurrentUser.OpenSubKey(RunKey))
                startup.IsChecked=run!=null && run.GetValue("ProxyBridge")!=null;
            startup.Click+=delegate {
                try {
                    using (var run=Registry.CurrentUser.CreateSubKey(RunKey)) {
                        if (startup.IsChecked==true) run.SetValue("ProxyBridge","\""+exe+"\" --tray");
                        else run.DeleteValue("ProxyBridge",false);
                    }
                    Log(startup.IsChecked==true?"已开启登录后启动到托盘":"已关闭开机启动");
                } catch(Exception e){startup.IsChecked=startup.IsChecked!=true;Log(e.Message);}
            };
            RefreshCards();
            Log("已加载 "+tunnels.Count+" 台设备"+(tunnels.Count>0?"，默认设备 "+settings.defaultProfile:""));
            timer.Tick+=delegate {RefreshLocal();};
            timer.Start();
            RefreshLocal();
        }
        public void Restore() {
            window.Show();window.WindowState=WindowState.Normal;window.Activate();
        }
        public void Exit() {
            if (closing) return;
            closing=true;timer.Stop();
            foreach (var t in tunnels) t.Stop();
            tray.Visible=false;tray.Dispose();
            Application.Current.Shutdown();
        }
        public void Log(string text) {
            if(closing)return;
            if(log.LineCount>350) log.Text=log.Text.Substring(log.Text.Length/2);
            log.AppendText(DateTime.Now.ToString("HH:mm:ss")+"   "+text+Environment.NewLine);
            log.ScrollToEnd();
        }
        int CurrentPort() {
            var board=settings.profiles.FirstOrDefault(b=>b.name==settings.defaultProfile);
            return board==null ? Settings.SystemPort()??7890 : board.Port;
        }
        async void RefreshLocal() {
            if (busy || closing) return;
            busy=true;
            try {
                var next=Settings.SystemPort();
                if(next!=systemPort) {
                    systemPort=next;
                    Log(next.HasValue?"系统代理已切换到 "+next:"系统代理已关闭，使用设备配置端口");
                    foreach(var t in tunnels) if (t.Active && t.Device.followSystem && t.Device.Port!=t.LocalPort) t.Stop(true);
                }
                int port=CurrentPort();
                bool ok=await Tunnel.PortOpen(port);
                if (closing) return;
                Get<System.Windows.Shapes.Ellipse>("LocalDot").Fill=Ui.Color(ok?"#4DE3BB":"#FF9A88");
                Get<TextBlock>("LocalAddress").Text="127.0.0.1:"+port;
                Get<TextBlock>("LocalLabel").Text=ok?"本机代理可用":"本机端口未响应";
                foreach(var update in updates.Values)update();
            } finally {busy=false;}
        }
        async void CheckLocal() {
            var check=Get<Button>("CheckLocal");
            check.IsEnabled=false;check.Content="检测中…";
            int port=CurrentPort();
            try {
                using (var p=Children.Start("curl.exe","-q -sS -I -o NUL -w %{http_code} --proxy http://127.0.0.1:"+port+" --noproxy localhost --connect-timeout 5 --max-time 12 https://chatgpt.com/",null)) {
                    var output=p.StandardOutput.ReadToEndAsync();
                    var errors=p.StandardError.ReadToEndAsync();
                    await Task.Run(()=>p.WaitForExit());
                    string status=await output;
                    string err=await errors;
                    Log("本机 "+port+" → chatgpt.com  "+(p.ExitCode==0?"HTTP "+status:err.Trim()));
                }
            } catch(Exception e){Log(e.Message);}
            finally {check.IsEnabled=true;check.Content="检测代理";}
        }
        void Edit(Tunnel item) {
            bool def;
            var old=item==null?null:item.Device;
            var next=Ui.Edit(window,settings,old,out def);
            if (next==null)return;
            var cfg=new Settings{defaultProfile=def?next.name:settings.defaultProfile,profiles=settings.profiles.ToList()};
            if (old==null)cfg.profiles.Add(next);
            else cfg.profiles[cfg.profiles.IndexOf(old)]=next;
            Commit(cfg,"已保存设备 "+next.name);
        }
        void Delete(Tunnel item) {
            if(MessageBox.Show(window,"确定删除设备 “"+item.Device.name+"” 吗？","删除设备",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            var cfg=new Settings{defaultProfile=settings.defaultProfile,profiles=settings.profiles.Where(b=>b!=item.Device).ToList()};
            if (cfg.defaultProfile==item.Device.name) cfg.defaultProfile=cfg.profiles.Count==0?null:cfg.profiles[0].name;
            Commit(cfg,"已删除设备 "+item.Device.name);
        }
        void Commit(Settings cfg,string message) {
            try {cfg.Save();}
            catch(Exception e) {MessageBox.Show(window,e.Message,"保存失败");return;}
            settings=cfg;
            RefreshCards();RefreshLocal();Log(message);
        }
        void RefreshCards() {
            var panel=Get<StackPanel>("Cards");
            panel.Children.Clear();updates.Clear();
            var old=tunnels.ToList();
            tunnels.Clear();
            foreach (var b in settings.profiles.OrderByDescending(b=>b.name==settings.defaultProfile)) {
                var item=old.FirstOrDefault(t=>t.Device==b)??new Tunnel(b,Log);
                tunnels.Add(item);
                item.Changed=delegate {if(!closing) UpdateAll();};
                panel.Children.Add(Card(item));
            }
            if(tunnels.Count==0)panel.Children.Add(Ui.Text("点击「添加设备」配置第一台远端主机",14,"#A3B4C7"));
            UpdateAll();
        }
        void UpdateAll() {
            int alive=tunnels.Count(t=>t.Ready);
            Get<TextBlock>("Count").Text=alive+" / "+tunnels.Count+"  台已连接";
            tray.Text="ProxyBridge · "+alive+" / "+tunnels.Count+" 台已连接";
            var button=Get<Button>("ToggleAll");
            button.IsEnabled=tunnels.Count>0;
            bool stop=tunnels.All(t=>t.Active);
            button.Content=stop?"全部断开":"全部连接";
            button.Visibility=tunnels.Count<2?Visibility.Collapsed:Visibility.Visible;
            foreach(var refresh in updates.Values)refresh();
        }
        void Toggle(Tunnel t) {if(t.Active)t.Stop();else t.Start();}
        Border Card(Tunnel t) {
            var b=t.Device;
            var card=new Border{Background=Ui.Color("#192231"),BorderBrush=Ui.Color("#2A374A"),BorderThickness=new Thickness(1),
                Padding=new Thickness(19,15,17,15),CornerRadius=new CornerRadius(11),Margin=new Thickness(0,0,0,10)};
            var root=new StackPanel();card.Child=root;
            var top=new DockPanel();root.Children.Add(top);
            var actions=new StackPanel{Orientation=Orientation.Horizontal};
            DockPanel.SetDock(actions,Dock.Right);top.Children.Add(actions);
            var edit=Ui.Button("编辑",()=>Edit(t));
            var more=Ui.Button("•••",delegate {});
            more.ToolTip="更多操作";more.Padding=new Thickness(10,5,10,5);
            var menu=new ContextMenu();
            var del=new MenuItem{Header="删除设备"};
            del.Click+=delegate {Delete(t);};
            menu.Items.Add(del);
            more.Click+=delegate {menu.PlacementTarget=more;menu.IsOpen=true;};
            var ping=Ui.Button("Ping",t.PingDevice);
            ping.Padding=new Thickness(11,5,11,5);
            ping.ToolTip="从本机向远端发送一次 ICMP 请求，测量往返延迟";
            var probe=Ui.Button("检测远端",t.CheckRemote);
            var toggle=Ui.Button("连接",()=>Toggle(t));
            toggle.MinWidth=86;
            actions.Children.Add(edit);actions.Children.Add(more);actions.Children.Add(ping);actions.Children.Add(probe);actions.Children.Add(toggle);
            var title=new StackPanel{Orientation=Orientation.Horizontal};
            var name=Ui.Text(b.name,18,"#F2F7FF");name.FontWeight=FontWeights.SemiBold;name.MaxWidth=165;name.ToolTip=b.name;
            title.Children.Add(name);
            if(b.name==settings.defaultProfile) {
                var label=Ui.Text("默认",11,"#ADCBFF");
                title.Children.Add(new Border{Child=label,Background=Ui.Color("#263B59"),CornerRadius=new CornerRadius(4),
                    Padding=new Thickness(7,2,7,2),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)});
            }
            var state=Ui.Text("",13,"#B2BECD");state.Margin=new Thickness(14,0,0,0);title.Children.Add(state);
            top.Children.Add(title);
            var target=Ui.Text(b.Target+":"+b.sshPort,14,"#B7C7DD");
            target.FontFamily=new FontFamily("Consolas");target.ToolTip=target.Text;
            var addressLine=new StackPanel{Orientation=Orientation.Horizontal};
            target.MaxWidth=410;
            addressLine.Children.Add(target);
            var latency=Ui.Text("",12,"#99B1C9");
            latency.Margin=new Thickness(15,0,0,0);
            addressLine.Children.Add(latency);
            root.Children.Add(addressLine);
            var rule=new Border{Height=1,Background=Ui.Color("#2B3749"),Margin=new Thickness(0,13,0,11)};
            root.Children.Add(rule);
            var line=new DockPanel();
            var policy=Ui.Text(b.autoReconnect?"自动重连 · "+b.maxRetries+" 次":"手动重连",12,"#98ACC5");
            DockPanel.SetDock(policy,Dock.Right);line.Children.Add(policy);
            var route=Ui.Text("",13,"#C6D4E6");line.Children.Add(route);root.Children.Add(line);
            var detail=Ui.Text("",12,"#A9BED3");detail.Margin=new Thickness(0,8,0,0);root.Children.Add(detail);
            updates[t]=()=>{
                state.Text="●  "+t.State;
                state.Foreground=Ui.Color(t.Ready?"#53DFBA":t.Active?"#F5C06F":t.State=="连接异常"?"#FF998B":"#9AACC1");
                route.Text="远端  127.0.0.1:"+b.remoteProxyPort+"    →    本机  127.0.0.1:"+(t.Active?t.LocalPort:b.Port)+(b.followSystem && systemPort.HasValue?"    ·    跟随系统":"");
                toggle.Content=t.Active?(t.Ready?"断开":"取消"):"连接";
                if(t.Active) {toggle.Background=Ui.Color("#462D37");toggle.Foreground=Ui.Color("#FFB3B3");}
                else Ui.Accent(toggle);
                ping.IsEnabled=!t.Pinging;
                latency.Text=t.PingResult;
                latency.Foreground=Ui.Color(t.Pinging?"#99B1C9":t.PingOk?"#5CD8BC":"#FFAB93");
                probe.IsEnabled=t.Ready && !t.Checking;
                probe.ToolTip=t.Ready?"通过远端转发端口访问 ChatGPT":"连接后可检测";
                edit.IsEnabled=more.IsEnabled=!t.Active;
                edit.ToolTip=t.Active?"断开后可编辑":null;
                detail.Text=t.Detail;detail.ToolTip=t.Detail;
                detail.Foreground=Ui.Color(t.Detail.Contains("HTTP 200")?"#5CD8BC":t.Detail.Contains("失败") || t.State=="连接异常"?"#FDA299":"#A9BED3");
                detail.Visibility=t.Detail.Length==0?Visibility.Collapsed:Visibility.Visible;
            };
            return card;
        }
    }
}
