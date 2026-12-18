# 考试系统 β3.1.0

> 本版本为 Windows 10/11 主版本，功能与 Win7 兼容版 β3.1.0 完全一致（画板、公式工具、断联容错、归档 v2），仅运行时不同：本版用 .NET Framework 4.8，Win7 版用 .NET Framework 3.5。两版分开管理、分开分发，安装包和程序不可互换。

面向局域网的集中考试系统：服务端统一组卷、开考、阅卷和导出，考试端在 Windows 电脑上答题。适用于机房随堂测验、课程考试等场景。

## 主要功能

- 题库管理：文件夹、题型、题干与图片、选项、答案、解析
- 组卷与考试：试卷结构按题型设置大题、总分和小题数量，单场考试、考试码、开始/结束时间、自动判分
- 考生管理：学号、姓名、班级、登录密码、批量导入
- 在线作答：断网本机保存、恢复补交、答题卡、交卷锁定
- 作图与公式：考生答题时可用手写画板、也可插入数学公式；教师端出题时题干、选项、参考答案都能插图、插公式
- 断联容错：服务端意外下线时考试端静默继续作答与监考，恢复后自动补传、由教师确认结束时间，归档补录为 v2
- 阅卷评分：逐题评分、评语、自动保存、成绩汇总
- 成绩与导出：成绩页、按学号/姓名查询、成绩 Excel 导出、答卷 Word/PDF 导出
- 异常监控：浏览器、Word、PDF、文本、USB、中途退出、登录他人账号；定时截屏、服务端提示、考试端锁定与教师密码解锁
- 独立监考页：按学号排序，未登录、作弊、异常学生按发生顺序置顶并分色高亮，支持按学号/姓名搜索和停考/继续
- 系统重置：重置考试、试卷、考生名单、题库和全部重置均需验证服务器登录密码
- 归档管理：交卷、评阅、清场后自动归档；归档数据加密压缩存储，入口密码校验
- 网络设置：多网卡环境下列出 IPv4，虚拟网卡自动禁用，教师可选择考试码使用的服务端地址

## 目录结构

```text
ExamSystem.sln
共享/        公共协议、考试码、答案摘要、表格解析
服务端/      HTTP 服务、SQLite 数据库、教师端 Web、导出
客户端/      WPF 考试端
启动器/      Windows 服务端管理器
工具/        判分测试工具
docs/        需求文档
```

## 构建环境

- Windows 10/11
- .NET Framework 4.8 开发环境
- .NET SDK（支持 `net48` 构建）
- 首次构建需要还原 NuGet 包

## 构建

```powershell
dotnet build .\ExamSystem.sln -c Release
```

单独构建：

```powershell
dotnet build .\服务端\Server.csproj -c Release
dotnet build .\客户端\Client.csproj -c Release
dotnet build .\启动器\Launcher.csproj -c Release
```

## 运行

1. 启动 `服务端\bin\Release\net48\ExamSystem.Server.exe`。
2. 浏览器打开 `http://localhost:8080/`，首次使用先设置教师密码。
3. 在教师端创建题库、试卷并发布考试，获取考试码。
4. 启动 `客户端\bin\Release\net48\ExamSystem.Client.exe`，输入考试码、学号和密码登录。

服务端首次运行会在数据目录创建 SQLite 数据库；端口、数据目录等配置见 `config.json`。

## 运行包结构

```text
考试系统_便携版_β3.1.0_Win10\
  ExamSystem.Server.exe
  ExamSystem.Server.exe.config
  ExamSystem.ServerManager.exe
  ExamSystem.ServerManager.exe.config
  www\template\...
  考试端\
    ExamSystem.Client.exe
    ExamSystem.Client.exe.config
  使用说明.txt
```

