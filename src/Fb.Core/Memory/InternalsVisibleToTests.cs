using System.Runtime.CompilerServices;

// M3 修复（I5）：测试要能断言"拿不到特权 → PermissionDenied 且动作一次都没执行"、
// "启用过就一定还原"、"命令 3 免特权也照跑"，就必须能实例化 internal 的特权/动作注入点
// （IPrivilegeApi / IMemoryStepActions / WindowsMemoryStepApi / MemoryCleanPipeline / PrivilegeRefCount）。
//
// 用 InternalsVisibleTo 而不是把这些类型改成 public：生产 API 面一个字节都不变，
// 只是让测试程序集能看见它们——这正是该特性的用途。
[assembly: InternalsVisibleTo("Fb.Tests")]
