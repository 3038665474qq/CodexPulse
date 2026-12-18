# CodexPulse

**在 Windows 上查看 Codex 的 Token 吞吐速度。** 面板每 2 秒检查本机日志，显示生成速度、全程速度、首 Token 延迟和累计输出，无需配置 API Key。

**[下载 Windows x64 版](https://github.com/3038665474qq/CodexPulse/releases/latest/download/CodexPulse-win-x64.exe)** · [查看最新 Release](https://github.com/3038665474qq/CodexPulse/releases/latest)

![CodexPulse 主面板，包含实时读数、速度趋势和请求明细，示例采用合成数据](docs/screenshots/dashboard.png)

## 下载与运行

在 Windows x64 上下载并双击 EXE。打开 Codex 并完成一次请求后，相应记录会出现在面板里。

| 文件 | 适用场景 |
| --- | --- |
| [CodexPulse-win-x64.exe](https://github.com/3038665474qq/CodexPulse/releases/latest/download/CodexPulse-win-x64.exe) | 内置 .NET 10 运行时，可以直接运行 |
| [CodexPulse-win-x64-framework-dependent.exe](https://github.com/3038665474qq/CodexPulse/releases/latest/download/CodexPulse-win-x64-framework-dependent.exe) | 体积更小，适合已安装 [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) 的电脑 |
| [SHA256SUMS.txt](https://github.com/3038665474qq/CodexPulse/releases/latest/download/SHA256SUMS.txt) | 两个 EXE 的 SHA-256 校验值 |

## 查看速度

- **生成速度**按模型请求统计输出速度，使用流式输出事件计时。**全程速度**按已结束回合统计，包含工具执行与等待。
- 在 **5 分钟、15 分钟、1 小时**之间切换。可以查看本机全部会话，也可以在下拉框选择指定会话或双击表格中的一行。全部会话包含子任务。
- 悬停趋势图查看当时的速度，悬停请求行查看输入、缓存、输出和推理用量。读数旁显示该条计时已有多久。
- **Ctrl+M** 切换悬浮窗，**Ctrl+T** 切换置顶，**F1** 查看统计说明。关闭窗口后停止监控。

<img src="docs/screenshots/compact.png" alt="CodexPulse 悬浮窗，可显示最新速度和趋势。示例使用合成数据" width="340">

## 统计口径与隐私

生成速度使用 Codex 记录的输出 Token 数，包含推理和工具调用文本。时间按同一请求首段开始到末段结束的日志估算。计时缺失或不足 0.5 秒时，表中显示 `—`，对应 Token 仍计入累计输出。平均速率按有效样本的总输出除以总耗时计算。

首 Token 延迟取所选时间内已结束回合的均值。计时在 Codex 写入用量后更新，网络缓冲和批量写入可能影响单次读数。若生成计时缺失，可以切到全程速度查看已结束的回合。

程序读取 `CODEX_HOME` 或默认的 `%USERPROFILE%\.codex` 下的会话日志、索引与事件库。程序不会联网、上传数据、保存聊天正文或修改 Codex 设置。

## 从源码构建

在 Windows x64 上安装 [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)，然后在仓库根目录运行以下命令。

```powershell
dotnet publish .\TokenPulse\TokenPulse.csproj -c Release -o .\publish
.\publish\CodexPulse.exe
```

要打包内置 .NET 运行时的单文件版本，运行以下命令。

```powershell
dotnet publish .\TokenPulse\TokenPulse.csproj -c Release -r win-x64 --self-contained true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\publish\portable
```

数据测试包含合成日志和本机只读检查。界面测试需要本机有近期 Codex 请求和已结束回合，测试截图保存到 `work/`。

```powershell
dotnet run --project .\ReaderTests -c Release
New-Item -ItemType Directory -Path .\work -Force
dotnet run --project .\UiTest -c Release
```
