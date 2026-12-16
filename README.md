# 内存优化器（MemoryOptimizer）

一个模仿 PCL（Plain Craft Launcher 2，一款 Minecraft 启动器）中“内存优化”按钮功能的小工具。
目标是：一键把 Windows 当前“使用中”或“待机”的内存移出占用状态，让可用内存数字变大，短时间感觉更流畅。

## 这个项目是怎么做成的

并没有凭空发明算法，而是“逆向”了 PCL 的实现，再用 C# + .NET 复现：

1. **看日志定位入口**：从 PCL 的日志（`Log1.txt`）看到这一串线索——
   `按下按钮：内存优化 → 没有管理员权限，将以命令行方式进行内存优化 → 启动进程：Plain Craft Launcher 2.exe --memory → 内存优化完成，可用内存增加了若干 GB`。
   说明“内存优化”按钮背后是一条**带权限分支**的静默命令。
2. **分析可执行文件**：对 `Plain Craft Launcher 2.exe` 做字符串/符号分析，挖出关键调用：
   - 命令行静默参数 `--memory`；
   - 权限相关：`SeProfileSingleProcessPrivilege`、`LookupPrivilegeValueA`、`AdjustTokenPrivileges`；
   - 系统内存相关：`NtSetSystemInformation`、`SystemInformationClass`、`SystemInformationLength`。
3. **推断并复现逻辑**：综合这些证据推断出 PCL 的做法，用 P/Invoke 逐条实现：
   - **管理员模式**：启用 `SeIncreaseQuotaPrivilege`、`SeProfileSingleProcessPrivilege`，
     调用 `NtSetSystemInformation(SystemMemoryListInformation)` 依次执行
     `MemoryEmptyWorkingSets`、`MemoryFlushModifiedList`、`MemoryPurgeStandbyList`
     （清空工作集 + 刷新已修改列表 + 清空待机内存）。
   - **普通模式**：遍历当前用户可访问的进程，逐个调用 `SetProcessWorkingSetSize(句柄, -1, -1)` 清空工作集。
4. **补上 UI 与后台能力**：用 WinForms 写了图形界面（实时内存条、自动优化、`--memory` 静默模式），并支持注册计划任务后台运行。

> 注：PCL 启动器 JVM 参数里的“内存设置”（如 `-Xmx8192m -XX:+UseG1GC`）与“内存优化”按钮**不是一回事**。本项目只复刻“内存优化”按钮，不涉及 JVM 参数。

## 这个项目有什么用

- **一键整理内存**：管理员模式下同时清空工作集、刷新已修改列表、清空待机缓存；普通模式下清理当前用户能访问的进程工作集。
- **实时内存条**：顶部显示已用 / 总共 / 可用 / 百分比，每秒刷新，风格参考 PCL。
- **自动优化**：勾选后可设置“每 N 分钟”自动执行一次（程序打开期间）。
- **静默模式**：`MemoryOptimizer.exe --memory` 后台清理，结果追加写入同目录 `MemoryOptimize.log`。
- **计划任务**：用 `Setup-ScheduledTask.bat/ps1` 注册 Windows 计划任务，默认每 30 分钟自动执行一次，不打开程序也能运行。

## 使用

1. 双击 `MemoryOptimizer.exe` 打开窗口，点击“内存优化”。
2. 勾选“自动优化”并设置间隔分钟数，程序打开期间就会每隔一段时间自动运行一次。
3. 建议“以管理员身份运行”以获得更彻底的效果。
4. 也可以在命令行执行 `MemoryOptimizer.exe --memory` 静默优化，结果会追加写入同目录下的 `MemoryOptimize.log`。

## 定时任务（不打开程序也能自动运行）

- 双击 `Setup-ScheduledTask.bat` 并按提示授予管理员权限，即可注册一个 Windows 计划任务：默认每 30 分钟自动执行一次 `MemoryOptimizer.exe --memory`。
- 修改间隔：编辑 `Setup-ScheduledTask.ps1` 顶部的 `IntervalMinutes` 默认值，或命令行运行 `powershell -ExecutionPolicy Bypass -File Setup-ScheduledTask.ps1 -IntervalMinutes 15`。
- 卸载：双击 `Uninstall-ScheduledTask.bat`。

## 构建

```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe `
  /nologo /target:winexe `
  /out:MemoryOptimizer.exe `
  /r:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Windows.Forms.dll `
  /r:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Drawing.dll `
  Program.cs
```

> 说明：这类“内存清理”主要是把进程工作集/待机缓存移出“使用中”状态，让可用内存数字变大，实际属于临时整理，系统会在需要时自动重新缓存。

## 按内存占用优化

打开窗口，先设置两个数值，再勾选“占用达到”。每秒检查一次已用物理内存，默认达到 14 GB（按 1024 进制计算）或 90% 即自动优化一次。最小化后仍有效，退出即停止，下次启动默认关闭。

启用后显示监测状态、冷却倒计时或等待回落提示。持续达标不会重复触发。两个指标均回落到阈值以下后，下一次达标可再触发。每次窗口内优化后有 10 分钟冷却，冷却结束时若再次达标且仍处于高位，会执行一次。定时优化可独立开启，按占用触发后会重新计算定时间隔。

> 本分支的预编译程序仍为旧版，使用新功能请先按上方步骤编译。
