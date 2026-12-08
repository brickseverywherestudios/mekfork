using System.Diagnostics;
using System.Numerics;
using AnoMech.Xivsim;

namespace AnoMech.Tests;

// Against tools/xivsim/fake-server.mjs, which needs Node: start it (port 3000, password
// devpassword) and run these by name.
[Explicit("needs tools/xivsim/fake-server.mjs running")]
public class XivsimClientTests
{
    private static readonly XivsimRoomLink Room = new("http://127.0.0.1", "3000", "devpassword");

    [Test]
    public async Task AClientJoinsSyncsTheClockAndHearsItsOwnUpdates()
    {
        using var client = new XivsimClient(Room, "Tester", "sch");
        await client.ConnectAsync();
        Assert.That(client.Status, Is.Not.EqualTo(XivsimStatus.Failed), client.Failure);

        await Until(() => client.Status == XivsimStatus.Joined && client.ClockDeltaMs is not null, client);
        Assert.That(client.PlayerId, Is.Not.Null);
        Assert.That(Math.Abs(client.ClockDeltaMs!.Value), Is.LessThan(1000));

        client.SendState(new Vector2(1.25f, -0.5f), Vector2.UnitY, XivsimPlayerState.Walk, Vector2.Zero);
        await Until(() => client.Players[client.PlayerId!.Value].Last?.Position == new Vector2(1.25f, -0.5f), client);
    }

    [Test]
    public async Task ARecordingHoldsWhatTheRoomSent()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"xivsim-rec-{Guid.NewGuid():N}");
        using var client = new XivsimClient(Room, "Tester", "sch");
        using (client.Recorder = new XivsimRecorder(dir))
        {
            await client.ConnectAsync();
            await Until(() => client.Status == XivsimStatus.Joined, client);
        }
        var lines = File.ReadAllLines(client.Recorder.Path);
        Assert.That(lines, Has.Some.Contains("\"e\":\"passOK\""));
        Directory.Delete(dir, true);
    }

    private static async Task Until(Func<bool> done, XivsimClient client)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(20)) Assert.Fail($"timed out in {client.Status}");
            client.Tick();
            await Task.Delay(20);
        }
    }
}
