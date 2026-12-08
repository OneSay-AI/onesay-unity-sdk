#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace OneSay.Sdk.Tests
{
    internal static class Program
    {
        public static async Task<int> Main()
        {
            var runner = new TestSuiteRunner();

            ConformanceTests.Register(runner);
            ControlClientTests.Register(runner);
            LoopbackHttpTests.Register(runner);
            RtcTests.Register(runner);
            LiveKitShimBridgeRunnerTests.Register(runner);

            return await runner.RunAllAsync().ConfigureAwait(false);
        }
    }
}
