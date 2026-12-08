using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using AnoMech.Core;
using AnoMech.Core.EnemyActions;
using AnoMech.Core.Game;
using AnoMech.Core.Game.Ai;
using AnoMech.Core.Game.Party;
using AnoMech.Core.SimObjects;
using AnoMech.Scenarios;
using AnoMech.Scenarios.Fru;
using static AnoMech.Scenarios.Fru.FruConstants;
using Actions = AnoMech.Scenarios.Fru.FruActions;

namespace AnoMech.Xivsim;

// The xivsim room drawn in FRU's P4 arena as the game would draw Crystallize Time. Nothing here
// decides anything: what spawns, when it casts, where it hits and what it does to this player all
// come from the room, and the casts carry no effects, so xivsim alone says who got hit.
internal sealed class XivsimMirror : IScenario
{
    private const float ArenaRadius = 5f;
    private const float RunsUntilStopped = 24 * 3600f;
    private const int LethalPotency = 999999;
    private const uint QuickenColor = 0xFFFF00;
    private const uint SlowColor = 0x6C3BAA;
    private const byte DragonSpawnScale = 8;
    private const uint PuddleArg2Base = 0x50;
    private const float PuddleTakenWithin = 3f;
    private const float PuddleFadeOut = 3.3f;
    private const int WyrmfangBuff = 116;

    // xivsim's buff ids against the game's statuses.
    // UNVERIFIED: 109 Light Share as Unholy Darkness; 105-108 have not been seen in a room yet.
    private static readonly Dictionary<int, ushort> Statuses = new()
    {
        [8] = StatusId.MagicVulnerabilityUp,
        [105] = StatusId.DarkEruptionWaiting,
        [106] = StatusId.CrystallizeReturnWaiting,
        [107] = StatusId.DarkBlizzardWaiting,
        [108] = StatusId.DarkWaterWaiting,
        [109] = StatusId.UnholyDarknessWaiting,
        [112] = StatusId.Return,
        [113] = StatusId.Stun,
        [114] = StatusId.DarkAeroWaiting,
        [115] = StatusId.Wyrmclaw,
        [116] = StatusId.Wyrmfang,
    };

    public string Name => "xivsim room";
    public IPhase Phase => FruZone.P4;
    public bool SupportsSolo => true;
    public IReadOnlyList<IScenarioAi> AiStrats => [];

    private readonly Queue<(string Event, JsonNode? Data)> inbox = new();
    private SimWorld world = null!;
    private XivsimClient? client;
    private SimEnemy? oracle;
    private readonly Dictionary<int, SimEnemy> enemies = new();
    private readonly Dictionary<int, int> hourglassSlots = new();
    private readonly Dictionary<int, SimEnemy> heads = new();
    private readonly Dictionary<int, SimTether> tethers = new();
    private uint puddlesDropped;
    private bool outsideWall;
    private readonly Dictionary<int, (Vector3 At, SimEventObject? Visual)> puddles = new();
    private readonly Dictionary<int, PartyRole> seats = new();

    public void Run(SimWorld worldParam, int? selectedAi)
    {
        world = worldParam;
        inbox.Clear();
        enemies.Clear();
        hourglassSlots.Clear();
        heads.Clear();
        tethers.Clear();
        puddlesDropped = 0;
        puddles.Clear();
        seats.Clear();
        oracle = null;
        Attach(Plugin.Xivsim.Client);
        world.Events.Add(RunsUntilStopped, () => { });
        // xivsim owns the death wall: AnoMech's would kill a character nothing here can revive.
        world.EnforceArenaBoundary(float.PositiveInfinity);
        outsideWall = false;
    }

    private void Attach(XivsimClient? next)
    {
        if (ReferenceEquals(client, next)) return;
        if (client is not null) client.Received -= OnReceived;
        client = next;
        if (client is not null) client.Received += OnReceived;
    }

    private void OnReceived(string eventName, JsonNode? data)
    {
        if (Plugin.Game.ActiveScenario != this)
        {
            Attach(null);
            return;
        }
        inbox.Enqueue((eventName, data?.DeepClone()));
    }

