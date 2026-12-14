using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AnoMech.Core.Game;
using AnoMech.Core.Game.Party;
using AnoMech.Core.Scenarios;

namespace AnoMech.Scenarios.Fru.P4CrystallizeTime;

// Red players carry Wyrmclaw (cleansed by catching a dragon head), blue ones Wyrmfang (cleansed in
// a head's puddle).
public enum CrystallizeDebuff { RedAero, RedIce, BlueEruption, BlueIce, BlueDarkness, BlueWater }

public enum CrystallizeCorner { NW, NE, SE, SW }

// The debuffs, which hourglass pair is slowed, the corner the Tidal Light waves leave safe last,
// three Quietus carriers and the Spirit Taker target.
public sealed class FruP4CrystallizeTimeState
{
    public const float DebuffsAt = 11.8f;
    public const float DragonsSpawnAt = 15.3f;
    public const float DragonsMoveAt = 20.2f;
    public const float RedIceCleanseBy = 28.8f;
    public const float CleanseBy = 51.8f;
    public const float ReturnSavedAt = 44.8f;
    public const float StunAt = 51.8f;
    public const float StunEndsAt = 60.8f;
    public const float DragonInitialContactRadius = 2f;
    public const float DragonContactRadius = 1f;
    public const float DragonHitCooldown = 2f;
    public static readonly Vector3 FragmentPosition = new(0, 0, -16);

    private readonly Dictionary<PartyRole, CrystallizeDebuff> debuffs = new();
    private readonly Dictionary<PartyRole, Vector3> dragonPuddles = new();
    private readonly HashSet<PartyRole> wyrmclaw = [];
    private readonly HashSet<PartyRole> wyrmfang = [];

    public bool SlowNorthwest { get; }
    public CrystallizeCorner Corner { get; }
    public IReadOnlyList<PartyRole> Quietus { get; }
    public PartyRole SpiritTakerTarget { get; }

    public FruP4CrystallizeTimeState(Rng rng, PartyRole playerRole, FruP4CrystallizeTimeStateOverrides overrides)
    {
        var deck = rng.Shuffle(CrystallizeDebuff.RedAero, CrystallizeDebuff.RedAero, CrystallizeDebuff.RedIce, CrystallizeDebuff.RedIce,
            CrystallizeDebuff.BlueEruption, CrystallizeDebuff.BlueIce, CrystallizeDebuff.BlueDarkness, CrystallizeDebuff.BlueWater).ToArray();
        if (!PerRole.SeatsActive && overrides.PlayerDebuffs is { } wanted)
        {
            var choices = Enumerable.Range(0, 8).Where(i => wanted.Contains(deck[i])).ToArray();
            var chosen = choices[rng.Next(choices.Length)];
            (deck[(int)playerRole], deck[chosen]) = (deck[chosen], deck[(int)playerRole]);
        }
        PinSeatDebuffs(deck, overrides.SeatDebuffs.Resolve(playerRole));
        foreach (var role in Enum.GetValues<PartyRole>()) debuffs[role] = overrides.Debuffs?[role] ?? deck[(int)role];
        SlowNorthwest = rng.NextBool();
        Corner = (CrystallizeCorner)rng.Next(4);
        if (overrides.SlowNorthwest is { } slowNorthwest) SlowNorthwest = slowNorthwest;
        if (overrides.Corner is { } corner) Corner = corner;
        Quietus = overrides.Quietus ?? rng.Shuffle(Enum.GetValues<PartyRole>()).Take(3).ToList();
        SpiritTakerTarget = overrides.SpiritTakerTarget ?? rng.NextRole();
    }

    // A peer's copy of the host's rolls; null if the message doesn't describe a possible run.
    public static FruP4CrystallizeTimeState? FromNetworkReplay(IReadOnlyDictionary<PartyRole, CrystallizeDebuff> debuffs, bool slowNorthwest,
        CrystallizeCorner corner, IReadOnlyList<PartyRole> quietus, PartyRole spiritTakerTarget)
    {
        if (debuffs.Count != 8 || !Enum.GetValues<PartyRole>().All(debuffs.ContainsKey)) return null;
        if (Enum.GetValues<CrystallizeDebuff>().Any(d => debuffs.Values.Count(v => v == d) != (IsRed(d) ? 2 : 1))) return null;
        if (!Enum.IsDefined(corner) || !Enum.IsDefined(spiritTakerTarget)) return null;
        if (quietus.Count != 3 || quietus.Distinct().Count() != 3 || !quietus.All(r => Enum.IsDefined(r))) return null;
        return new FruP4CrystallizeTimeState(Rng.Detached, PartyRole.MainTank, new FruP4CrystallizeTimeStateOverrides
        {
            Debuffs = debuffs.ToDictionary(),
            SlowNorthwest = slowNorthwest,
            Corner = corner,
            Quietus = quietus.ToList(),
            SpiritTakerTarget = spiritTakerTarget,
        });
    }

