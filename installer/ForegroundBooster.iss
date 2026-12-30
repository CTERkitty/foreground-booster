; ============================================================
;  ForegroundBooster（前台增效器）智能安装器
;
;  核心逻辑：
;    安装前检测系统是否已装 .NET 8 WindowsDesktop 运行时——
;      已装  -> 只铺程序本体（约 2 MB），运行时用系统现成的；
;      没有  -> 把自带的 .NET 运行时一起解包到程序目录（自包含，离线可用）。
;    两条路共用同一个 apphost exe，只换 runtimeconfig，互不冲突。
;
;  设计约束：面向"完全不懂电脑"的用户——
;    单语言（中文）、无任务/组件选择页、保留自定义安装目录、免 UAC（当前用户安装）。
;
;  卸载策略（务必保持）：
;    1. 先强制关闭正在运行的主程序——否则 ForegroundBooster.exe / *.dll 被进程占用，
;       卸载器删不掉，用户就会看到"卸载后还剩 3 个文件"；
;    2. 删安装文件与快捷方式、注册表项（Inno 自动）；
;    3. 再删用户数据目录 %LOCALAPPDATA%\ForegroundBooster（配置/日志/会话/门控，
;       不属于安装文件，Inno 不会自动删，必须 [UninstallDelete] 显式声明）。
; ============================================================

#define MyAppExe "ForegroundBooster.exe"
#define MyAppVersion "1.2.38"

