using System.Reflection;

namespace Fb.Tests;

/// <summary>
/// Marks a public static parameterless method as a test. Deliberately hand-rolled so the test
/// project needs no NuGet packages: vstest cannot start its testhost in this environment
/// (named-pipe / OpenProcess restrictions), so pass/fail is carried by the process exit code.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
internal sealed class TestAttribute : Attribute
{
}

internal sealed class AssertionException : Exception
{
    public AssertionException(string message) : base(message)
    {
    }
}

internal static class Assert
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition)
        {
            throw new AssertionException(message ?? "Expected true but was false.");
        }
    }

    public static void False(bool condition, string? message = null)
    {
        if (condition)
        {
            throw new AssertionException(message ?? "Expected false but was true.");
        }
    }

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new AssertionException(message ?? $"Expected <{expected}> but was <{actual}>.");
        }
    }

    public static void NotNull(object? value, string? message = null)
    {
        if (value is null)
        {
            throw new AssertionException(message ?? "Expected a non-null value.");
        }
    }

    public static void Throws<TException>(Action action, string? message = null)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new AssertionException(
                message ?? $"Expected {typeof(TException).Name} but {ex.GetType().Name} was thrown.");
        }

        throw new AssertionException(message ?? $"Expected {typeof(TException).Name} but nothing was thrown.");
    }
}

internal static class TestRunner
{
    internal static int RunAll()
    {
        // 扫整个测试程序集，而不是写死 typeof(MvvmTests)：任何 public static、无参、带 [Test] 的方法都会被跑到。
        // 这样 T3 的 PolicyTests（22 个用例）自动并入，以后新增测试类也不必再改这个文件。
        // 排序仍按方法名 Ordinal（同名再按所属类型名），输出格式与历史日志保持不变。
        var methods = typeof(TestRunner).Assembly
            .GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<TestAttribute>() is not null)
            .Where(m => m.GetParameters().Length == 0)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ThenBy(m => m.DeclaringType?.FullName, StringComparer.Ordinal)
            .ToArray();

        Console.WriteLine($"Fb.Tests - dependency-free console runner ({methods.Length} tests)");
        Console.WriteLine();

        var failures = new List<string>();
        foreach (var method in methods)
        {
            try
            {
                method.Invoke(null, null);
                Console.WriteLine($"  PASS  {method.Name}");
            }
            catch (TargetInvocationException ex)
            {
                var inner = ex.InnerException ?? ex;
                var detail = $"{inner.GetType().Name}: {inner.Message}";
                failures.Add($"{method.Name}: {detail}");
                Console.WriteLine($"  FAIL  {method.Name}");
                Console.WriteLine($"        {detail}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"{methods.Length - failures.Count}/{methods.Length} passed, {failures.Count} failed.");

        if (failures.Count == 0)
        {
            Console.WriteLine("RESULT: PASS");
            return 0;
        }

        foreach (var failure in failures)
        {
            Console.WriteLine("  - " + failure);
        }

        Console.WriteLine("RESULT: FAIL");
        return 1;
    }
}