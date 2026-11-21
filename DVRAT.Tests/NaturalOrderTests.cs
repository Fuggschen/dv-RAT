using System.Linq;
using DVRAT;
using Xunit;

public class NaturalOrderTests
{
    [Fact]
    public void Orders_track_numbers_by_value()
    {
        var ids = new[] { "E10O", "E2O", "E1O", "E1I", "D3S" };
        var sorted = ids.OrderBy(id => id, NaturalOrder.Instance).ToArray();
        Assert.Equal(new[] { "D3S", "E1I", "E1O", "E2O", "E10O" }, sorted);
    }

    [Fact]
    public void Leading_zeros_compare_by_value_and_stay_distinct()
    {
        Assert.True(NaturalOrder.Instance.Compare("A02", "A10") < 0);
        Assert.NotEqual(0, NaturalOrder.Instance.Compare("A01", "A1"));
    }

    [Fact]
    public void Shorter_prefix_comes_first()
    {
        Assert.True(NaturalOrder.Instance.Compare("E1", "E1O") < 0);
        Assert.True(NaturalOrder.Instance.Compare("", "A") < 0);
    }
}
