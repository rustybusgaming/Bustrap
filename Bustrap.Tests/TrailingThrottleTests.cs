using System;
using System.Threading;
using System.Threading.Tasks;
using Bustrap.Utility;
using Xunit;

namespace Bustrap.Tests
{
    public class TrailingThrottleTests
    {
        [Fact]
        public void FirstRequestRunsImmediately()
        {
            int runs = 0;
            using var throttle = new TrailingThrottle(TimeSpan.FromMinutes(1), () => runs++);

            throttle.Request();

            Assert.Equal(1, runs);
        }

        [Fact]
        public async Task EarlyRequestsBecomeOneLateRun()
        {
            int runs = 0;
            using var throttle = new TrailingThrottle(TimeSpan.FromMilliseconds(300), () => Interlocked.Increment(ref runs));

            for (int i = 0; i < 10; i++)
                throttle.Request();

            // the point of the class: the last request is not lost
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref runs) == 2, TimeSpan.FromSeconds(10)));

            await Task.Delay(700);
            Assert.Equal(2, Volatile.Read(ref runs));
        }

        [Fact]
        public async Task NothingRunsAfterDispose()
        {
            int runs = 0;
            var throttle = new TrailingThrottle(TimeSpan.FromMilliseconds(300), () => Interlocked.Increment(ref runs));

            throttle.Request();
            throttle.Request();
            throttle.Dispose();
            throttle.Request();

            await Task.Delay(700);
            Assert.Equal(1, Volatile.Read(ref runs));
        }
    }
}