    public void Tick(float delta, float elapsed)
    {
        Attach(Plugin.Xivsim.Client);
        if (client is null) return;
        while (inbox.TryDequeue(out var message))
        {
            try
            {
                Handle(message.Event, message.Data);
            }
            catch (Exception e)
            {
                DiagnosticLog.Warn($"[XivsimMirror] {message.Event} not shown: {e.Message}");
            }
        }
        SyncEnemies();
        SyncPlayers();
        ReportWallDeath();
    }

    // Each other player in the room takes a free seat, the one their job would skip if it can.
    private void SyncPlayers()
    {
        var others = client!.Players.Values.Where(p => p.Id != client.PlayerId).ToList();
        var changed = seats.Keys.Except(others.Select(p => p.Id)).ToList().Count(id => seats.Remove(id)) > 0;
        foreach (var player in others.Where(p => !seats.ContainsKey(p.Id)))
        {
            var taken = seats.Values.Append(world.Party.PlayerRole).ToHashSet();
            var wanted = PartyPresets.SkipRoleForJob((uint)XivsimJobs.Id(player.Job));
            var free = Enum.GetValues<PartyRole>().Where(r => !taken.Contains(r)).OrderBy(r => r != wanted).ToList();
            if (free.Count == 0) continue;
            seats[player.Id] = free[0];
            changed = true;
        }
        if (changed)
        {
            var bare = others.Where(p => seats.ContainsKey(p.Id) && world.Party.Get(seats[p.Id]) is not SimNetworkPuppet).ToList();
            world.SeatParty(Roster(others));
            foreach (var player in bare)
            foreach (var (buff, (startMs, durationMs)) in player.Buffs)
                ApplyBuff(player.Id, buff, startMs, durationMs);
        }
        foreach (var player in others)
            if (seats.TryGetValue(player.Id, out var role) && world.Party.Get(role) is SimNetworkPuppet puppet && player.Last is { } pose)
                puppet.ApplyNetworkPose(XivsimSpace.ToArena(pose.Position), Rotation(pose.Facing),
                    XivsimSpace.ToArena(pose.VelocityPerMs) * 1000f, pose.State == XivsimPlayerState.Jump);
    }

    private IReadOnlyList<PartySlot?> Roster(IEnumerable<XivsimPlayer> others)
    {
        var roster = new PartySlot?[8];
        roster[(int)world.Party.PlayerRole] = new PlayerSlot();
        foreach (var player in others)
            if (seats.TryGetValue(player.Id, out var role))
                roster[(int)role] = new PuppetSlot(PartyPresets.Standard[(int)role] with { Name = player.Name, ClassJob = (byte)XivsimJobs.Id(player.Job) });
        return roster;
    }

    private static float Rotation(Vector2 facing)
    {
        var arena = XivsimSpace.ToArena(facing);
        return MathF.Atan2(arena.X, arena.Z);
    }

    private void Handle(string eventName, JsonNode? data)
    {
        switch (eventName)
        {
            case "newEnemyAbility": OnAbility(data!); break;
            case "newTether": OnTether(data!); break;
            case "tetherExpired": RemoveTether(data!["i"]!.GetValue<int>()); break;
            case "newOrb": OnOrb(data!); break;
            case "orbExpired": RemoveHead(data!["i"]!.GetValue<int>()); break;
            case "enemiesUpdate": MoveHeads(data!.AsArray()); break;
            case "hideEnemy": SetShown(data!["i"]!.GetValue<int>(), false); break;
            case "showEnemy": SetShown(data!["i"]!.GetValue<int>(), true); break;
            case "buff": OnBuff(data!); break;
            case "abilityEnded": TakePuddle(data!["a"]!.GetValue<int>()); break;
            case "buffExpired": OnBuffExpired(data!); break;
            case "playerDamageTaken": OnDamage(data!); break;
            case "akb": OnPush(data!); break;
            case "rkb": OnPushAway(data!); break;
            case "overridePosition": OnOverridePosition(data!); break;
            case "gamePaused": Plugin.Xivsim.FreezeSim(true); break;
            case "gameUnpaused": Resume(); break;
            case "reset": Clear(); break;
        }
    }

