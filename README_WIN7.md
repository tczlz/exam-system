# 考试系统 β2.2.3 · Windows 7 兼容分支

本分支把考试系统从 `.NET Framework 4.8` 降到 Windows 7 自带的 `.NET Framework 3.5`，用于在 Win7 SP1 上免安装运行。该版本使用独立的 β2.2.2 版本号，与 Win10/11 主版本分开管理、分开分发，安装包、程序集和运行目录不可混用。

## 与 main 分支的差异

- 目标框架：`v3.5`，WPF 3.5。
- 使用旧式 csproj + `.NET 3.5 MSBuild` + Roslyn `csc` 构建，不使用 SDK-style 工程和 `dotnet build`。
- 不使用 Costura.Fody；服务端和考试端的托管依赖随包放在 exe 同目录。
- 依赖替换：
  - `System.Data.SQLite` 使用 `lib/net20` 版本，原生 `SQLite.Interop.dll` 仍由 `NativeBootstrap` 嵌入并释放。
  - `DocumentFormat.OpenXml` 使用 `lib/net35`。
  - `PDFsharp / MigraDoc` 使用 `lib/net20`。
  - `SharpZipLib` 使用 `0.86.0` 的 `lib/20`。
  - 客户端 async/await 使用 `AsyncBridge.Net35 0.3.1` + `TaskParallelLibrary 1.0.2856` 的 `System.Threading.dll`。
- 代码兼容层：
  - `共享/Win7Compat.cs`：`TextCompat`、`PathCompat`、`WebCompat`、`XmlCompat`、`NetworkCompat`、128 位 `BigInteger`、`Stream.CopyTo` 扩展。
  - `服务端/ZipCompat35.cs`：用 SharpZipLib 实现项目所需的 `ZipArchive` 子集。
- WPF 3.5 不支持 `DropShadowEffect`，登录窗口已移除阴影；字体改用 Win7 自带的“微软雅黑”。

## 构建环境

- Windows 7 SP1 或更高版本。
- `.NET Framework 3.5`（Win7 默认自带）。
- `.NET Framework 3.5 的 MSBuild`：`C:\Windows\Microsoft.NET\Framework\v3.5\MSBuild.exe`。
- Roslyn 编译器：Visual Studio 的 `MSBuild\Current\Bin\Roslyn\csc.exe`，或任意可用的 Roslyn `csc.exe`。
- 本分支已把构建依赖放在 `win7_deps/`，不需要还原 NuGet。

如果本机 Roslyn 路径不同，构建时覆盖 `CscToolPath`：

```powershell
& 'C:\Windows\Microsoft.NET\Framework\v3.5\MSBuild.exe' `
  服务端\Server.Win7.csproj /p:Configuration=Release `
  /p:CscToolPath='C:\Program Files\Microsoft Visual Studio\18\Enterprise\MSBuild\Current\Bin\Roslyn'
```

## 构建

```powershell
$msb = 'C:\Windows\Microsoft.NET\Framework\v3.5\MSBuild.exe'
& $msb 服务端\Server.Win7.csproj /p:Configuration=Release
& $msb 客户端\Client.Win7.csproj /p:Configuration=Release
& $msb 启动器\Launcher.Win7.csproj /p:Configuration=Release
```

输出目录分别为：

- `服务端\bin\Release\ExamSystem.Server.exe`
- `客户端\bin\Release\ExamSystem.Client.exe`
- `启动器\bin\Release\ExamSystem.ServerManager.exe`

## 运行包结构

```text
考试系统_便携版_β2.2.2_Win7_2.2.2.04\
  ExamSystem.Server.exe
  ExamSystem.Server.exe.config
  ExamSystem.ServerManager.exe
  ExamSystem.ServerManager.exe.config
  DocumentFormat.OpenXml.dll
  ICSharpCode.SharpZipLib.dll
  MigraDoc.*.dll
  PdfSharp*.dll
  System.Data.SQLite.dll
  www\template\...
  考试端\
    ExamSystem.Client.exe
    ExamSystem.Client.exe.config
    AsyncBridge.dll
    System.Threading.dll
  使用说明.txt
```

首次启动会自动生成 `数据\`、`备份\`、`config.json` 和 `x64\` 或 `x86\` 下的 `SQLite.Interop.dll`。

## 已验证

在 .NET Framework 3.5 运行时上完成：

- 服务端启动、SQLite 建库与读写、HTTP 200。
- 教师登录、建考生、建题、组卷、发布、建场次、生成考试码、开考。
- 考试端连接、取卷、逐题作答、交卷、监控、结束考试、归档、三方校验。
- 阅卷评分、提交评阅、评阅后归档。
-  Word（OpenXML）和 PDF（PDFsharp/MigraDoc）资料包导出，ZIP 包结构正常。
- 成绩 CSV 导出。
- 题库/考生导入模板下载。
- 客户端 WPF 窗口与管理器窗口可正常打开。
- 程序集只引用 `mscorlib 2.0`、`System.Core 3.5`、`WPF 3.0` 等 Win7 自带程序集，不引用 .NET 4.x。

尚未在真实 Windows 7 物理机/虚拟机上做最终启动验收；发布前建议在目标 Win7 SP1 机器上再跑一次服务端启动和考试端登录。
