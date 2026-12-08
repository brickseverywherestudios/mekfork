using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using AnoMech.Core;

namespace AnoMech.Xivsim;

internal enum XivsimStatus
{
    Connecting,
    Joining,
    Joined,
    Closed,
    Failed,
}

internal sealed record XivsimPlayer(int Id, string Name, string Job)
{
    public XivsimPlayerUpdate? Last { get; set; }
    public Dictionary<int, (long StartMs, int DurationMs)> Buffs { get; } = new();
}

internal sealed record XivsimEnemy(int Id, string Name)
{
    public Vector2 Position { get; set; }
    public Vector2 LookAt { get; set; }
    public bool Visible { get; set; } = true;
    public bool Targetable { get; set; }
    public int State { get; set; }
}

// A hitbox an enemy cast: its shape as JSON (circle, pie, line, donut), when it goes off on the
// server's clock, and whether it shows.
internal sealed record XivsimAbility(int Id, int EnemyId, string Name, bool Visible, long CastStartMs, int CastTimeMs, int Potency, JsonObject Shape)
{
    public long EndsMs => CastStartMs + CastTimeMs;
}

// One player's seat in a xivsim room: joins from a room link, keeps the server's clock, and keeps
// the room's players, enemies, active hitboxes and buffs as the server reports them. Tick on the
// Framework thread drains what arrived.
internal sealed class XivsimClient : IDisposable
{
    private const int ClockSamples = 20;
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(15);

    private readonly XivsimRoomLink room;
    private readonly string name;
    private readonly string job;
    private readonly GeckosChannel channel = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<long> deltas = [];
    private long pingSentMs;
    private long? epochAtStartMs;

    public XivsimStatus Status { get; private set; } = XivsimStatus.Connecting;
    public string? Failure { get; private set; }
    public int? PlayerId { get; private set; }
    // Server epoch ms = local epoch ms - ClockDeltaMs; null until the handshake's pings are in.
    public long? ClockDeltaMs { get; private set; }
    public long? LatencyMs { get; private set; }
    public string? Map { get; private set; }
    public Dictionary<string, int> PartyPositions { get; } = new();

    public Dictionary<int, XivsimPlayer> Players { get; } = new();
    public Dictionary<int, XivsimEnemy> Enemies { get; } = new();
    public List<XivsimAbility> Abilities { get; } = [];

    // Every message as it arrives, raw pipe updates excepted.
    public event Action<string, JsonNode?>? Received;

    public XivsimClient(XivsimRoomLink room, string name, string job)
    {
        this.room = room;
        this.name = name;
        this.job = job;
        channel.Closed += () => { if (Status is not XivsimStatus.Failed) Status = XivsimStatus.Closed; };
    }

    public async Task ConnectAsync()
    {
        try
        {
            await channel.ConnectAsync(room.ServerUrl, room.Port, OpenTimeout);
            Status = XivsimStatus.Joining;
            channel.Emit("password", JsonValue.Create(room.Password));
        }
        catch (Exception e)
        {
            Status = XivsimStatus.Failed;
            Failure = e.Message;
            DiagnosticLog.Info($"[Xivsim] Join failed: {e.Message}{Environment.NewLine}{channel.Report()}");
        }
    }

    public string ConnectionReport() => channel.Report();

    public long LocalEpochMs => (epochAtStartMs ??= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - clock.ElapsedMilliseconds) + clock.ElapsedMilliseconds;
    public long ServerNowMs => LocalEpochMs - (ClockDeltaMs ?? 0);

    // Set to record what the room sends.
    public XivsimRecorder? Recorder { get; set; }

    public void Tick()
    {
        foreach (var message in channel.Drain())
        {
            if (message.Event == GeckosMessage.RawEvent)
                Recorder?.Raw(ServerNowMs, message.Raw ?? "");
            else
                Recorder?.Event(ServerNowMs, message.Event, message.Data);
            if (message.Event == GeckosMessage.RawEvent)
            {
                if (message.Raw is { } raw && XivsimPlayerUpdate.TryDecode(raw, out var update) && Players.TryGetValue(update.PlayerId, out var player))
                    player.Last = update;
                continue;
            }
            try
            {
                Handle(message.Event, message.Data);
            }
            catch (Exception e)
            {
                DiagnosticLog.Warn($"[Xivsim] {message.Event} not understood: {e.Message}");
            }
            Received?.Invoke(message.Event, message.Data);
        }
        Abilities.RemoveAll(a => a.EndsMs + 3000 < ServerNowMs);
    }

