using System.Text.Encodings.Web;

namespace Fb.Core;

/// <summary>
/// JSON 编码设置的唯一来源。
/// <para>
/// 中文方案名、进程名要能直接看懂，不写成 <c>\uXXXX</c>（对 JSON 语义无影响；这些文件不是
/// HTML 场景）。T12 之前有 5 个文件各写一遍
/// <c>Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping</c>，现在统一引用这里。
/// </para>
/// <para>
/// <b>只搬 encoder，不搬整份 options</b>：各处 <see cref="System.Text.Json.JsonSerializerOptions"/>
/// 的 <c>WriteIndented</c> / 命名策略 / <c>DefaultIgnoreCondition</c> / Converters 并不相同，
/// 合并成一份会改变写出字节，所以各文件保留自己的 options，只把重复的 encoder 提出来。
/// </para>
/// <para>
/// <c>JavaScriptEncoder.UnsafeRelaxedJsonEscaping</c> 本身就是框架单例，替换引用不改变任何输出。
/// </para>
/// </summary>
internal static class JsonDefaults
{
    /// <summary>不转义非 ASCII 的 encoder（与 <see cref="JavaScriptEncoder.UnsafeRelaxedJsonEscaping"/> 同一实例）。</summary>
    internal static readonly JavaScriptEncoder Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
}
