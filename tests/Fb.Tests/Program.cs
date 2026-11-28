namespace Fb.Tests;

/// <summary>
/// Entry point of the dependency-free test runner.
/// Exit code 0 = every test passed, 1 = at least one failure (usable from CI / build.ps1).
/// </summary>
internal static class Program
{
    private static int Main() => TestRunner.RunAll();
}