using Microsoft.VisualBasic.Devices;

namespace Bustrap.Utility
{
    /// <summary>
    /// The "Optimize Roblox" setting. Runs in the watcher, which stays alive as
    /// long as Roblox does; it used to run in the bootstrapper and stopped when
    /// that closed, seconds after launch.
    ///
    /// Three things the old version did are left out on purpose:
    ///  - Emptying Roblox's working set every three seconds. For a few seconds
    ///    that went unnoticed, but during a game every pass makes Roblox fetch
    ///    its memory back and stutter. The memory cleaner has its own setting.
    ///  - Setting the CPU affinity to every core, which undid the core limit
    ///    chosen one setting further up.
    ///  - Setting the priority without looking at the current one, which lowered
    ///    it for anyone who had picked High.
    /// </summary>
    internal sealed class RobloxOptimizer
    {
        private const string LOG_IDENT = "RobloxOptimizer";
        private const long GB = 1024L * 1024 * 1024;
        private const long MinWorkingSet = 50L * 1024 * 1024;

        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

        // share of the whole CPU, all cores together
        private readonly double _raiseAt;
        private readonly double _restoreAt;

        private readonly Dictionary<int, ProcessState> _processes = new();

        private sealed class ProcessState
        {
            public TimeSpan CpuTime;
            public long Timestamp;
            public bool Raised;
            public bool GaveUp;
        }

        public RobloxOptimizer(double raiseAt = 0.8, double restoreAt = 0.6)
        {
            _raiseAt = raiseAt;
            _restoreAt = restoreAt;
        }

        public async Task RunAsync(int robloxPid, CancellationToken token)
        {
            App.Logger.WriteLine(LOG_IDENT, "Started");

            try
            {
                while (true)
                {
                    Pass(robloxPid);
                    await Task.Delay(Interval, token);
                }
            }
            catch (OperationCanceledException)
            {
            }

            App.Logger.WriteLine(LOG_IDENT, "Stopped");
        }

        /// <summary>One look at every Roblox client: ours, and any opened next to it.</summary>
        internal void Pass(int robloxPid)
        {
            var running = new HashSet<int>();

            foreach (var process in FindClients(robloxPid))
            {
                using (process)
                {
                    if (running.Add(process.Id))
                        Update(process);
                }
            }

            foreach (int pid in _processes.Keys.Where(x => !running.Contains(x)).ToList())
                _processes.Remove(pid);
        }

        private static List<Process> FindClients(int robloxPid)
        {
            var clients = new List<Process>();

            try
            {
                clients.AddRange(Process.GetProcessesByName(App.RobloxPlayerAppName));

                // by PID as well, there is a setting that renames the executable
                clients.Add(Process.GetProcessById(robloxPid));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // closed in the meantime
            }

            return clients;
        }

        private void Update(Process process)
        {
            if (!_processes.TryGetValue(process.Id, out var state))
                _processes[process.Id] = state = new ProcessState();

            if (state.GaveUp)
                return;

            try
            {
                TimeSpan cpuTime = process.TotalProcessorTime;
                long now = Stopwatch.GetTimestamp();

                if (state.Timestamp == 0)
                {
                    ApplyWorkingSetLimits(process);
                }
                else
                {
                    double share = (cpuTime - state.CpuTime)
                        / (Stopwatch.GetElapsedTime(state.Timestamp, now) * Environment.ProcessorCount);

                    if (Decide(share, process.PriorityClass, state.Raised) is { } priority)
                    {
                        process.PriorityClass = priority;
                        state.Raised = !state.Raised;
                        App.Logger.WriteLine(LOG_IDENT, $"PID {process.Id} uses {share:P0} of the CPU, priority is now {priority}");
                    }
                }

                state.CpuTime = cpuTime;
                state.Timestamp = now;
            }
            catch (Exception ex)
            {
                // Closed in the meantime, or running as administrator while we
                // are not. Neither gets better by trying again every pass.
                state.GaveUp = true;
                App.Logger.WriteLine(LOG_IDENT, $"Leaving PID {process.Id} alone: {ex.Message}");
            }
        }

        /// <summary>
        /// The priority to switch to, or null to leave it. Only ever moves
        /// between Normal and Above Normal: any other priority was picked by the
        /// user, and so was Above Normal if it wasn't us who set it.
        /// </summary>
        internal ProcessPriorityClass? Decide(double cpuShare, ProcessPriorityClass current, bool raisedByUs)
        {
            if (!raisedByUs && current == ProcessPriorityClass.Normal && cpuShare >= _raiseAt)
                return ProcessPriorityClass.AboveNormal;

            if (raisedByUs && current == ProcessPriorityClass.AboveNormal && cpuShare <= _restoreAt)
                return ProcessPriorityClass.Normal;

            return null;
        }

        private static void ApplyWorkingSetLimits(Process process)
        {
            try
            {
                process.MaxWorkingSet = (IntPtr)MaxWorkingSetFor(new ComputerInfo().TotalPhysicalMemory);
                process.MinWorkingSet = (IntPtr)MinWorkingSet;
                App.Logger.WriteLine(LOG_IDENT, $"Set memory limits for PID {process.Id}");
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Could not set memory limits for PID {process.Id}: {ex.Message}");
            }
        }

        internal static long MaxWorkingSetFor(ulong totalMemory) => totalMemory switch
        {
            > 64 * (ulong)GB => 32 * GB,
            > 32 * (ulong)GB => 16 * GB,
            > 16 * (ulong)GB => 8 * GB,
            > 8 * (ulong)GB => 4 * GB,
            _ => 2 * GB
        };
    }
}
