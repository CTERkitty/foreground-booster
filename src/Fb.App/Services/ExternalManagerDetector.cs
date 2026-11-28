using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Fb.App.Services;

/// <summary>
/// 「有没有别的程序在管核心分配」的检测。README/任务书要求：检测到 Process Lasso 就
/// 把本程序的绑定开关禁用并说明理由（它自己的 RestrainByAffinity 已经在做同一件事，
/// 两个程序同时写亲和性只会互相打架）。
/// </summary>
public static class ExternalManagerDetector
{
    public static bool IsProcessLassoManaging(out string evidence)
    {
        var found = new List<string>();

        try
        {
            foreach (var process in Process.GetProcessesByName("ProcessLasso"))
            {
                using (process)
                {
                    found.Add("进程 ProcessLasso.exe (pid " + process.Id + ")");
                }
            }
        }
        catch (Exception)
        {
            // 枚举失败就靠下面的文件/注册表证据。
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ProcessLasso");
            if (key is not null)
            {
                found.Add("服务 ProcessLasso（注册表 Services 项存在）");
            }
        }
        catch (Exception)
        {
            // 读不到 HKLM 也不算"没装"，继续看文件。
        }

        var ini = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ProcessLasso", "config", "prolasso.ini");
        if (File.Exists(ini))
        {
            found.Add("配置 " + ini);
        }

        evidence = found.Count == 0 ? string.Empty : string.Join("；", found);
        return found.Count > 0;
    }
}
