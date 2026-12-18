# ProxyBridge

**[直接下载最新版 ProxyBridge.exe（Windows 64 位）](https://github.com/807454213/ProxyBridge/releases/latest/download/ProxyBridge.exe)**

![ProxyBridge 主界面（示例数据），显示 SSH 转发状态、Ping 延迟和连接日志](docs/images/proxybridge.png)

Windows 桌面端 SSH 反向端口转发工具。远端设备可以通过 SSH 隧道使用 Windows 上的本地 HTTP 代理。支持多设备连接、断线重试、系统代理端口识别和托盘常驻。

## 构建

在 64 位 Windows 上准备 .NET Framework 4.8、Windows PowerShell、Windows OpenSSH 客户端和 curl。在项目根目录运行以下命令。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
.\outputs\ProxyBridge.exe
```

如果已从同一目录启动过程序，重新构建前请从托盘选择「退出应用」，以便替换可执行文件。

## 使用

1. 启动本机 HTTP 代理。在「添加设备」中填写 SSH 用户、主机地址或 SSH 别名以及端口。已有配置可在程序关闭时复制到 `outputs/config.json`。
2. 点击「连接」。例如，远端监听端口设为 `17898` 时，远端应用可使用 `http://127.0.0.1:17898`。开启「跟随系统代理」后，软件会优先使用识别到的 Windows 本机代理端口。
3. 点击「Ping」可从 Windows 测量主机的 ICMP 往返时间，无需建立隧道。「检测远端」通过独立的 SSH 会话在远端使用 curl 检查经隧道访问 ChatGPT 的结果，需要免交互登录和远端 curl。
4. 关闭窗口后程序继续在托盘运行。点击「断开」停止单台设备的转发，点击「退出应用」结束全部转发。

设备配置和备份保存在本机，Git 会忽略这些文件。
