using System;
using System.Numerics;
using System.Threading.Tasks;
using AnoMech.Core.Native.Interfaces;

namespace AnoMech.Xivsim;

// This client's seat in a xivsim room: reports the real character's position, facing and movement
// as xivsim's browser client does, about every SendInterval. Inside an AnoMech zone positions are
// the arena's; anywhere else they count from where the character stood on joining.
internal sealed class XivsimBridge : IDisposable
{
    private const float SendInterval = 1f / 48f;
    // Below this the character counts as standing.
    private const float WalkingSpeed = 0.1f;

    private XivsimClient? client;
    private Vector3? anchor;
    private Vector3? lastPosition;
    private float sinceSend;
    private bool simFrozen;

    public XivsimClient? Client => client;
    public bool Record { get; set; }
    public static string RecordingDirectory => System.IO.Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "xivsim");
    public bool UsesArena => Plugin.Game.World.Map.IsInInstance;

    public void Join(XivsimRoomLink room, string name, string job)
    {
        Leave();
        client = new XivsimClient(room, name, job);
        if (Record) client.Recorder = new XivsimRecorder(RecordingDirectory);
        anchor = null;
        lastPosition = null;
        _ = Task.Run(client.ConnectAsync);
    }

    public void Leave()
    {
        client?.Recorder?.Dispose();
        client?.Dispose();
        client = null;
    }

    // A paused room holds the sim's clock: statuses, casts and scheduled steps wait with it.
    public void FreezeSim(bool frozen)
    {
        if (simFrozen == frozen) return;
        simFrozen = frozen;
        Plugin.Game.EventTimeScale = frozen ? 0f : 1f;
    }

    public void Tick(float deltaSeconds)
    {
        if (simFrozen && (client is null || Plugin.Game.ActiveScenario is not XivsimMirror)) FreezeSim(false);
        if (client is null) return;
        client.Tick();
        sinceSend += deltaSeconds;
        if (sinceSend < SendInterval) return;
        var player = Natives.BattleCharas.LocalPlayer;
        if (!player.Exists) return;
        var elapsed = sinceSend;
        sinceSend = 0f;
        var local = ArenaLocal(player.Position);
        var velocity = lastPosition is { } last ? (local - last) / elapsed : Vector3.Zero;
        lastPosition = local;
        var moving = new Vector2(velocity.X, velocity.Z).Length() > WalkingSpeed;
        client.SendState(XivsimSpace.ToXivsim(local), XivsimSpace.Facing(player.Rotation),
            moving ? XivsimPlayerState.Walk : XivsimPlayerState.Idle,
            XivsimSpace.ToXivsim(velocity) / 1000f);
    }

    private Vector3 ArenaLocal(Vector3 world)
    {
        if (UsesArena) return Plugin.Game.World.Coordinates.ToLocal(world);
        anchor ??= world;
        return world - anchor.Value;
    }

    public void Dispose() => Leave();
}
