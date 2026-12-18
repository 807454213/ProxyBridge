using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace ProxyBridge {
    static class Ui {
        public static Brush Color(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }
        public static TextBlock Text(string s, double size, string color) {
            return new TextBlock{Text=s,FontSize=size,Foreground=Color(color),VerticalAlignment=VerticalAlignment.Center,
                TextTrimming=TextTrimming.CharacterEllipsis};
        }
        public static Button Button(string name,Action onClick) {
            var button=new Button{Content=name,Margin=new Thickness(7,0,0,0),VerticalAlignment=VerticalAlignment.Center};
            button.Click+=(sender,e)=>onClick();
            return button;
        }
        public static void Accent(Button b) { b.Background=Color("#52E0C4"); b.Foreground=Color("#092C2D");b.FontWeight=FontWeights.SemiBold; }
        public static Window Dialog(Window owner,string title,double width) {
            var d=new Window { Title=title, Owner=owner, Width=width, SizeToContent=SizeToContent.Height,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=owner.Background,Foreground=owner.Foreground,
                FontFamily=owner.FontFamily,FontSize=13,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false };
            d.Resources=owner.Resources;
            d.SourceInitialized+=delegate {Program.DarkTitle(d);};
            return d;
        }
        public static Board Edit(Window owner,Settings settings,Board old,out bool makeDefault) {
            var d=Dialog(owner,old==null ? "添加设备" : "编辑设备",500);
            var panel=new StackPanel{Margin=new Thickness(24,20,24,22)};
            d.Content=panel;
            var b=old??new Board{localProxyPort=Settings.SystemPort()??7890};
            var fields=new List<TextBox>();
            Action<string,string,string,string> row=(label,value,label2,value2)=>{
                var grid=new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new Thickness(-6,0,-6,12)};
                foreach (var pair in new[]{new[]{label,value},new[]{label2,value2}}) {
                    var group=new StackPanel{Margin=new Thickness(6,0,6,0)};
                    group.Children.Add(Text(pair[0],12,"#B5C5DC"));
                    var input=new TextBox{Text=pair[1]??"",Margin=new Thickness(0,5,0,0)};
                    System.Windows.Automation.AutomationProperties.SetName(input,pair[0]);
                    fields.Add(input);
                    group.Children.Add(input);
                    grid.Children.Add(group);
                }
                panel.Children.Add(grid);
            };
            row("设备名称",b.name,"SSH 用户",b.user);
            row("主机 IP 或 SSH 别名",b.host,"SSH 端口",b.sshPort.ToString());
            row("本机代理端口",b.localProxyPort.ToString(),"远端监听端口",b.remoteProxyPort.ToString());
            var follow=new CheckBox{Content="跟随系统代理，未检测到时使用填写的端口",IsChecked=b.followSystem,Margin=new Thickness(0,2,0,16)};
            panel.Children.Add(follow);
            var auto=new CheckBox{Content="断线自动重连",IsChecked=b.autoReconnect,Margin=new Thickness(0,0,0,12)};
            panel.Children.Add(auto);
            row("最多重试次数",b.maxRetries.ToString(),"重试间隔（秒）",b.retryDelaySeconds.ToString());
            var def=new CheckBox{Content="设为默认设备",IsChecked=settings.profiles.Count==0 || settings.defaultProfile==b.name};
            def.IsEnabled=def.IsChecked!=true;
            panel.Children.Add(def);
            var message=Text("",12,"#FFA49F");message.Margin=new Thickness(0,9,0,9);message.MinHeight=18;
            panel.Children.Add(message);
            var bar=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            var cancel=Button("取消",()=>d.Close());cancel.IsCancel=true;
            bar.Children.Add(cancel);
            Board result=null;
            var save=Button("保存",()=>{
                try {
                    var data=fields.Select(t=>t.Text.Trim()).ToArray();
                    var next=new Board{name=data[0],user=data[1],host=data[2],sshPort=Int32.Parse(data[3]),
                        localProxyPort=Int32.Parse(data[4]),remoteProxyPort=Int32.Parse(data[5]),followSystem=follow.IsChecked==true,
                        autoReconnect=auto.IsChecked==true,maxRetries=Int32.Parse(data[6]),retryDelaySeconds=Int32.Parse(data[7])};
                    next.Validate(settings.profiles.Where(p=>p!=old));
                    result=next;
                    d.DialogResult=true;
                } catch (FormatException) {message.Text="端口、重试次数和间隔请填写整数。";}
                  catch (Exception e) {message.Text=e.Message;}
            });
            Accent(save);save.IsDefault=true;
            bar.Children.Add(save);
            panel.Children.Add(bar);
            d.ContentRendered+=delegate {fields[0].Focus();};
            d.ShowDialog();
            makeDefault=def.IsChecked==true;
            return result;
        }
        public static int Ask(string target,string prompt) {
            bool confirm=prompt.Contains("yes/no") || Environment.GetEnvironmentVariable("SSH_ASKPASS_PROMPT")=="confirm";
            var d=new Window{Title="ProxyBridge · SSH",Width=480,SizeToContent=SizeToContent.Height,
                WindowStartupLocation=WindowStartupLocation.CenterScreen,Topmost=true,ResizeMode=ResizeMode.NoResize,
                Background=Color("#151F2D"),Foreground=Brushes.White,FontFamily=new FontFamily("Microsoft YaHei UI")};
            var stack=new StackPanel{Margin=new Thickness(22)};
            d.Content=stack;
            stack.Children.Add(Text(target,17,"#55DFCA"));
            var label=Text(prompt,13,"#DBE7F7");
            label.TextWrapping=TextWrapping.Wrap;label.Margin=new Thickness(0,14,0,10);stack.Children.Add(label);
            var pass=new PasswordBox{Padding=new Thickness(9),Margin=new Thickness(0,0,0,12)};
            if (!confirm) stack.Children.Add(pass);
            var bar=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            var cancel=Button("取消",()=>d.Close());cancel.IsCancel=true;cancel.Width=76;
            var ok=Button(confirm?"确认指纹":"确定",()=>d.DialogResult=true);ok.IsDefault=true;ok.Width=88;
            bar.Children.Add(cancel);bar.Children.Add(ok);stack.Children.Add(bar);
            d.ContentRendered+=delegate {if (!confirm) pass.Focus();};
            if (d.ShowDialog()!=true) return 1;
            using (var stream=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false))) {
                stream.WriteLine(confirm?"yes":pass.Password);
            }
            pass.Clear();
            return 0;
        }
    }
}
