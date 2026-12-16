using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests;

/// <summary>
/// PdhReading against Windows' own processor counters, which every Windows has: checks the PDH value layouts (a single
/// value and a wildcard's array). Where counters are switched off (Open gives null) there is nothing to check.
/// </summary>
public class PdhReadingTests
{
    [Fact]
    public void A_single_counter_reads_a_value()
    {
        using var q = PdhReading.Open(@"\Processor Information(_Total)\Processor Frequency");
        if (q == null) return;
        Assert.True(q.Collect());
        Assert.True(q.Value(0) > 0);
    }

    [Fact]
    public void A_wildcard_counter_reads_its_largest_instance()
    {
        using var q = PdhReading.Open(@"\Processor Information(*)\Processor Frequency");
        if (q == null) return;
        Assert.True(q.Collect());
        Assert.True(q.Largest(0) > 0);
    }

    [Fact]
    public void A_path_that_does_not_exist_is_refused() =>
        Assert.Null(PdhReading.Open(@"\No Such Category(_Total)\Nothing"));
}
