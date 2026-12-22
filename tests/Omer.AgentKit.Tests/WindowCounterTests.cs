using Microsoft.Extensions.Time.Testing;

namespace Omer.AgentKit.Tests;

public class WindowCounterTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    [Fact]
    public void Counts_until_the_window_of_the_first_event_ends()
    {
        var time = new FakeTimeProvider();
        var c = new WindowCounter(time, Hour);
        Assert.Equal((0, 1, 2), (c.Count("a"), c.Add("a"), c.Add("a")));
        time.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal((3, 0), (c.Add("a"), c.Count("b")));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal((0, 1), (c.Count("a"), c.Add("a")));
        c.Reset("a");
        Assert.Equal(0, c.Count("a"));
    }

    [Fact]
    public void Never_holds_more_than_its_capacity_and_forgets_the_oldest_first()
    {
        var time = new FakeTimeProvider();
        var c = new WindowCounter(time, Hour, 100);
        for (var i = 0; i < 1000; i++)
        {
            c.Add("k" + i);
            time.Advance(TimeSpan.FromSeconds(1));
            Assert.InRange(c.Size, 1, 100);
        }
        Assert.Equal((1, 0), (c.Count("k999"), c.Count("k0")));
    }

    [Fact]
    public void Ended_windows_make_room_before_live_ones()
    {
        var time = new FakeTimeProvider();
        var c = new WindowCounter(time, Hour, 4);
        c.Add("eski1");
        c.Add("eski2");
        time.Advance(Hour);
        c.Add("yeni1");
        c.Add("yeni2");
        c.Add("yeni3");
        Assert.Equal((3, 1, 1), (c.Size, c.Count("yeni1"), c.Count("yeni3")));
    }

    [Fact]
    public async Task Events_from_many_threads_are_all_counted()
    {
        var c = new WindowCounter(TimeProvider.System, Hour);
        await Parallel.ForAsync(0, 1000, (_, _) => { c.Add(new string('x', 100_000)); return ValueTask.CompletedTask; });
        Assert.Equal(1000, c.Count(new string('x', 100_000)));
    }
}
