using System.Globalization;
using Passenger.Core;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>How a weight is written for the series it belongs to: samples, bytes, or time. A sample count is never
/// written as milliseconds.</summary>
internal static class MetricText
{
    public static string Name(ProfileMetricKind kind) => kind switch
    {
        ProfileMetricKind.ExecutionSamples => "Execution Samples",
        ProfileMetricKind.NativeSamples => "Native Samples",
        ProfileMetricKind.CpuTimeSamples => "CPU Time",
        ProfileMetricKind.WallClockSamples => "Wall Clock",
        ProfileMetricKind.AllocatedBytes => "Allocated Bytes",
        ProfileMetricKind.ContentionNs => "Contention",
        _ => kind.ToString(),
    };

    public static string Weight(ProfileMetricKind kind, long weight, long total)
    {
        string amount = kind switch
        {
            ProfileMetricKind.AllocatedBytes => Sizes.Said(weight),
            ProfileMetricKind.ContentionNs => Time(weight),
            _ => weight == 1 ? "1 sample" : Numbers.Said(weight) + " samples",
        };
        if (total <= 0 || weight <= 0)
        {
            return amount;
        }
        double share = 100.0 * weight / total;
        return amount + " (" + share.ToString("0.#", CultureInfo.InvariantCulture) + "%)";
    }

    public static string Time(long nanoseconds)
    {
        if (nanoseconds >= 1_000_000)
        {
            return (nanoseconds / 1_000_000.0).ToString("0.###", CultureInfo.InvariantCulture) + " ms";
        }
        if (nanoseconds >= 1_000)
        {
            return (nanoseconds / 1_000.0).ToString("0.###", CultureInfo.InvariantCulture) + " µs";
        }
        return nanoseconds.ToString(CultureInfo.InvariantCulture) + " ns";
    }
}
