using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using AnoMech.Core.UserActions;

namespace AnoMech.Xivsim;

// A room's address, from the link its players share: https://www.xivsim.com/fru/#<url>...<port>...<password>.
internal readonly record struct XivsimRoomLink(string ServerUrl, string Port, string Password)
{
    public static bool TryParse(string link, out XivsimRoomLink room)
    {
        room = default;
        var hash = link.Trim().IndexOf('#');
        if (hash < 0) return false;
        var parts = link.Trim()[(hash + 1)..].Split("...");
        if (parts.Length != 3 || parts[0].Length == 0 || !int.TryParse(parts[1], out _) || parts[2].Length == 0) return false;
        if (!Uri.TryCreate(parts[0], UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return false;
        room = new XivsimRoomLink(parts[0], parts[1], parts[2]);
        return true;
    }
}

internal enum XivsimPlayerState
{
    Idle = 0,
    Walk = 1,
    Jump = 2,
    Dead = 3,
    Knockback = 4,
    Trapped = 5,
}

// A player's state as the raw pipe message carries it, about every 21ms each way:
// 0|id|x|z|dirX|dirZ|state|velX|velZ, every value but id and state scaled by FloatPrecision. Velocity
// is per millisecond.
internal readonly record struct XivsimPlayerUpdate(int PlayerId, Vector2 Position, Vector2 Facing, XivsimPlayerState State, Vector2 VelocityPerMs)
{
    public const int FloatPrecision = 10_000;
    private const string PlayerUpdateAction = "0";

    public string Encode() => string.Join('|',
        PlayerUpdateAction, PlayerId.ToString(CultureInfo.InvariantCulture),
        Scale(Position.X), Scale(Position.Y), Scale(Facing.X), Scale(Facing.Y),
        ((int)State).ToString(CultureInfo.InvariantCulture), Scale(VelocityPerMs.X), Scale(VelocityPerMs.Y));

    public static bool TryDecode(string raw, out XivsimPlayerUpdate update)
    {
        update = default;
        var parts = raw.Split('|');
        if (parts.Length < 9 || parts[0] != PlayerUpdateAction) return false;
        var values = new int[9];
        for (var i = 1; i < 9; i++)
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i])) return false;
        update = new XivsimPlayerUpdate(values[1], new Vector2(values[2], values[3]) / FloatPrecision, new Vector2(values[4], values[5]) / FloatPrecision,
            (XivsimPlayerState)values[6], new Vector2(values[7], values[8]) / FloatPrecision);
        return true;
    }

    private static string Scale(float value) => ((int)MathF.Round(value * FloatPrecision)).ToString(CultureInfo.InvariantCulture);
}

// xivsim's arena against the game's: one xivsim unit is YalmsPerUnit yalms (its maps are the game's
// models at quarter scale), both centred on the arena's centre.
internal static class XivsimSpace
{
    public const float YalmsPerUnit = 4f;
    // xivsim's +z is the game's north (its Crystallize Time puts the dragon heads and the crystal
    // there) and its +x the game's west.
    public const float XSign = -1f;
    public const float ZSign = -1f;

    public static Vector2 ToXivsim(Vector3 arenaLocal) => new(arenaLocal.X / YalmsPerUnit * XSign, arenaLocal.Z / YalmsPerUnit * ZSign);
    public static Vector3 ToArena(Vector2 xivsim) => new(xivsim.X * YalmsPerUnit * XSign, 0f, xivsim.Y * YalmsPerUnit * ZSign);

    // The game's rotation: 0 faces south (+z), π/2 east (+x).
    public static Vector2 Facing(float rotation) => new(MathF.Sin(rotation) * XSign, MathF.Cos(rotation) * ZSign);
}

