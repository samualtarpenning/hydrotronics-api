using System.Runtime.CompilerServices;

namespace Hydrotronics.Tests;

internal static class TestClock
{
    internal const string AbsentHelperPath = "/tmp/hydrotronics-time-missing";

    [ModuleInitializer]
    internal static void IsolateHostClock()
    {
        Environment.SetEnvironmentVariable("Hydrotronics__TimeHelperPath", AbsentHelperPath);
    }
}