    // Moves each assigned debuff onto its seat, taking it from a seat nobody pinned.
    private static void PinSeatDebuffs(CrystallizeDebuff[] deck, IReadOnlyList<(PartyRole Role, CrystallizeDebuff Debuff)> assigned)
    {
        var pinned = new HashSet<int>();
        foreach (var (role, debuff) in assigned)
        {
            var from = Enumerable.Range(0, 8).Where(i => !pinned.Contains(i) && deck[i] == debuff).DefaultIfEmpty(-1).First();
            if (from < 0)
            {
                AnoMech.Core.DiagnosticLog.Warn($"[CrystallizeTime] {role} asked for {debuff}, but every one is already assigned -- left to the roll.");
                continue;
            }
            (deck[(int)role], deck[from]) = (deck[from], deck[(int)role]);
            pinned.Add((int)role);
        }
    }

    public CrystallizeDebuff Debuff(PartyRole role) => debuffs[role];
    public IEnumerable<PartyRole> Holders(CrystallizeDebuff debuff) => debuffs.Where(d => d.Value == debuff).Select(d => d.Key);
    public static bool IsRed(CrystallizeDebuff debuff) => debuff is CrystallizeDebuff.RedAero or CrystallizeDebuff.RedIce;

    public bool East => Corner is CrystallizeCorner.NE or CrystallizeCorner.SE;
    public bool North => Corner is CrystallizeCorner.NW or CrystallizeCorner.NE;

    // The six hourglasses: N, NE, SE, S, SW, NW at radius 11.
    public static Vector3 Hourglass(int index)
    {
        var angle = index * MathF.PI / 3f;
        return new(11f * MathF.Sin(angle), 0, -11f * MathF.Cos(angle));
    }

    // The quickened pair goes off first, the slowed one last.
    public int[] HourglassPair(int wave) => wave == 0 ? [0, 3] : (wave == 2) == SlowNorthwest ? [5, 2] : [1, 4];

    // The first Tidal Light set crosses east-west, the second north-south, each towards the corner.
    public Vector3 WaveOrigin(bool second, int step)
        => second ? new(0, 0, (North ? -1 : 1) * (20 - 10 * step)) : new((East ? 1 : -1) * (20 - 10 * step), 0, 0);

    public Vector3 WaveDirection(bool second) => second ? new(0, 0, North ? 1 : -1) : new(East ? -1 : 1, 0, 0);

    // Each head flies half a circle from the north to the south, one either side.
    public static Vector3 DragonPosition(int side, float time)
    {
        var angle = MathF.Min(MathF.PI, MathF.Max(0, time - DragonsMoveAt) * DragonAngularSpeed + DragonStartAngle);
        return new((side == 0 ? -1 : 1) * 12.6f * MathF.Sin(angle), 0, -12.6f * MathF.Cos(angle));
    }

    private const float DragonStartAngle = 0.1526f;
    private const float DragonAngularSpeed = 0.237f;
    public const float DragonSpeed = 12.6f * DragonAngularSpeed;
    public const float DragonsReachSouthAt = DragonsMoveAt + (3.1415927f - DragonStartAngle) / DragonAngularSpeed;

    // Live: where each head dropped the puddle of the player it caught, as the scenario spawns them.
    public IReadOnlyDictionary<PartyRole, Vector3> DragonPuddles => dragonPuddles;
    // Live: who still carries Wyrmclaw and Wyrmfang. Kept here rather than read off the statuses,
    // which a peer's own character doesn't carry in the sim.
    public IReadOnlyCollection<PartyRole> WyrmclawHolders => wyrmclaw;
    public IReadOnlyCollection<PartyRole> WyrmfangHolders => wyrmfang;
    public bool HoldsWyrmclaw(PartyRole role) => wyrmclaw.Contains(role);
    public bool HoldsWyrmfang(PartyRole role) => wyrmfang.Contains(role);

    // Bumped on every change to the live puddles and holders, so the multiplayer host can tell when
    // to resend them.
    public int LiveVersion { get; private set; }

    internal void AddDragonPuddle(PartyRole catcher, Vector3 position)
    {
        dragonPuddles[catcher] = position;
        LiveVersion++;
    }

    internal void RemoveDragonPuddle(PartyRole catcher)
    {
        if (dragonPuddles.Remove(catcher)) LiveVersion++;
    }

    internal void SetCleanseDebuffHeld(PartyRole role, bool held)
    {
        var changed = held
            ? (IsRed(Debuff(role)) ? wyrmclaw : wyrmfang).Add(role)
            : wyrmclaw.Remove(role) | wyrmfang.Remove(role);
        if (changed) LiveVersion++;
    }

    // A peer's copy of the host's live puddles and holders.
    internal void ReplaceLive(int version, IReadOnlyDictionary<PartyRole, Vector3> puddles, IEnumerable<PartyRole> clawHolders,
        IEnumerable<PartyRole> fangHolders)
    {
        dragonPuddles.Clear();
        foreach (var (catcher, position) in puddles) dragonPuddles[catcher] = position;
        wyrmclaw.Clear();
        wyrmclaw.UnionWith(clawHolders);
        wyrmfang.Clear();
        wyrmfang.UnionWith(fangHolders);
        LiveVersion = version;
    }
}
