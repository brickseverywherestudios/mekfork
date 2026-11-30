using AnoMech.Scenarios.Fru.FullFight;

namespace AnoMech.Tests;

public class FruFullFightTests
{
    [TestCase(FruFullFightStart.P2)]
    [TestCase(FruFullFightStart.Intermission)]
    [TestCase(FruFullFightStart.P3)]
    [TestCase(FruFullFightStart.P4)]
    [TestCase(FruFullFightStart.P5)]
    public void EveryStratClearsFromAPhaseStart(FruFullFightStart start)
    {
        foreach (var strat in new[] { 0, 1 })
        {
            var run = Run(strat, o => o.Start = start);
            Assert.That(run.Run.Passed, run.Run.ToString);
        }
    }

    [Test]
    public void P5FollowsP4sKillWhateverP1sIs()
    {
        var baseline = Run(0, o => o.Start = FruFullFightStart.P4).Seconds;
        var laterP1 = Run(0, o =>
        {
            o.Start = FruFullFightStart.P4;
            o.P1KillAt = FruFullFightStateOverrides.DefaultP1KillAt + 5f;
        }).Seconds;
        var laterP4 = Run(0, o =>
        {
            o.Start = FruFullFightStart.P4;
            o.P4KillAt = FruFullFightStateOverrides.DefaultP4KillAt + 10f;
        }).Seconds;
        Assert.That(laterP1, Is.EqualTo(baseline - 5f).Within(0.1f));
        Assert.That(laterP4, Is.EqualTo(baseline + 10f).Within(0.1f));
    }

    [Test]
    public void P4CantDieBeforeCrystallizeTimeEnds()
    {
        var earliest = Run(0, o =>
        {
            o.Start = FruFullFightStart.P4;
            o.P4KillAt = 0f;
        });
        var atTheFloor = Run(0, o =>
        {
            o.Start = FruFullFightStart.P4;
            o.P4KillAt = o.EarliestP4KillAt;
        });
        Assert.That(earliest.Run.Passed, earliest.Run.ToString);
        Assert.That(earliest.Seconds, Is.EqualTo(atTheFloor.Seconds).Within(0.1f));
    }

    private static (ScenarioRun Run, float Seconds) Run(int strat, Action<FruFullFightStateOverrides> configure)
    {
        var frames = 0;
        var run = ScenarioRun.Execute(typeof(FruFullFightScenario), strat, 1, new ScenarioRunOptions
        {
            Overrides = o => configure((FruFullFightStateOverrides)o),
            Probe = _ => frames++,
        });
        return (run, frames * ScenarioRun.FrameSeconds);
    }
}
