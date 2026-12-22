using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

var instances = int.Parse(args[0], CultureInfo.InvariantCulture);
var warmups = int.Parse(args[1], CultureInfo.InvariantCulture);

for (var i = 0; i < warmups; i++)
    Run(Workloads.Create(instances));

var workloads = Workloads.Create(instances);
GC.Collect();
GC.WaitForPendingFinalizers();
GC.Collect();

Console.WriteLine(JsonSerializer.Serialize(Run(workloads)));

static Sample[] Run(Workload[] workloads)
{
    var startBytes = GC.GetTotalAllocatedBytes(precise: true);
    var start = Stopwatch.GetTimestamp();
    var create = Measure("Create", workloads, static workload => workload.Create());
    var setup = Measure("Setup", workloads, static workload => workload.Setup());
    var invoke = Measure("Invoke", workloads, static workload => workload.Invoke());
    var verify = Measure("Verify", workloads, static workload => workload.Verify());
    var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    var allocated = GC.GetTotalAllocatedBytes(precise: true) - startBytes;
    return [create, setup, invoke, verify, new Sample("Total", elapsed, allocated)];
}

static Sample Measure(string phase, Workload[] workloads, Action<Workload> action)
{
    var startBytes = GC.GetTotalAllocatedBytes(precise: true);
    var start = Stopwatch.GetTimestamp();
    foreach (var workload in workloads)
        action(workload);
    var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    return new Sample(phase, elapsed, GC.GetTotalAllocatedBytes(precise: true) - startBytes);
}

// Keep the harness off the runtime's interface dispatch cache. Thousands of
// implementations at one call site compete with the mock calls under test.
abstract class Workload
{
    public abstract void Create();
    public abstract void Setup();
    public abstract void Invoke();
    public abstract void Verify();
}

readonly record struct Sample(string Phase, double WallMs, long AllocatedBytes);
