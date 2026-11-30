using AnoMech.Core.Game;

namespace AnoMech.Tests;

public class EventSchedulerTests
{
    [Test]
    public void ARestartedClockKeepsWhatIsQueuedTheSameTimeAway()
    {
        var events = new EventScheduler();
        var fired = new List<float>();
        events.Add(5f, () => fired.Add(events.Elapsed));
        events.Tick(3f);

        events.RestartClock();

        Assert.That(events.Elapsed, Is.Zero);
        events.Tick(1.9f);
        Assert.That(fired, Is.Empty);
        events.Tick(0.1f);
        Assert.That(fired, Is.EqualTo(new[] { 2f }).Within(1e-4f));
    }

    [Test]
    public void AnEntryAddedAfterARestartCountsFromIt()
    {
        var events = new EventScheduler();
        var fired = false;
        events.Tick(10f);
        events.RestartClock();
        events.Add(1f, () => fired = true);

        events.Tick(1f);

        Assert.That(fired, Is.True);
    }
}