    private bool IsMe(JsonNode? id) => id is not null && client?.PlayerId == id.GetValue<int>();

    private static Vector3 ToArena(float x, float z) => XivsimSpace.ToArena(new Vector2(x, z));

    private static Vector3 ToArena(JsonNode node, string x = "x", string z = "z")
        => ToArena(node[x]!.GetValue<float>(), node[z]!.GetValue<float>());

    private float SecondsUntil(long serverMs) => MathF.Max(0f, (serverMs - client!.ServerNowMs) / 1000f);

    private void SyncEnemies()
    {
        foreach (var (id, xivsim) in client!.Enemies)
        {
            if (enemies.TryGetValue(id, out var spawned))
            {
                var at = XivsimSpace.ToArena(xivsim.Position);
                if (Vector3.Distance(spawned.Position, at) > 0.05f) spawned.SetPosition(at);
                continue;
            }
            if (xivsim.Position.Length() > ArenaRadius) continue;
            if (Spawn(xivsim) is { } enemy) enemies[id] = enemy;
        }
        foreach (var id in enemies.Keys.Where(id => !client.Enemies.ContainsKey(id)).ToList()) Remove(id);
    }

    private SimEnemy? Spawn(XivsimEnemy xivsim)
    {
        var at = XivsimSpace.ToArena(xivsim.Position);
        switch (xivsim.Name)
        {
            case "Gaia":
                oracle = world.SpawnEnemy(new EnemySpawnConfig(
                    BNpcBaseId: BNpcBaseId.OracleP4,
                    NameId: BNpcNameId.Oracle,
                    Level: Level,
                    Targetable: true,
                    EnemyList: EnemyListMode.OnlyWhenVisible,
                    Placement: new Placement(at, MathF.PI),
                    LayoutId: LayoutId.OracleP4,
                    Appearance: Appearance.Oracle));
                return oracle;
            case "Hourglass":
                var slot = HourglassSlot(at);
                hourglassSlots[xivsim.Id] = slot;
                SetHourglassScenery(MapEffect.RelativityHourglassShow, slot);
                return world.SpawnEnemy(new EnemySpawnConfig(
                    BNpcBaseId: BNpcBaseId.SorrowsHourglassP4,
                    NameId: BNpcNameId.SorrowsHourglass,
                    Level: Level,
                    Placement: new Placement(at, MathF.Atan2(-at.X, -at.Z)),
                    LayoutId: LayoutId.CrystallizeHourglass));
            case "Crystal2":
                return world.SpawnEnemy(new EnemySpawnConfig(
                    BNpcBaseId: BNpcBaseId.FragmentOfFate,
                    NameId: BNpcNameId.FragmentOfFate,
                    Level: Level,
                    Targetable: true,
                    EnemyList: EnemyListMode.Never,
                    Placement: new Placement(at, 0f),
                    DisplayFlags: 0x40003,
                    LayoutId: LayoutId.FragmentOfFate,
                    IsHostile: false,
                    Statuses: [new(StatusId.Incurable)]));
            default:
                return null;
        }
    }

    // The game's hourglass slots run clockwise from the north.
    private static int HourglassSlot(Vector3 at)
    {
        var slot = (int)MathF.Round(MathF.Atan2(at.X, -at.Z) / (MathF.PI / 3f));
        return (slot % 6 + 6) % 6;
    }

    private void SetHourglassScenery(uint state, int slot) => world.Map.AddEffect(state, (byte)(MapEffect.CrystallizeFirstHourglass + slot));

    private void Remove(int id)
    {
        if (!enemies.Remove(id, out var enemy)) return;
        if (hourglassSlots.Remove(id, out var slot)) SetHourglassScenery(MapEffect.HourglassHide, slot);
        if (enemy == oracle) oracle = null;
        enemy.Despawn();
    }

    private void SetShown(int id, bool shown)
    {
        if (!enemies.TryGetValue(id, out var enemy) || enemy != oracle) return;
        enemy.PlayActionTimeline(shown ? TimelineId.OracleShow : TimelineId.OracleHide);
        enemy.SetTargetable(shown);
    }

