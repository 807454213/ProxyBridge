using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace ProxyBridge {
    // Keep child processes attached to the lifetime of the application.
    static class Children {
        [DllImport("kernel32.dll")] static extern IntPtr CreateJobObject(IntPtr attr,string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job,int kind,IntPtr data,uint size);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
        static readonly IntPtr Job = CreateJobObject(IntPtr.Zero,null);
        static Children() {
            // JOBOBJECT_EXTENDED_LIMIT_INFORMATION for the x64 build.
            byte[] limits=new byte[144];
            BitConverter.GetBytes(0x2000).CopyTo(limits,16);
            var ptr=Marshal.AllocHGlobal(limits.Length);
            try {
                Marshal.Copy(limits,0,ptr,limits.Length);
                if (!SetInformationJobObject(Job,9,ptr,(uint)limits.Length)) throw new Exception("无法初始化进程管理。");
            } finally { Marshal.FreeHGlobal(ptr); }
        }
        public static Process Start(string tool,string args,Board board) {
            string exe=Path.Combine(Environment.SystemDirectory,tool);
            var info=new ProcessStartInfo(exe,args) {
                CreateNoWindow=true,UseShellExecute=false,RedirectStandardError=true,RedirectStandardOutput=true,RedirectStandardInput=true
            };
            if (board!=null) {
                info.EnvironmentVariables["SSH_ASKPASS"]=System.Reflection.Assembly.GetExecutingAssembly().Location;
                info.EnvironmentVariables["SSH_ASKPASS_REQUIRE"]="force";
                info.EnvironmentVariables["DISPLAY"]="localhost:0";
                info.EnvironmentVariables["PROXYBRIDGE_PROMPT"]=board.Target;
            }
            Process p=Process.Start(info);
            try {
                if (!p.HasExited && !AssignProcessToJobObject(Job,p.Handle) && !p.HasExited)
                    throw new Exception("无法管理 SSH 子进程。");
                p.StandardInput.Close();
                return p;
            } catch { Stop(p); p.Dispose(); throw; }
        }
        public static void Stop(Process p) {
            if (p==null) return;
            try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) {} catch (System.ComponentModel.Win32Exception) {}
        }
    }

    class Tunnel {
        const string Ssh=@"OpenSSH\ssh.exe";
        const string Common=" -o ConnectTimeout=8 -o ServerAliveInterval=15 -o ServerAliveCountMax=3 -o ControlMaster=no -o ControlPath=none -o ForkAfterAuthentication=no -o RemoteCommand=none ";
        public readonly Board Device;
        public int LocalPort;
        public string State="未连接", Detail="";
        public bool Active, Ready, Checking;
        public bool Pinging, PingOk;
        public string PingResult="";
        public DateTime ConnectedSince;
        public Action Changed=delegate {};
        readonly Action<string> log;
        Process ssh,probe;
        CancellationTokenSource cancel;
        bool restart;
        public Tunnel(Board b,Action<string> write) { Device=b; log=s=>write("["+b.name+"]  "+s); }
        async Task<string> PingHost() {
            IPAddress address;
            if (IPAddress.TryParse(Device.host,out address)) return Device.host;
            // Resolve SSH aliases locally without opening an SSH session.
            using (var config=Children.Start(Ssh,"-G -p "+Device.sshPort+" "+Device.Target,null)) {
                var output=config.StandardOutput.ReadToEndAsync();
                var errors=config.StandardError.ReadToEndAsync();
                if (!await Task.Run(()=>config.WaitForExit(3000))) {
                    Children.Stop(config);
                    throw new TimeoutException("解析 SSH 别名超时");
                }
                await errors;
                foreach (string line in (await output).Split('\n')) {
                    if (line.StartsWith("hostname ",StringComparison.OrdinalIgnoreCase))
                        return line.Substring(9).Trim();
                }
                return Device.host;
            }
        }
        public async void PingDevice() {
            if (Pinging) return;
            Pinging=true;
            PingOk=false;
            PingResult="正在 Ping…";
            Changed();
            string host=Device.host;
            try {
                host=await PingHost();
                using (var ping=new Ping()) {
                    var reply=await ping.SendPingAsync(host,2500);
                    PingOk=reply.Status==IPStatus.Success;
                    if (PingOk) PingResult="Ping  "+(reply.RoundtripTime==0?"<1":reply.RoundtripTime.ToString())+" ms";
                    else if (reply.Status==IPStatus.TimedOut) PingResult="Ping 超时";
                    else if (reply.Status==IPStatus.DestinationHostUnreachable) PingResult="Ping 主机不可达";
                    else if (reply.Status==IPStatus.DestinationNetworkUnreachable) PingResult="Ping 网络不可达";
                    else PingResult="Ping  "+reply.Status;
                }
                log(host+"  ·  "+PingResult);
            } catch (Exception ex) {
                PingResult=ex is TimeoutException ? ex.Message : "Ping 失败";
                log(host+"  ·  "+PingResult+"  "+ex.GetBaseException().Message);
            } finally {
                Pinging=false;
                Changed();
            }
        }
        void Status(string state,string detail) {
            State=state; Detail=detail;
            log(state+(detail.Length>0 ? " · "+detail : ""));
            Changed();
        }
        public static async Task<bool> PortOpen(int port) {
            using (var client=new TcpClient()) {
                try {
                    var task=client.ConnectAsync("127.0.0.1",port);
                    if (await Task.WhenAny(task,Task.Delay(1800))!=task) return false;
                    await task;
                    return true;
                } catch (SocketException) {return false;}
            }
        }
        public void Stop(bool reconnect=false) {
            restart=reconnect;
            if (!Active) return;
            cancel.Cancel();
            Children.Stop(probe);
            Children.Stop(ssh);
        }
        public async void Start() {
            if (Active) return;
            Active=true;
            cancel=new CancellationTokenSource();
            var token=cancel.Token;
            int retry=0;
            try {
                while (!token.IsCancellationRequested) {
                    Ready=false;
                    LocalPort=Device.Port;
                    Status("连接中","本机端口 "+LocalPort);
                    bool fatal=false;
                    string reason="SSH 连接已结束";
                    if (!await PortOpen(LocalPort)) reason="本机代理端口 "+LocalPort+" 无法连接";
                    else {
                        token.ThrowIfCancellationRequested();
                        string forward="127.0.0.1:"+Device.remoteProxyPort+":127.0.0.1:"+LocalPort;
                        string args="-v -n -N -T -p "+Device.sshPort+Common+
                            "-o ExitOnForwardFailure=yes -o StrictHostKeyChecking=ask -o NumberOfPasswordPrompts=2 -R "+forward+" "+Device.Target;
                        using (var child=Children.Start(Ssh,args,Device)) {
                            ssh=child;
                            var output=child.StandardOutput.ReadToEndAsync();
                            string line;
                            while ((line=await child.StandardError.ReadLineAsync())!=null) {
                                if (token.IsCancellationRequested) break;
                                if (line.Contains("remote forward success for: listen 127.0.0.1:"+Device.remoteProxyPort+", connect 127.0.0.1:"+LocalPort)) {
                                    Ready=true;
                                    ConnectedSince=DateTime.Now;
                                    Status("转发成功","远端端口 "+Device.remoteProxyPort+" 已监听");
                                    System.Media.SystemSounds.Asterisk.Play();
                                    CheckRemote();
                                } else if (!line.StartsWith("debug") && !line.StartsWith("OpenSSH_") && !line.StartsWith("Authenticated to ") && !String.IsNullOrWhiteSpace(line)) {
                                    log(line);
                                    if (line.Contains("remote port forwarding failed")) { reason="远端端口被占用或禁止转发"; fatal=true; }
                                    else if (line.Contains("Permission denied") || line.Contains("Host key verification failed") || line.Contains("HOST IDENTIFICATION HAS CHANGED")) { reason="请检查 SSH 身份或主机指纹"; fatal=true; }
                                    else if (!fatal && line.StartsWith("ssh:")) reason=line.Substring(4).Trim();
                                }
                            }
                            await Task.Run(()=>child.WaitForExit());
                            await output;
                            ssh=null;
                            if (!fatal && reason=="SSH 连接已结束") reason+="，退出码 "+child.ExitCode;
                        }
                    }
                    if (Ready && (DateTime.Now-ConnectedSince).TotalMinutes>=1) retry=0;
                    Ready=false;
                    Children.Stop(probe);
                    token.ThrowIfCancellationRequested();
                    if (fatal || !Device.autoReconnect || retry>=Device.maxRetries) {
                        Status("连接异常",reason);
                        break;
                    }
                    retry++;
                    Status("等待重连",reason+" · "+Device.retryDelaySeconds+" 秒后重试 "+retry+"/"+Device.maxRetries);
                    await Task.Delay(Device.retryDelaySeconds*1000,token);
                }
            } catch (OperationCanceledException) {}
              catch (Exception e) { if (!token.IsCancellationRequested) Status("连接异常",e.Message); }
            finally {
                Children.Stop(ssh); ssh=null; Children.Stop(probe);
                Ready=false; Active=false;
                if (token.IsCancellationRequested) Status("未连接","已停止转发");
                cancel.Dispose();
                Changed();
                if (restart) { restart=false; Start(); }
            }
        }

        public async void CheckRemote() {
            if (!Ready || Checking) return;
            Checking=true;
            var session=ssh;
            Detail="正在检测远端 HTTPS…";
            Changed();
            try {
                string command="curl -q -sS -I -o /dev/null -w '%{http_code}' --proxy http://127.0.0.1:"+Device.remoteProxyPort+
                    " --noproxy localhost --connect-timeout 5 --max-time 12 https://chatgpt.com/";
                string args="-n -T -p "+Device.sshPort+Common+"-o BatchMode=yes -o StrictHostKeyChecking=yes -o ClearAllForwardings=yes "+Device.Target+" "+command;
                using (var child=Children.Start(Ssh,args,null)) {
                    probe=child;
                    var output=child.StandardOutput.ReadToEndAsync();
                    var error=child.StandardError.ReadToEndAsync();
                    bool finished=await Task.Run(()=>child.WaitForExit(23000));
                    if (!finished) Children.Stop(child);
                    string result=(await output).Trim(),err=(await error).Trim();
                    if (ssh!=session || !Ready) return;
                    if (!finished) Detail="远端检测超时";
                    else if (child.ExitCode==255) Detail="远端检测需要 SSH 免密登录";
                    else if (child.ExitCode!=0) Detail="远端 HTTPS 检测失败";
                    else if (result.EndsWith("200")) Detail="远端 HTTPS 正常 · HTTP 200";
                    else Detail="远端 HTTPS 返回 "+result;
                    if (err.Length>0) log(err);
                    log(Detail);
                }
            } catch(Exception ex) { if (ssh==session && Ready) {Detail="远端检测失败"; log(ex.Message);} }
            finally {probe=null; Checking=false; Changed();}
        }
    }
}
