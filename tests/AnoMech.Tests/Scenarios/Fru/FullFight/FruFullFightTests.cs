using AnoMech.Core.Native.Interfaces;
using AnoMech.Core.SimObjects;
using AnoMech.Scenarios.Fru.FullFight;
using static AnoMech.Scenarios.Fru.FruConstants;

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
    public void EachBossIsOneActorFromItsEntranceToItsExit()
    {
        uint[] bosses =
        [
            BNpcBaseId.UsurperP2, BNpcBaseId.OracleP3, BNpcBaseId.UsurperP4, BNpcBaseId.OracleP4, BNpcBaseId.FragmentOfFate,
            BNpcBaseId.GreatWyrm, BNpcBaseId.VisionOfGaia, BNpcBaseId.VisionOfRyne, BNpcBaseId.Pandora,
        ];
        var actors = bosses.ToDictionary(b => b, _ => new HashSet<SimEnemy>());
        Run(0, o => o.Start = FruFullFightStart.P2, p =>
        {
            foreach (var enemy in p.World.Children.OfType<SimEnemy>())
                if (actors.TryGetValue(enemy.BNpcBaseId, out var seen)) seen.Add(enemy);
        });
        Assert.Multiple(() =>
        {
            foreach (var (boss, seen) in actors)
                Assert.That(seen, Has.Count.EqualTo(1), $"BNpcBase {boss}");
        });
    }

    [Test]
    public void TheBattleTalkIsTheClearsInItsOrder()
    {
        SimTimeline? timeline = null;
        Run(0, o => o.Start = FruFullFightStart.P1, _ => timeline ??= ((FakeBattleCharas)Natives.BattleCharas).Timeline);
        var lines = timeline!.Rows
            .Where(row => row["kind"] == "director" && row["id"] == "0x80000027")
            .Select(row => Convert.ToUInt32(row["p"].Split(',')[1], 16))
            .ToList();
        Assert.That(lines, Is.EqualTo(FruFullFightLog.BattleTalk.Select(b => b.Line)));
    }

    [Test]
    public void P1PlaysTheRecordedPull()
    {
        var rows = Timeline(FruFullFightStart.P1, stopAt: 20f);
        var fatebreaker = rows.Single(r => r["kind"] == "spawn" && r["id"] == BNpcBaseId.Fatebreaker.ToString());
        Assert.That(fatebreaker["detail"], Does.Contain("layout=0xA55BF4"));
        Assert.That(rows.Count(r => r["kind"] == "spawn" && r["id"] == "17820"), Is.EqualTo(15));
        var cyclonicBreak = rows.Single(r => r["kind"] == "cast" && r["id"] == "40148");
        Assert.That(float.Parse(cyclonicBreak["t"], System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(7.49f).Within(0.1f));
    }

    [Test]
    public void TheEntranceBarrierIsTheZonesOwnOnly()
    {
        var barriers = Timeline(FruFullFightStart.P1, stopAt: 10f).Count(r => r["kind"] == "eobj_spawn" && r["id"] == "2007457");
        Assert.That(barriers, Is.EqualTo(1));
    }

    [Test]
    public void ARecordedMarkerShowsOnThePartyMemberItIsSentTo()
    {
        var markers = Timeline(FruFullFightStart.P1, stopAt: 30f).Where(r => r["kind"] == "ac" && r["id"] == "0x22").ToList();
        Assert.That(markers, Is.Not.Empty);
        Assert.That(markers.Select(r => r["p"].Split(',')[1]), Is.EqualTo(markers.Select(r => $"0x{Convert.ToUInt32(r["actor"], 16):X}")));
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

    private static IReadOnlyList<Dictionary<string, string>> Timeline(FruFullFightStart start, float stopAt)
    {
        SimTimeline? timeline = null;
        ScenarioRun.Execute(typeof(FruFullFightScenario), 0, 1, new ScenarioRunOptions
        {
            Overrides = o => ((FruFullFightStateOverrides)o).Start = start,
            StopAt = stopAt,
            Probe = _ => timeline ??= ((FakeBattleCharas)Natives.BattleCharas).Timeline,
        });
        return timeline!.Rows;
    }

    private static (ScenarioRun Run, float Seconds) Run(int strat, Action<FruFullFightStateOverrides> configure,
        Action<ScenarioProbe>? probe = null)
    {
        var frames = 0;
        var run = ScenarioRun.Execute(typeof(FruFullFightScenario), strat, 1, new ScenarioRunOptions
        {
            Overrides = o => configure((FruFullFightStateOverrides)o),
            Probe = p =>
            {
                frames++;
                probe?.Invoke(p);
            },
        });
        return (run, frames * ScenarioRun.FrameSeconds);
    }
}