internal static class XivsimJobs
{
    // xivsim models only these; a job it lacks plays as one of the same role.
    private static readonly Dictionary<string, string> Substitutes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sge"] = "sch", ["dnc"] = "brd", ["rpr"] = "drg", ["vpr"] = "nin", ["pct"] = "smn",
    };

    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "ast", "blm", "brd", "drg", "drk", "gnb", "mch", "mnk", "nin", "pld", "rdm", "sam", "sch", "smn", "war", "whm",
    };

    private static readonly Dictionary<string, JobId> Ids = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ast"] = JobId.Astrologian, ["blm"] = JobId.BlackMage, ["brd"] = JobId.Bard, ["drg"] = JobId.Dragoon,
        ["drk"] = JobId.DarkKnight, ["gnb"] = JobId.Gunbreaker, ["mch"] = JobId.Machinist, ["mnk"] = JobId.Monk,
        ["nin"] = JobId.Ninja, ["pld"] = JobId.Paladin, ["rdm"] = JobId.RedMage, ["sam"] = JobId.Samurai,
        ["sch"] = JobId.Scholar, ["smn"] = JobId.Summoner, ["war"] = JobId.Warrior, ["whm"] = JobId.WhiteMage,
    };

    public static JobId Id(string xivsimJob) => Ids.GetValueOrDefault(xivsimJob, JobId.Warrior);

    public static string FromAbbreviation(string abbreviation)
    {
        var job = abbreviation.ToLowerInvariant();
        if (Known.Contains(job)) return job;
        return Substitutes.TryGetValue(job, out var substitute) ? substitute : "war";
    }
}

internal static class XivsimBuffs
{
    // The client's own table; ids 89-104 are unused.
    private static readonly string[] Low =
    [
        "Sprint", "Surecast", "Neurolink", "Searing Wind", "Shared Sentence", "Aggravated Assault", "Restraining Order", "Thornpricked",
        "Magic Vulnerability Up", "First Jump", "Second Jump", "Third Jump", "Jump On You", "Jump Front", "Jump Back", "Fire Resistance Down",
        "Physical Vulnerability Up", "Thunderstruck", "Doom", "Spreading Flames", "Entangled Flames", "Ice Resistance Down", "Prey",
        "Marked Pyretic", "Marked Deep Freeze", "Pyretic", "Deep Freeze", "Wind 1", "Wind 2", "Wind 3", "Wind 4", "Share 1", "Share 2",
        "Share 3", "Share 4", "DNA Solo", "DNA Duo", "DNA Trio", "Reverse", "HC Alpha", "HC Beta", "HC Gamma", "HC Perfection Alpha",
        "HC Perfection Beta", "HC Perfection Gamma", "Inconceivable", "HC Ifrit", "HC Ixion", "HC Fish", "HC Bird", "HC Snake", "HC Tree",
        "HC Phoenix", "Phoenix Buff", "Bind", "Gorgon Poison", "Gorgon Share", "Cursed Voice", "Cursed Shriek", "Looper", "Moderate Glitch",
        "Remote Glitch", "Near World", "Distant World", "Monitor", "HW Share", "HW Share Immune", "HW Share Preview", "HW Defamation",
        "HW Defamation Immune", "HW Defamation Preview", "HW Pink Rot", "HW Pink Rot Immune", "HW Pink Rot Preview", "HW Blue Rot",
        "HW Blue Rot Immune", "HW Blue Rot Preview", "HW Green", "HW Green Preview", "HW Blue", "HW Blue Preview", "Dynamis 1",
        "Dynamis 2", "Dynamis 3", "HW Blue DNA", "HW Pink DNA", "Vulnerability Up", "Alpha Target", "Beta Target",
    ];

    private static readonly string[] Fru =
    [
        "Dark Eruption", "Rewind", "Ice Donut", "Water Share", "Light Share", "Gaze", "UR Spread", "Return", "Stun", "Dark Aero III",
        "Wyrmclaw", "Wyrmfang", "Light Rampant Pre-Tether", "Lightsteeped 1", "Lightsteeped 2", "Lightsteeped 3", "Lightsteeped 4",
        "Lightsteeped 5", "Light Rampant Tether", "Weight of Light",
    ];

    private const int FruFirstId = 105;

    public static string Name(int id) => id switch
    {
        >= 0 when id < Low.Length => Low[id],
        >= FruFirstId when id - FruFirstId < Fru.Length => Fru[id - FruFirstId],
        _ => $"Buff {id}",
    };
}