    private void Handle(string eventName, JsonNode? data)
    {
        switch (eventName)
        {
            case "passOK":
                Map = data?["m"]?.GetValue<string>();
                Ping();
                break;
            case "pong":
                OnPong(data?["now"]?.GetValue<long>() ?? 0);
                break;
            case "setId":
                PlayerId = data!["id"]!.GetValue<int>();
                Players[PlayerId.Value] = new XivsimPlayer(PlayerId.Value, name, job);
                foreach (var p in data["players"]?.AsArray() ?? [])
                    AddPlayer(p!["id"]!.GetValue<int>(), p["name"]?.GetValue<string>() ?? "", p["job"]?.GetValue<string>() ?? "");
                channel.EmitReliable("setPlayerData", new JsonObject
                {
                    ["id"] = PlayerId.Value, ["job"] = job, ["name"] = name, ["inputType"] = 0,
                });
                channel.Emit("mapLoaded", new JsonObject { ["pid"] = PlayerId.Value });
                Status = XivsimStatus.Joined;
                break;
            case "mapChange":
                Map = data?["m"]?.GetValue<string>();
                if (PlayerId is { } me) channel.Emit("mapLoaded", new JsonObject { ["pid"] = me });
                break;
            case "newPlayer":
                AddPlayer(data!["id"]!.GetValue<int>(), data["name"]?.GetValue<string>() ?? "", data["job"]?.GetValue<string>() ?? "");
                break;
            case "playerDisconnected":
                Players.Remove(data!["id"]!.GetValue<int>());
                break;
            case "partyPositions":
                PartyPositions.Clear();
                foreach (var (role, seat) in data!.AsObject()) PartyPositions[role] = seat!.GetValue<int>();
                break;
            case "newEnemy":
                var enemy = new XivsimEnemy(data!["i"]!.GetValue<int>(), data["name"]?.GetValue<string>() ?? "")
                {
                    Targetable = data["t"]?.GetValue<bool>() ?? false,
                };
                UpdateEnemy(enemy, data);
                Enemies[enemy.Id] = enemy;
                break;
            case "enemiesUpdate":
                foreach (var e in data!.AsArray())
                    if (Enemies.TryGetValue(e!["i"]!.GetValue<int>(), out var known)) UpdateEnemy(known, e);
                break;
            case "hideEnemy":
            case "showEnemy":
                if (Enemies.TryGetValue(data!["i"]!.GetValue<int>(), out var shown)) shown.Visible = eventName == "showEnemy";
                break;
            case "rEnemy":
                Enemies.Remove(data!["id"]!.GetValue<int>());
                break;
            case "newEnemyAbility":
                Abilities.Add(new XivsimAbility(data!["id"]!.GetValue<int>(), data["enemyId"]!.GetValue<int>(), data["name"]?.GetValue<string>() ?? "",
                    data["visible"]?.GetValue<bool>() ?? true, data["castStart"]!.GetValue<long>(), data["castTime"]!.GetValue<int>(),
                    data["potency"]?.GetValue<int>() ?? 0, data["shape"]!.AsObject()));
                break;
            case "buff":
                if (Players.TryGetValue(data!["p"]!.GetValue<int>(), out var holder))
                    holder.Buffs[data["i"]!.GetValue<int>()] = (data["c"]!.GetValue<long>(), data["d"]!.GetValue<int>());
                break;
            case "buffExpired":
                if (Players.TryGetValue(data!["p"]!.GetValue<int>(), out var losing)) losing.Buffs.Remove(data["i"]!.GetValue<int>());
                break;
            case "reset":
                Enemies.Clear();
                Abilities.Clear();
                foreach (var p in Players.Values) p.Buffs.Clear();
                if (PlayerId is { } id) channel.Emit("resetOK", new JsonObject { ["i"] = id });
                break;
        }
    }

    // Each field the server leaves false is one it doesn't change this time.
    private static void UpdateEnemy(XivsimEnemy enemy, JsonNode data)
    {
        enemy.Position = new Vector2(data["x"]!.GetValue<float>(), data["z"]!.GetValue<float>());
        if (data["j"] is { } j && data["k"] is { } k) enemy.LookAt = new Vector2(j.GetValue<float>(), k.GetValue<float>());
        if (data["s"] is { } s) enemy.State = s.GetValue<int>();
    }

    private void AddPlayer(int id, string playerName, string playerJob)
    {
        if (id != PlayerId) Players[id] = new XivsimPlayer(id, playerName, playerJob);
    }

    private void Ping()
    {
        pingSentMs = LocalEpochMs;
        channel.EmitReliable("ping", new JsonObject());
    }

    private void OnPong(long serverNowMs)
    {
        var now = LocalEpochMs;
        LatencyMs = (now - pingSentMs) / 2;
        if (ClockDeltaMs is not null) return;
        deltas.Add(now - LatencyMs.Value - serverNowMs);
        if (deltas.Count < ClockSamples)
        {
            Ping();
            return;
        }
        var sorted = deltas.Order().ToList();
        var middle = (int)Math.Ceiling(sorted.Count / 2.0);
        ClockDeltaMs = sorted.Count % 2 == 0 ? (sorted[middle] + sorted[middle - 1]) / 2 : sorted[middle - 1];
    }

    public void SendState(Vector2 position, Vector2 facing, XivsimPlayerState state, Vector2 velocityPerMs)
    {
        if (PlayerId is not { } id || Status != XivsimStatus.Joined) return;
        var update = new XivsimPlayerUpdate(id, position, facing, state, velocityPerMs);
        Players[id].Last = update;
        channel.EmitRaw(update.Encode());
    }

    public void Send(string eventName, JsonNode? data, bool reliable = false)
    {
        if (reliable) channel.EmitReliable(eventName, data);
        else channel.Emit(eventName, data);
    }

    public void Dispose()
    {
        Status = XivsimStatus.Closed;
        channel.Dispose();
    }
}