    private void OnAbility(JsonNode data)
    {
        var name = data["name"]?.GetValue<string>() ?? "";
        var castSeconds = data["castTime"]!.GetValue<int>() / 1000f;
        var endsMs = data["castStart"]!.GetValue<long>() + data["castTime"]!.GetValue<int>();
        var remaining = SecondsUntil(endsMs);
        var shape = data["shape"]!;
        enemies.TryGetValue(data["enemyId"]!.GetValue<int>(), out var caster);
        var sticky = data["sticky"] is { } s && s.GetValueKind() == System.Text.Json.JsonValueKind.Number ? s.GetValue<int>() : (int?)null;
        switch (name)
        {
            case "Crystallize Time":
                world.Map.SetWeather(WeatherId.TimeStop, 0f);
                world.Map.AddEffect(MapEffect.FreezeFloor, MapEffect.OracleStage);
                oracle?.Cast(Shown(Actions.CrystallizeTimeOracle, remaining));
                break;
            case "Maelstrom":
                if (caster is null) break;
                if (hourglassSlots.TryGetValue(data["enemyId"]!.GetValue<int>(), out var slot))
                    SetHourglassScenery(MapEffect.RelativityHourglassEmptying, slot);
                caster.Cast(Shown(Actions.Maelstrom, remaining));
                break;
            case "Tidal Light":
                var from = ToArena(shape);
                var toward = ToArena(shape, "targetX", "targetZ") - from;
                var first = castSeconds > 2f;
                oracle?.CastFromHelper(Shown(first ? Actions.TidalLightFirst : Actions.TidalLightRest, remaining),
                    at: new Placement(from, MathF.Atan2(toward.X, toward.Z)));
                break;
            case "Dark Aero III":
                if (IsMe(sticky is { } holder ? JsonValue.Create(holder) : null))
                    world.Events.Add(remaining, () => { if (world.Party.Player is { } me) oracle?.CastFromHelper(Shown(Actions.DarkAero, 0f), me); });
                break;
            case "Rewind Drop":
                if (sticky is { } dropper && IsMe(JsonValue.Create(dropper)))
                    world.Events.Add(remaining, () => { if (world.Party.Player is { } me) world.PlaceGroundVfx(VfxId.ReturnMarker, me.Position); });
                break;
            case "Longing of the Lost":
                var where = ToArena(shape);
                if (data["persists"]?.GetValue<bool>() == true)
                    DropPuddle(data["id"]!.GetValue<int>(), where, data["persistenceDuration"]?.GetValue<int>() / 1000f ?? 20f);
                else if (heads.Values.MinBy(h => Vector3.DistanceSquared(h.Position, where)) is { } head)
                    head.CastFromHelper(Shown(Actions.LongingOfTheLost, 0f), at: new Placement(where, head.Rotation));
                break;
            case "Spirit Taker":
                if (castSeconds > 0f) oracle?.Cast(ActionId.SpiritTakerCast, animationLock: 0.2f);
                else oracle?.CastFromHelper(Shown(Actions.SpiritTaker, 0f), at: new Placement(ToArena(shape), 0f));
                break;
        }
    }

    // The game's look of the action, with xivsim's timing and none of its effects.
    private static EnemyAction Shown(EnemyAction action, float castSeconds)
        => action with { Effects = [], Cast = action.Cast with { CastSecondsOverride = castSeconds } };

    private void DropPuddle(int abilityId, Vector3 at, float seconds)
    {
        var puddle = world.SpawnEventObject(new EventObjectSpawnConfig
        {
            EObjId = EObjId.DragonPuddle,
            Placement = new Placement(at, 0f),
            EventId = DirectorEventId,
            TargetableStatus = 5,
            Arg2 = (PuddleArg2Base + puddlesDropped++ % 4) << 16 | 3,
        });
        puddles[abilityId] = (at, puddle);
        world.Events.Add(seconds, () =>
        {
            if (puddles.Remove(abilityId)) puddle?.Despawn();
        });
    }

