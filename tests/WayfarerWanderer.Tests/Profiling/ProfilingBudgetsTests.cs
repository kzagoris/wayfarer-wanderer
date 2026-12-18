using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

public sealed class ProfilingBudgetsTests
{
    [Fact]
    public void TheHeapGraphRoomIncludesHprofMetadataHeadroom()
    {
        Assert.True(ProfilingBudgets.HprofMetadataHeadroomBytes > 0);
        Assert.Equal(
            ProfilingBudgets.HprofMetadataHeadroomBytes
            + ((long)ProfilingBudgets.MaxHeapObjects * ProfilingBudgets.BytesPerObject)
            + ((long)ProfilingBudgets.MaxHeapEdges * ProfilingBudgets.BytesPerEdge),
            ProfilingBudgets.HeapGraphRoomBytes);
        Assert.True(ProfilingBudgets.HeapGraphRoomBytes > ProfilingBudgets.HprofMetadataHeadroomBytes);
        Assert.Equal(ProfilingBudgets.HeapGraphRoomBytes, ProfilingBudgets.HeapGraphBytes(ProfilingBudgets.MaxHeapObjects, ProfilingBudgets.MaxHeapEdges));
    }

    [Fact]
    public void AGraphPastTheRoomIsHistogramOnly()
    {
        Assert.False(ProfilingBudgets.HistogramOnly(ProfilingBudgets.MaxHeapObjects, ProfilingBudgets.MaxHeapEdges));
        Assert.True(ProfilingBudgets.HistogramOnly(ProfilingBudgets.MaxHeapObjects + 1L, ProfilingBudgets.MaxHeapEdges));
        Assert.True(ProfilingBudgets.HistogramOnly(ProfilingBudgets.MaxHeapObjects, ProfilingBudgets.MaxHeapEdges + 1L));
        Assert.True(ProfilingBudgets.HistogramOnly(1, ProfilingBudgets.MaxHeapEdges + 1L));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProfilingBudgets.HeapGraphBytes(-1, 0));
        Assert.Equal(long.MaxValue, ProfilingBudgets.HeapGraphBytes(long.MaxValue / 2, long.MaxValue / 2));
        Assert.True(ProfilingBudgets.HistogramOnly(long.MaxValue / 2, long.MaxValue / 2));

        long tight = ProfilingBudgets.HeapGraphBytes(10, 10);
        Assert.False(ProfilingBudgets.HistogramOnly(10, 10, tight));
        Assert.True(ProfilingBudgets.HistogramOnly(10, 10, tight - 1));
        Assert.Equal(0, ProfilingBudgets.RoomForAvailableMemory(100, 100));
        Assert.Equal(0, ProfilingBudgets.RoomForAvailableMemory(40, 100));
        Assert.Equal(500_000, ProfilingBudgets.RoomForAvailableMemory(1_000_000, 0));
        Assert.Equal(ProfilingBudgets.HeapGraphRoomBytes, ProfilingBudgets.RoomForAvailableMemory(long.MaxValue, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProfilingBudgets.RoomForAvailableMemory(-1, 0));
    }

    [Fact]
    public void FileAndStreamingCapsAreClosedAtTheBound()
    {
        Assert.True(ProfilingBudgets.FitsJfrFile(0));
        Assert.True(ProfilingBudgets.FitsJfrFile(ProfilingBudgets.MaxJfrFileBytes));
        Assert.False(ProfilingBudgets.FitsJfrFile(ProfilingBudgets.MaxJfrFileBytes + 1));
        Assert.False(ProfilingBudgets.FitsJfrFile(-1));
        Assert.True(ProfilingBudgets.FitsHprofFile(ProfilingBudgets.MaxHprofFileBytes));
        Assert.False(ProfilingBudgets.FitsHprofFile(ProfilingBudgets.MaxHprofFileBytes + 1));
        Assert.True(ProfilingBudgets.MaxHprofFileBytes > ProfilingBudgets.MaxJfrFileBytes);
        Assert.True(ProfilingBudgets.MaxFullGraphHprofBytes < ProfilingBudgets.MaxHprofFileBytes);
        Assert.True(ProfilingBudgets.FitsHprofFile(ProfilingBudgets.MaxFullGraphHprofBytes + 1));
        Assert.False(ProfilingBudgets.HistogramOnly(ProfilingBudgets.MaxFullGraphHprofBytes));
        Assert.True(ProfilingBudgets.HistogramOnly(ProfilingBudgets.MaxFullGraphHprofBytes + 1));
        Assert.True(ProfilingBudgets.HistogramOnly(ProfilingBudgets.MaxHprofFileBytes));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProfilingBudgets.HistogramOnly(-1));

        Assert.True(ProfilingBudgets.FitsStreaming(ProfilingBudgets.MaxFrames, ProfilingBudgets.MaxStacks, ProfilingBudgets.MaxSamples, ProfilingBudgets.MaxEvents, ProfilingBudgets.MaxStrings));
        Assert.False(ProfilingBudgets.FitsStreaming(ProfilingBudgets.MaxFrames + 1, 0, 0, 0, 0));
        Assert.False(ProfilingBudgets.FitsStreaming(0, ProfilingBudgets.MaxStacks + 1, 0, 0, 0));
        Assert.False(ProfilingBudgets.FitsStreaming(0, 0, ProfilingBudgets.MaxSamples + 1, 0, 0));
        Assert.False(ProfilingBudgets.FitsStreaming(0, 0, 0, ProfilingBudgets.MaxEvents + 1, 0));
        Assert.False(ProfilingBudgets.FitsStreaming(0, 0, 0, 0, ProfilingBudgets.MaxStrings + 1));
        Assert.False(ProfilingBudgets.FitsStreaming(-1, 0, 0, 0, 0));
    }
}