[Setup]
; --- 应用标识 ---
AppId=6F2A9C4E-1B7D-4F8A-B3E5-9A2C7D4F6E1B
AppName=前台增效器
AppVersion={#MyAppVersion}
AppVerName=前台增效器 {#MyAppVersion}
UninstallDisplayName=前台增效器
UninstallDisplayIcon={app}\{#MyAppExe}

; --- 安装模式：当前用户、免管理员（不弹 UAC） ---
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\ForegroundBooster
DefaultGroupName=前台增效器
DisableProgramGroupPage=yes

; --- 界面 ---
WizardStyle=modern
ShowLanguageDialog=no
SetupIconFile=..\src\Fb.App\Assets\app.ico

; --- 架构：仅 64 位（匹配 win-x64 自包含构建） ---
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os

; --- 压缩：尽量小 ---
Compression=lzma2/max
SolidCompression=yes

; --- 输出 ---
OutputDir=..\dist
OutputBaseFilename=ForegroundBooster-Setup-{#MyAppVersion}

; --- 语言：中文 ---
[Languages]
Name: chs; MessagesFile: "ChineseSimplified.isl"

; ============================================================
;  程序文件：按检测结果二选一
;    UseSystemRuntime  = 系统有 .NET 8 桌面运行时 -> 只装 FDD 小包（7 个文件）
;    NeedBundledRuntime = 系统没有               -> 装 SC 全套（含运行时，235 个文件）
;  两份 payload 的 apphost exe / 应用 dll 完全相同，只换 runtimeconfig，
;  且 Check 互斥，永远只有一份生效，不会互相覆盖。
; ============================================================
[Files]
Source: ..\dist\payload-fdd\*; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"; Check: UseSystemRuntime
Source: ..\dist\payload-selfcontained\*; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"; Check: NeedBundledRuntime

; ============================================================
;  快捷方式：开始菜单 + 桌面
; ============================================================
[Icons]
Name: "{group}\前台增效器"; Filename: "{app}\{#MyAppExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\前台增效器"; Filename: "{app}\{#MyAppExe}"; WorkingDir: "{app}"

; ============================================================
;  装完即运行（点"完成"后自动启动主程序）
; ============================================================
[Run]
Filename: "{app}\{#MyAppExe}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

; ============================================================
;  卸载时额外清理：程序运行期产生的用户数据
;  （config.json、logs\、sessions\、gates\ 等全在 %LOCALAPPDATA%\ForegroundBooster，
;    这些不是安装文件，Inno 默认不管——不声明就会整目录残留）
; ============================================================
[UninstallDelete]
Name: "{localappdata}\ForegroundBooster"; Type: filesandordirs

; ============================================================
;  卸载时额外清理：开机自启留下的三处痕迹
;  这些由应用在运行期写入（Inno 不跟踪），卸载后若不清掉，
;  开机就会残留指向已删除 exe 的 Run 项 / 启动文件夹快捷方式 / 计划任务。
;  命令对"本就不存在"的情况返回非 0 也不影响卸载继续（见 [UninstallRun] 语义）。
; ============================================================
[UninstallRun]
; ① HKCU Run 项（值名固定 ForegroundBooster，非管理员档写入）
Filename: "{win}\System32\reg.exe"; Parameters: "delete ""HKCU\Software\Microsoft\Windows\CurrentVersion\Run"" /v ""ForegroundBooster"" /f"; Flags: runhidden; RunOnceId: "FBCleanupRunKey"
; ② 计划任务（管理员档写入，名称固定）
Filename: "{win}\System32\schtasks.exe"; Parameters: "/Delete /TN ""ForegroundBooster-AutoStart"" /F"; Flags: runhidden; RunOnceId: "FBCleanupTask"
; ③ 启动文件夹快捷方式（存在才删，避免 del 报错）
Filename: "{win}\System32\cmd.exe"; Parameters: "/c if exist ""%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\前台增效器.lnk"" del /q ""%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\前台增效器.lnk"""; Flags: runhidden; RunOnceId: "FBCleanupStartupLnk"

; ============================================================
;  运行时检测
; ============================================================
[Code]
var
  SystemRuntimeDetected: Boolean;
  // 升级前备份的 config.json（v1.2.37 起）：旧版卸载器会整删用户数据目录，
  // 备份在 {tmp}，躲过卸载；装完在 ssInstall 还原，自启意图与引擎记忆不丢。
  UpgradeConfigBackup: String;

// 在指定 dotnet 根目录下找 shared\Microsoft.WindowsDesktop.App\8.0.*
function HasDesktopRuntime8(const Root: string): Boolean;
var
  Find: TFindRec;
begin
  Result := False;
  if FindFirst(Root + '\shared\Microsoft.WindowsDesktop.App\8.0.*', Find) then begin
    Result := True;
    FindClose(Find);
  end;
end;

function DetectSystemRuntime: Boolean;
begin
  // 查 64 位 Program Files（官方 .NET 安装器的默认落地位置，宿主默认也在这找）。
  // 故意不查 {autopf}（当前用户安装时它指向 LocalAppData\Programs，并非宿主探测点），
  // 也不查 %LOCALAPPDATA%\Microsoft\dotnet——那里的运行时若无 DOTNET_ROOT/注册表，
  // 宿主根本用不到，查了反而是误报。
  Result := HasDesktopRuntime8(ExpandConstant('{pf}\dotnet'));
end;

// ============================================================
//  安装/卸载前置：关进程 + 清兼容标志
// ============================================================

// 强制关闭所有正在运行的主程序实例（exe/dll 被进程占用，覆盖/删除前必须先关）。
// taskkill 只在同完整性级别下有效（常规情形：安装器与程序都非提升）。
// 若程序恰好以提升身份运行（例如注册表给它记过 "~ RUNASADMIN"）而安装器非提升，
// Windows 会拒绝跨级别杀进程，taskkill 返回 1（拒绝访问）——
// 此时改用 WMI 兜底：WinMgmt 服务以 SYSTEM 运行，能杀任意完整性级别的进程。
// 注意必须用 Get-WmiObject（旧版提供程序）：它返回的对象才有 .Terminate() 方法；
// 新版 Get-CimInstance 返回的 CimInstance 不绑定 WMI 方法（调 .Terminate() 报
// "does not contain a method"）。wmic.exe 在较新的 Win11 上已被移除，不能依赖；
// powershell.exe（Windows PowerShell 5.1）在 Win10/11 上必定存在。
// 杀完轮询等待进程真正退出，避免文件锁释放滞后导致覆盖仍失败。
// 主程序所有状态改动都是即时落盘 + 日志可回滚，强杀不会丢东西。
procedure KillAppInstances;
var
  Rc: Integer;
begin
  Exec('taskkill.exe', '/F /IM ForegroundBooster.exe', '', SW_HIDE, ewWaitUntilTerminated, Rc);
  Log('KillAppInstances: taskkill rc=' + IntToStr(Rc));
  if (Rc <> 0) and (Rc <> 128) then begin
    Exec('powershell.exe',
      '-NoProfile -ExecutionPolicy Bypass -Command "Get-WmiObject Win32_Process | Where-Object { $_.Name -eq ''ForegroundBooster.exe'' } | ForEach-Object { [void]$_.Terminate() }; $d=(Get-Date).AddSeconds(10); while((Get-Process -Name ForegroundBooster -EA SilentlyContinue) -and (Get-Date) -lt $d){Start-Sleep -Milliseconds 100}"',
      '', SW_HIDE, ewWaitUntilTerminated, Rc);
    Log('KillAppInstances: WMI fallback rc=' + IntToStr(Rc));
  end;
end;

// 清掉本程序 exe 的"以管理员身份运行"兼容标志
// （HKCU\...\AppCompatFlags\Layers：值名 = exe 完整路径，值内容形如 "~ RUNASADMIN"）。
// 该标志由程序兼容性助手自动记录、或手动勾选产生，存在时会导致两类报错：
//   (a) 装完点"完成"，[Run] 用 CreateProcess 启动 exe：非提升调用方 + 提升标志 = 错误 740；
//   (b) 运行中的程序保持提升，非提升安装器的 taskkill 跨级别杀不掉它，
//       exe/dll 被占用，重装覆盖时报 "DeleteFile failed; code 5"。
// (b) 已被 KillAppInstances 的 WMI 兜底覆盖；这里把标志清掉，让之后所有启动
// 都回到非提升，从根上同时消除 (a) 和 (b)。
// reg delete 在值不存在时返回非零，无害，忽略结果。
// 键路径里的 "Windows NT" 含空格：必须整体加引号，否则 reg.exe 把它拆成两个参数，
// 直接报 "Invalid syntax"（实测踩过这个坑）。
procedure ClearElevationFlags;
var
  Rc: Integer;
begin
  Exec('reg.exe', 'delete "HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers" /v "' + ExpandConstant('{app}\{#MyAppExe}') + '" /f', '', SW_HIDE, ewWaitUntilTerminated, Rc);
  Log('ClearElevationFlags: reg delete rc=' + IntToStr(Rc));
end;

function InitializeSetup: Boolean;
begin
  SystemRuntimeDetected := DetectSystemRuntime;
  if SystemRuntimeDetected then
    Log('检测到系统 .NET 8 WindowsDesktop 运行时 -> 使用系统运行时（精简安装，约 2 MB）')
  else
    Log('未检测到系统 .NET 8 WindowsDesktop 运行时 -> 自带运行时（完整安装，约 120 MB）');
  // 重装/修复时主程序可能正在运行，它占用的 exe/dll 会导致覆盖失败——先关进程再装。
  KillAppInstances;
  // 升级保留用户设置（v1.2.37）：旧版卸载器的 [UninstallDelete] 会整删
  // %LOCALAPPDATA%\ForegroundBooster（含 config.json），自启意图与引擎记忆会随之丢。
  // 这里先备份到 {tmp}（不在用户数据目录里，躲过卸载），装完再还原。
  UpgradeConfigBackup := ExpandConstant('{tmp}\fb-config-upgrade.json');
  if FileExists(ExpandConstant('{localappdata}\ForegroundBooster\config.json')) then
  begin
    if CopyFile(ExpandConstant('{localappdata}\ForegroundBooster\config.json'), UpgradeConfigBackup, True) then
      Log('已备份 config.json 用于升级保留')
    else
      Log('config.json 备份失败（继续安装，不阻断）');
  end;
  Result := True;
end;

// {app} 要等用户选完安装目录才初始化，InitializeSetup 阶段还不可用（提前展开会报
// "attempt was made to expand the app constant before it was initialized"）。
// 清兼容标志要拼 {app}\ForegroundBooster.exe，所以挪到安装阶段开始时执行。
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    ClearElevationFlags;
    // 还原升级前备份的用户设置（只有升级时才有备份；全新安装时文件不存在，自然跳过）。
    // 自启意图（autoStartEnabled / autoStartRunAsAdmin）随之回来，装完拉起程序时，
    // 启动自愈会按意图把自启通道重建好（管理员档需一次提权，见设置页警告条）。
    if FileExists(UpgradeConfigBackup) then
    begin
      if CopyFile(UpgradeConfigBackup, ExpandConstant('{localappdata}\ForegroundBooster\config.json'), True) then
        Log('升级后已还原 config.json')
      else
        Log('config.json 还原失败（不阻断安装）');
      DeleteFile(UpgradeConfigBackup);
    end;
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := True;
  // 卸载前强制关闭主程序：不关的话 exe/dll 被占用，卸载器删不干净。
  KillAppInstances;
end;

function UseSystemRuntime: Boolean;
begin
  Result := SystemRuntimeDetected;
end;

function NeedBundledRuntime: Boolean;
begin
  Result := not SystemRuntimeDetected;
end;