    // UNVERIFIED: that xivsim ends a puddle's hitbox with abilityEnded when someone takes it.
    private void TakePuddle(int abilityId)
    {
        if (!puddles.Remove(abilityId, out var taken)) return;
        taken.Visual?.DirectorEObjMod(7);
        world.Events.Add(PuddleFadeOut, () => taken.Visual?.Despawn());
    }

    // A Wyrmfang that goes while this player stands in a puddle is that puddle taken.
    private void TakePuddleUnderMe()
    {
        if (world.Party.Player is not { } me) return;
        var near = puddles.Where(p => Vector3.Distance(p.Value.At, me.Position) <= PuddleTakenWithin)
            .OrderBy(p => Vector3.Distance(p.Value.At, me.Position)).Select(p => (int?)p.Key).FirstOrDefault();
        if (near is { } id) TakePuddle(id);
    }

    private void OnTether(JsonNode data)
    {
        var color = data["c"]!.GetValue<uint>();
        ushort? tetherId = color switch { QuickenColor => TetherId.Quicken, SlowColor => TetherId.Slow, _ => null };
        if (tetherId is null) return;
        if (End(data["s"]!, data["st"]) is not { } from || End(data["t"]!, data["tt"]) is not { } to) return;
        var seconds = (data["l"]?.GetValue<int>() ?? 0) / 1000f;
        var id = data["i"]!.GetValue<int>();
        RemoveTether(id);
        // An actor holds one tether, so Gaia's several hang off the other ends, as in the game.
        tethers[id] = world.Tether(to, from, tetherId.Value, seconds);
        foreach (var end in new[] { data["s"]!, data["t"]! })
            if (hourglassSlots.TryGetValue(end.GetValue<int>(), out var slot)) SetHourglassScenery(MapEffect.RelativityHourglassFlowing, slot);
    }

    private SimCharacter? End(JsonNode id, JsonNode? kind)
        => kind?.GetValue<string>() == "player"
            ? IsMe(id) ? world.Party.Player : null
            : enemies.GetValueOrDefault(id.GetValue<int>());

    private void RemoveTether(int id)
    {
        if (tethers.Remove(id, out var tether)) tether.Despawn();
    }

    private void OnOrb(JsonNode data)
    {
        if (data["n"]?.GetValue<string>() != "Dragonhead") return;
        var id = data["i"]!.GetValue<int>();
        var at = ToArena(data);
        RemoveHead(id);
        if (world.SpawnEnemy(new EnemySpawnConfig(
                BNpcBaseId: BNpcBaseId.DrachenWanderer,
                NameId: BNpcNameId.DrachenWanderer,
                Level: Level,
                Placement: new Placement(at, 0f),
                LayoutId: LayoutId.DrachenWanderer,
                ModelScale: DragonSpawnScale)) is { } head)
            heads[id] = head;
    }

    // A head is an orb on Gaia, so it moves with Gaia's updates.
    private void MoveHeads(JsonArray update)
    {
        foreach (var enemy in update)
        foreach (var orb in enemy?["o"]?.AsArray() ?? [])
        {
            if (orb is null || !heads.TryGetValue(orb["i"]!.GetValue<int>(), out var head)) continue;
            var at = ToArena(orb);
            var travel = at - head.Position;
            if (travel.Length() < 0.05f) continue;
            head.SetPosition(new Placement(at, MathF.Atan2(travel.X, travel.Z)));
        }
    }

    private void RemoveHead(int id)
    {
        if (!heads.Remove(id, out var head)) return;
        head.Cast(ActionId.DrachenWandererDisappear, animationLock: 4.1f);
        world.Events.Add(4.2f, head.Despawn);
    }

    private SimCharacter? Holder(int playerId)
        => playerId == client?.PlayerId ? world.Party.Player
            : seats.TryGetValue(playerId, out var role) ? world.Party.Get(role) : null;

    private void OnBuff(JsonNode data)
        => ApplyBuff(data["p"]!.GetValue<int>(), data["i"]!.GetValue<int>(), data["c"]!.GetValue<long>(), data["d"]!.GetValue<int>());

