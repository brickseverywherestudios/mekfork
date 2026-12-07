using System.Numerics;
using AnoMech.Xivsim;

namespace AnoMech.Tests;

public class XivsimProtocolTests
{
    [Test]
    public void ARoomLinkNamesItsServerPortAndPassword()
    {
        Assert.That(XivsimRoomLink.TryParse("https://www.xivsim.com/fru/#https://server.na2.xivsim.com...3009...AbCdEf0123456789wxyz", out var room));
        Assert.That(room, Is.EqualTo(new XivsimRoomLink("https://server.na2.xivsim.com", "3009", "AbCdEf0123456789wxyz")));
    }

    [TestCase("https://www.xivsim.com/fru/")]
    [TestCase("https://www.xivsim.com/fru/#https://server.na2.xivsim.com...3009")]
    [TestCase("https://www.xivsim.com/fru/#server.na2.xivsim.com...3009...pw")]
    [TestCase("https://www.xivsim.com/fru/#https://server.na2.xivsim.com...port...pw")]
    public void AnythingElseIsNoRoom(string link) => Assert.That(XivsimRoomLink.TryParse(link, out _), Is.False);

    [TestCase("0|1|0|0|0|10000|0|0|0")]
    [TestCase("0|1|-15865|12988|5438|-8392|4|27|-42")]
    [TestCase("0|1|2421|4521|-9958|-917|3|0|0")]
    public void APipeUpdateReadsAndWritesAsTheBrowserSendsIt(string raw)
    {
        Assert.That(XivsimPlayerUpdate.TryDecode(raw, out var update));
        Assert.That(update.Encode(), Is.EqualTo(raw));
    }

    [Test]
    public void APipeUpdateIsInArenaUnits()
    {
        XivsimPlayerUpdate.TryDecode("0|7|-272|-8634|0|10000|1|0|6", out var update);
        Assert.Multiple(() =>
        {
            Assert.That(update.PlayerId, Is.EqualTo(7));
            Assert.That(update.Position.X, Is.EqualTo(-0.0272f).Within(1e-6f));
            Assert.That(update.Position.Y, Is.EqualTo(-0.8634f).Within(1e-6f));
            Assert.That(update.State, Is.EqualTo(XivsimPlayerState.Walk));
        });
    }

    [Test]
    public void TheArenaIsFourYalmsToAUnitWithNorthAtPlusZAndWestAtPlusX()
    {
        Assert.That(XivsimSpace.ToXivsim(new Vector3(20f, 0f, -8f)), Is.EqualTo(new Vector2(-5f, 2f)));
        Assert.That(XivsimSpace.ToArena(new Vector2(-5f, 2f)), Is.EqualTo(new Vector3(20f, 0f, -8f)));
    }

    [TestCase("SCH", "sch")]
    [TestCase("SGE", "sch")]
    [TestCase("PCT", "smn")]
    [TestCase("VPR", "nin")]
    public void AJobXivsimLacksPlaysAsOneOfItsRole(string abbreviation, string expected)
        => Assert.That(XivsimJobs.FromAbbreviation(abbreviation), Is.EqualTo(expected));

    [TestCase(114, "Dark Aero III")]
    [TestCase(112, "Return")]
    [TestCase(8, "Magic Vulnerability Up")]
    [TestCase(95, "Buff 95")]
    public void ABuffIsNamedFromTheClientsTable(int id, string name) => Assert.That(XivsimBuffs.Name(id), Is.EqualTo(name));
}
