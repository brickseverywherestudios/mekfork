using AnoMech.Core.Native.Interfaces;
using AnoMech.Multiplayer;

namespace AnoMech.Tests;

// A peer's own status list is the host's statuses for its seat plus what its own presses give.
// The host only sends its list on a change; a rewrite for one of our own statuses in between must
// carry the host's timers as they stand then, or every debuff on the bar jumps back up.
public class PeerStatusTimerTests
{
    private const ushort HostDebuff = 2455;
    private const ushort UntimedStatus = 2461;
    private const ushort OwnBuff = 125; // Raging Strikes: not one the host shows for us

    private double now;
    private FakeBattleCharas charas = null!;
    private PeerProxy proxy = null!;

    [SetUp]
    public void SetUp()
    {
        now = 100;
        charas = new FakeBattleCharas();
        proxy = new PeerProxy(charas.LocalPlayer, PeerSeat.LocalPlayer, (_, _, _, _) => { }, () => now);
    }

    private StatusSlot Shown(ushort statusId) => charas.Player.StatusSlots.Single(s => s.StatusId == statusId);

    [Test]
    public void OurOwnStatusChangingDoesNotSetTheHostsTimersBack()
    {
        proxy.ApplyHostStatuses([new StatusSlot(HostDebuff, 0, 21f, 0)], 100_000, 10_000, 0);
        now += 8;
        proxy.ReceiveStatusList([default, new StatusSlot(OwnBuff, 0, 15f, 0)], 100_000, 10_000, 0);

        Assert.That(Shown(HostDebuff).RemainingTime, Is.EqualTo(13f).Within(1e-3f));
        Assert.That(Shown(OwnBuff).RemainingTime, Is.EqualTo(15f));
    }

    [Test]
    public void ANewHostListIsShownAsSent()
    {
        proxy.ApplyHostStatuses([new StatusSlot(HostDebuff, 0, 21f, 0)], 100_000, 10_000, 0);
        now += 8;
        proxy.ApplyHostStatuses([new StatusSlot(HostDebuff, 0, 30f, 0)], 100_000, 10_000, 0);

        Assert.That(Shown(HostDebuff).RemainingTime, Is.EqualTo(30f));
    }

    [Test]
    public void AnUntimedHostStatusStaysUntimed()
    {
        proxy.ApplyHostStatuses([new StatusSlot(UntimedStatus, 0, 0f, 0)], 100_000, 10_000, 0);
        now += 8;
        proxy.ReceiveStatusList([default, new StatusSlot(OwnBuff, 0, 15f, 0)], 100_000, 10_000, 0);

        Assert.That(Shown(UntimedStatus).RemainingTime, Is.EqualTo(0f));
    }

    [Test]
    public void AHostTimerThatRanOutStaysTimedUntilTheHostDropsIt()
    {
        proxy.ApplyHostStatuses([new StatusSlot(HostDebuff, 0, 5f, 0)], 100_000, 10_000, 0);
        now += 8;
        proxy.ReceiveStatusList([default, new StatusSlot(OwnBuff, 0, 15f, 0)], 100_000, 10_000, 0);

        Assert.That(Shown(HostDebuff).RemainingTime, Is.GreaterThan(0f).And.LessThan(0.1f));
    }
}