    private void ApplyBuff(int playerId, int buff, long startMs, int durationMs)
    {
        if (Holder(playerId) is not { } holder || !Statuses.TryGetValue(buff, out var status)) return;
        var seconds = SecondsUntil(startMs + durationMs);
        if (seconds <= 0f) return;
        holder.RemoveStatus(status);
        holder.AddStatus(status, seconds);
    }

    private void OnBuffExpired(JsonNode data)
    {
        var buff = data["i"]!.GetValue<int>();
        if (Statuses.TryGetValue(buff, out var status)) Holder(data["p"]!.GetValue<int>())?.RemoveStatus(status);
        if (buff == WyrmfangBuff && IsMe(data["p"])) TakePuddleUnderMe();
    }

    private void OnDamage(JsonNode data)
    {
        if (!IsMe(data["id"]) || data["potency"]?.GetValueKind() != System.Text.Json.JsonValueKind.Number) return;
        var potency = data["potency"]!.GetValue<int>();
        var action = data["a"]?.GetValue<string>() ?? "something";
        if (potency >= LethalPotency) Plugin.ToastGui.ShowError($"xivsim: {action} would have killed you");
    }

    // akb: pushed by (x, z) at s units per ms.
    private void OnPush(JsonNode data)
    {
        if (world.Party.Player is not { } me) return;
        var by = ToArena(data);
        var distance = by.Length();
        var speed = data["s"]!.GetValue<float>() * XivsimSpace.YalmsPerUnit * 1000f;
        if (distance < 0.01f || speed <= 0f) return;
        me.Push(MathF.Atan2(by.X, by.Z), distance, distance / speed);
    }

    // rkb: pushed f units away from (x, z) at s units per ms.
    private void OnPushAway(JsonNode data)
    {
        if (world.Party.Player is not { } me) return;
        var distance = data["f"]!.GetValue<float>() * XivsimSpace.YalmsPerUnit;
        var speed = data["s"]!.GetValue<float>() * XivsimSpace.YalmsPerUnit * 1000f;
        if (distance < 0.01f || speed <= 0f) return;
        me.Push(ToArena(data), distance, distance / speed);
    }

    private void OnOverridePosition(JsonNode data) => world.Party.Player?.CarryTo(ToArena(data), TimelineId.Rewind);

    // Each crossing of the wall is one death, as xivsim's browser client reports it.
    private void ReportWallDeath()
    {
        if (world.Party.Player is not { } me || client?.PlayerId is not { } id) return;
        var outside = me.Position.Length() > Geometry.ArenaRadius;
        if (outside && !outsideWall)
        {
            client.Send("wallDeath", new JsonObject { ["i"] = id }, reliable: true);
            Plugin.ToastGui.ShowError("xivsim: you walked into the wall");
        }
        outsideWall = outside;
    }

    // The frozen sim kept each status's time; sending them again stops the game's own countdown,
    // which ran on through the pause, from showing them gone.
    private void Resume()
    {
        Plugin.Xivsim.FreezeSim(false);
        foreach (var member in seats.Values.Select(world.Party.Get).Append(world.Party.Player))
        {
            if (member is null) continue;
            foreach (var (status, _, remaining) in member.ActiveStatusSnapshot.Where(s => Statuses.ContainsValue(s.StatusId)).ToList())
            {
                member.RemoveStatus(status);
                member.AddStatus(status, remaining);
            }
        }
    }

    private void Clear()
    {
        Plugin.Xivsim.FreezeSim(false);
        foreach (var id in tethers.Keys.ToList()) RemoveTether(id);
        foreach (var (_, visual) in puddles.Values) visual?.Despawn();
        puddles.Clear();
        foreach (var head in heads.Values) head.Despawn();
        heads.Clear();
        foreach (var id in enemies.Keys.ToList()) Remove(id);
        world.Map.SetWeather(WeatherId.Oracle, 0f);
        world.Map.AddEffect(MapEffect.ThawFloor, MapEffect.OracleStage);
        foreach (var member in seats.Values.Select(world.Party.Get).Append(world.Party.Player))
        foreach (var status in Statuses.Values)
            member?.RemoveStatus(status);
    }
}
