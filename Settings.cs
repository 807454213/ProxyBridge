using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ProxyBridge {
    public class Board {
        public string name, host, user;
        public int sshPort = 22, localProxyPort = 7890, remoteProxyPort = 17898;
        public bool autoReconnect = true, followSystem = true;
        public int maxRetries = 3, retryDelaySeconds = 15;
        [ScriptIgnore] public string Target { get { return user + "@" + host; } }
        [ScriptIgnore] public int Port { get { return followSystem ? Settings.SystemPort() ?? localProxyPort : localProxyPort; } }

        public void Validate(IEnumerable<Board> others) {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 48 || name.Any(Char.IsControl))
                throw new Exception("请填写 1 至 48 个字符的设备名称。");
            if (!Regex.IsMatch(user ?? "", @"\A[A-Za-z_][A-Za-z0-9_.-]*\$?\z") ||
                !Regex.IsMatch(host ?? "", @"\A[A-Za-z0-9][A-Za-z0-9_.:-]*\z"))
                throw new Exception("请检查用户名和主机地址，可填写 IP 或 SSH 别名。");
            if (new[]{sshPort,localProxyPort,remoteProxyPort}.Any(n=>n<1 || n>65535))
                throw new Exception("端口必须在 1 至 65535 之间。");
            if (maxRetries<0 || maxRetries>100 || retryDelaySeconds<1 || retryDelaySeconds>60)
                throw new Exception("重试次数应为 0 至 100，间隔应为 1 至 60 秒。");
            foreach (var other in others) {
                if (String.Equals(other.name,name,StringComparison.OrdinalIgnoreCase))
                    throw new Exception("设备名称重复。");
                if (String.Equals(other.host,host,StringComparison.OrdinalIgnoreCase) &&
                    sshPort==other.sshPort && remoteProxyPort==other.remoteProxyPort)
                    throw new Exception("同一台设备的远端监听端口重复。");
            }
        }
    }

    public class Settings {
        public string defaultProfile;
        public List<Board> profiles = new List<Board>();
        static readonly string FileName = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"config.json");
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static Settings Load() {
            if (!File.Exists(FileName)) return new Settings();
            var s=Json.Deserialize<Settings>(File.ReadAllText(FileName,Encoding.UTF8));
            if (s==null || s.profiles==null) throw new Exception("设备列表格式错误。");
            for (int i=0;i<s.profiles.Count;i++) s.profiles[i].Validate(s.profiles.Take(i));
            if (s.profiles.Count>0 && !s.profiles.Any(b=>b.name==s.defaultProfile))
                s.defaultProfile=s.profiles[0].name;
            return s;
        }
        public void Save() {
            string tmp=FileName+".tmp";
            File.WriteAllText(tmp,Json.Serialize(this),new UTF8Encoding(false));
            if (File.Exists(FileName)) File.Replace(tmp,FileName,FileName+".bak");
            else File.Move(tmp,FileName);
        }
        public static int? SystemPort() {
            using (var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings")) {
                if (key==null || Convert.ToInt32(key.GetValue("ProxyEnable",0))!=1) return null;
                var list=Convert.ToString(key.GetValue("ProxyServer","")).Split(';');
                foreach (var prefix in new[]{"https=","http=",""}) {
                    foreach (string value in list) {
                        string entry=value.Trim();
                        if (!entry.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) continue;
                        var match=Regex.Match(entry.Substring(prefix.Length),@"^(?:http://)?(?:127\.0\.0\.1|localhost):(\d{1,5})/?$",RegexOptions.IgnoreCase);
                        if (!match.Success) continue;
                        int p=Int32.Parse(match.Groups[1].Value);
                        if (p>0 && p<=65535) return p;
                    }
                }
            }
            return null;
        }
    }
}
