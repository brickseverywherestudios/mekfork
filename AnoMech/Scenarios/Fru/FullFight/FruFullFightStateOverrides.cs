using System.Collections.Generic;

namespace AnoMech.Scenarios.Fru.FullFight;

public enum FruFullFightStart
{
    P1,
    P2,
    Intermission,
    P3,
    P4,
    P5,
}

public sealed class FruFullFightStateOverrides
{
    public const float DefaultP1KillAt = 148.61f;
    public const float DefaultP4KillAt = 765.6f;
    // Crystallize Time's last Akh Morn and Morn Afah land by then whatever P1's kill time.
    public const float P4KillAfterP2Start = 611.4f;

    public FruFullFightStart Start { get; set; } = FruFullFightStart.P1;

    // Fight times, in seconds from the pull: everything from P2 to P4 follows P1's kill at fixed
    // times, and P5 follows P4's.
    public float P1KillAt { get; set; } = DefaultP1KillAt;
    public float P4KillAt { get; set; } = DefaultP4KillAt;

    // By mechanic name; a mechanic left out follows the selected strat's region.
    public Dictionary<string, int> Strats { get; } = new();

    public float EarliestP4KillAt => P1KillAt + P4KillAfterP2Start;
}