服务端依赖库由 Costura 内嵌在 `ExamSystem.Server.exe` 里，无需随包携带 dll。首次启动会自动生成 `数据\`、`备份\`、`config.json` 和 SQLite 运行库。

## 画板（手写作图）

教师端题库编辑器（题干、选项）与考试端答题区都内置手写画板，保存后是白底 PNG，按 `[[img:id]]` 渲染。

- 教师端：`服务端\www\app.js`（画板窗口与笔迹逻辑）、`服务端\www\style.css`（`.bd-*` 样式）
- 考试端：`客户端\DrawingBoardWindow.xaml(.cs)`，插入后走 `UploadAnswerImageAsync`

## 公式工具（数学公式）

教师端题库编辑器与考试端答题区都内置公式工具，纯本地排版，不依赖 MathJax/KaTeX，也不需要浏览器。

- 入口
  - 教师端：题干工具栏“公式”、参考答案工具栏“公式”、每个选项右侧 `∑`（`openFormula`）。
  - 考试端：答题区按钮“公式（分式/根式/上下标）”，打开 WPF 窗口 `FormulaWindow`。
- 输入语法（LaTeX 小子集，`{}` 处自动落光标，中文可直接写）：
  `\frac{}{}`、`\sqrt{}`、`\sqrt[n]{}`、`^{}`、`_{}`、`\left( \right)`、`\text{}`、
  `\sum_{}^{}`、`\prod_{}^{}`、`\int_{}^{}`、`\oint`、希腊字母与常用运算符（`\pm \times \leq \geq \neq \approx \infty \to \lim` 等）。
- 面板：模板 20 项、符号 47 项、函数 21 项，右侧实时预览（120 ms 防抖）。
- 输出：白底 PNG，教师端 1 倍像素（96 DPI）、考试端 2 倍像素（192 DPI，WPF 按 DPI 还原尺寸）。
  - 教师端题干/选项/参考答案插入后是 `[[img:id]]`，与画板图片同一套渲染、导出和打印链路。
  - 考试端插入后走 `UploadAnswerImageAsync`，与画板图片同一套作答、断联补传、归档链路。
- 排版规格（两份实现共用同一套常量）：基准字号 22，`Times New Roman / Cambria Math / 宋体`；分式内层 0.9×、根号内层 0.98×、上下标 0.7×、大运算符 1.55×；行内自动留白（关系符 0.24×、二元运算符 0.20×、中英文交界 0.14×）。
- 代码位置：
  - 教师端 `服务端\www\app.js`（`fmTokenize/fmParse/fmMeasure/fmPaint/fmRenderCanvas` 与公式窗口）、`服务端\www\style.css`（`.fm-*` 样式）。
  - 考试端 `客户端\FormulaEngine.cs`（解析/排版/出图）、`客户端\FormulaWindow.xaml(.cs)`。

## 断联容错

- 服务端下线时，考试端界面不做任何提示，继续作答、继续计时暂停等待，各类监考照旧；断联期间的作答、插图、违规记录先落本机。
- 断联期间出现违规只锁屏（不蜂鸣、不闪烁），需监考教师密码解锁。
- 服务端恢复（IP 不变）后自动补传断联期间的作答与记录；结束时间由教师在监考页重新确定，教师确认前不自动收卷。
- 监考页统计未交卷/失联人数，教师可按交卷或按失联逐个、批量处理。
- 服务端重启后客户端凭本机 `resumeKey` 静默换新令牌，不弹“考试码已重置”。
- 补录的作答重新归档为 v2，第 1 版保留；评阅页对判为失联的考生标注“未正常交卷，仅供参考”。

## 数据说明

本仓库只包含源码、构建模板和需求文档，不包含：

- 考试数据库及备份
- 学生姓名、学号、成绩等个人信息
- 考试截图、异常取证图片
- 构建产物和运行日志

运行后产生的数据请自行做好备份和访问控制。

## 安全说明

本仓库为公开仓库，源码中不包含真实的归档入口口令。部署时请设置环境变量 `EXAMSYSTEM_ARCHIVE_PASSWORD`；未设置时归档入口不可解锁。

## 版本

当前版本：**β3.1.0**

- `β`：公开测试版
- `3.1.0`：三级版本号，格式为「主.次.修订」，与 Win7 兼容版保持同一版本号
- Git 标签：`v3.1.0`

版本变更记录见 `CHANGELOG.md`。
