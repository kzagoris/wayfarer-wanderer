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
        string amount = Amount(kind, weight);
        string share = Share(weight, total);
        return share.Length == 0 ? amount : amount + " (" + share + ")";
    }

    public static string Amount(ProfileMetricKind kind, long weight) => kind switch
    {
        ProfileMetricKind.AllocatedBytes => Sizes.Said(weight),
        ProfileMetricKind.ContentionNs => Time(weight),
        _ => weight == 1 ? "1 sample" : Numbers.Said(weight) + " samples",
    };

    public static string Share(long weight, long total) =>
        total <= 0 || weight <= 0 ? string.Empty : (100.0 * weight / total).ToString("0.#", CultureInfo.InvariantCulture) + "%";

    /// <summary>Characters at the start of a method name belonging to its package and class (muted before the method's own name).</summary>
    public static int OwnerEnd(string name)
    {
        int parens = name.IndexOf('(', StringComparison.Ordinal);
        int end = parens >= 0 ? parens : name.Length;
        int dot = name.LastIndexOf('.', end - 1);
        return dot > 0 ? dot + 1 : 0;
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
