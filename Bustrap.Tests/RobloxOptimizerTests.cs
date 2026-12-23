using System;
using System.Diagnostics;
using System.Threading;
using Bustrap.Utility;
using Xunit;

namespace Bustrap.Tests
{
    public class RobloxOptimizerTests
    {
        private const long GB = 1024L * 1024 * 1024;

        private readonly RobloxOptimizer _optimizer = new(raiseAt: 0.8, restoreAt: 0.6);

        [Theory]
        [InlineData(0.95, ProcessPriorityClass.Normal, false, ProcessPriorityClass.AboveNormal)]
        [InlineData(0.50, ProcessPriorityClass.AboveNormal, true, ProcessPriorityClass.Normal)]
        public void PriorityFollowsTheLoad(
            double share, ProcessPriorityClass current, bool raised, ProcessPriorityClass expected) =>
            Assert.Equal(expected, _optimizer.Decide(share, current, raised));

        [Theory]
        // not busy enough, and not calm enough: no flipping back and forth
        [InlineData(0.70, ProcessPriorityClass.Normal, false)]
        [InlineData(0.70, ProcessPriorityClass.AboveNormal, true)]
        // chosen in the settings, so not ours to change
        [InlineData(0.95, ProcessPriorityClass.High, false)]
        [InlineData(0.95, ProcessPriorityClass.Idle, false)]
        [InlineData(0.10, ProcessPriorityClass.AboveNormal, false)]
        [InlineData(0.10, ProcessPriorityClass.High, true)]
        public void PriorityIsLeftAlone(double share, ProcessPriorityClass current, bool raised) =>
            Assert.Null(_optimizer.Decide(share, current, raised));

        [Theory]
        [InlineData(4, 2)]
        [InlineData(8, 2)]
        [InlineData(12, 4)]
        [InlineData(24, 8)]
        [InlineData(48, 16)]
        [InlineData(128, 32)]
        public void MemoryLimitSuitsThePc(int installedGB, int limitGB) =>
            Assert.Equal(limitGB * GB, RobloxOptimizer.MaxWorkingSetFor((ulong)(installedGB * GB)));

        [Fact]
        public void ARealProcessIsRaisedButKeepsItsCoresAndMemory()
        {
            using var process = Process.Start(new ProcessStartInfo("ping", "-n 60 127.0.0.1")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            })!;

            try
            {
                Thread.Sleep(500);

                // it starts with the test runner's priority, which is lower
                process.PriorityClass = ProcessPriorityClass.Normal;

                // what "Set CPU cores for Roblox: 1 Core" does
                process.ProcessorAffinity = (IntPtr)1;

                // any load at all counts as busy
                var optimizer = new RobloxOptimizer(raiseAt: 0, restoreAt: -1);
                optimizer.Pass(process.Id);
                process.Refresh();
                Assert.Equal(ProcessPriorityClass.Normal, process.PriorityClass);
                Assert.Equal(50L * 1024 * 1024, (long)process.MinWorkingSet);
                long before = process.WorkingSet64;

                Thread.Sleep(200);
                optimizer.Pass(process.Id);
                process.Refresh();
                Assert.Equal(ProcessPriorityClass.AboveNormal, process.PriorityClass);
                Assert.Equal((IntPtr)1, process.ProcessorAffinity);

                // emptying the working set would take nearly all of it
                Assert.True(process.WorkingSet64 > before / 2, $"{before} -> {process.WorkingSet64}");
            }
            finally
            {
                process.Kill();
            }
        }

        [Fact]
        public void AProcessThatIsGoneIsNoProblem() => _optimizer.Pass(int.MaxValue);
    }
}
