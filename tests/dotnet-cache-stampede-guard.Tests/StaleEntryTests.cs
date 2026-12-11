namespace CacheStampedeGuard.Tests;

public class StaleEntryTests
{
    [Fact]
    public void NegativeAge_IsClampedToZero()
    {
        var entry = new StaleEntry<int>(1, EntrySource.Cache, TimeSpan.FromSeconds(-3));

        Assert.Equal(TimeSpan.Zero, entry.Age);
    }

    [Fact]
    public void PositiveAge_IsPreserved()
    {
        var entry = new StaleEntry<int>(1, EntrySource.Cache, TimeSpan.FromSeconds(5));

        Assert.Equal(TimeSpan.FromSeconds(5), entry.Age);
    }

    [Fact]
    public void WithExpression_AlsoClamps()
    {
        var entry = new StaleEntry<int>(1, EntrySource.Cache, TimeSpan.FromSeconds(5)) with { Age = TimeSpan.FromSeconds(-1) };

        Assert.Equal(TimeSpan.Zero, entry.Age);
    }

    [Fact]
    public void Deconstruct_ReturnsClampedAge()
    {
        var entry = new StaleEntry<int>(1, EntrySource.Cache, TimeSpan.FromSeconds(-3));

        var (value, source, age, error, isNegative) = entry;

        Assert.Equal(1, value);
        Assert.Equal(EntrySource.Cache, source);
        Assert.Equal(TimeSpan.Zero, age);
        Assert.Null(error);
        Assert.False(isNegative);
    }

    [Theory]
    [InlineData(EntrySource.Cache, false, false)]
    [InlineData(EntrySource.Origin, false, false)]
    [InlineData(EntrySource.Coalesced, false, false)]
    [InlineData(EntrySource.StaleWhileRevalidate, true, false)]
    [InlineData(EntrySource.StaleOnError, true, false)]
    [InlineData(EntrySource.Negative, false, true)]
    public void IsStale_And_IsNegative_FollowSource(EntrySource source, bool expectedStale, bool expectedNegative)
    {
        var entry = new StaleEntry<int>(0, source, TimeSpan.Zero, IsNegative: source == EntrySource.Negative);

        Assert.Equal(expectedStale, entry.IsStale);
        Assert.Equal(expectedNegative, entry.IsNegative);
    }
}
