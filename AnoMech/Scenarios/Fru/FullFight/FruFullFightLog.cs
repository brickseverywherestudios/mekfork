using static AnoMech.Scenarios.Fru.FruConstants;

namespace AnoMech.Scenarios.Fru.FullFight;

// What retail plays around the simulated mechanics, at a real clear's times from the pull (see
// FruFullFightScenario): the arena's map effects, weather, battle talk and music. The mechanics'
// own map effects and weather are theirs and not repeated here.
internal static class FruFullFightLog
{
    public static readonly (float At, byte Slot, uint Flags)[] Arena =
    [
        (148.62f, MapEffect.P2Platform, 0x00020001),
        (353.74f, 24, 0x00020001),
        (402.6f, 24, 0x00080004),
        (402.6f, 25, 0x00020001),
        (408.61f, 25, 0x00080004),
        (430.07f, MapEffect.P2Platform, 0x00080004),
        (430.07f, MapEffect.OracleFloor, 0x00020001),
        (430.07f, MapEffect.OracleStage, 0x00020001),
        (499.68f, 26, MapEffect.HourglassHide),
        (499.68f, 27, MapEffect.HourglassHide),
        (499.68f, 28, MapEffect.HourglassHide),
        (499.68f, 29, MapEffect.HourglassHide),
        (499.68f, 30, MapEffect.HourglassHide),
        (499.68f, 31, MapEffect.HourglassHide),
        (499.68f, 32, MapEffect.HourglassHide),
        (499.68f, 33, MapEffect.HourglassHide),
        (499.68f, MapEffect.OracleStage, MapEffect.ThawFloor),
        (608.17f, MapEffect.FragmentOfFate, 0x00020001),
        (775.14f, MapEffect.FragmentOfFate, 0x00080004),
        (795.21f, MapEffect.OracleStage, 0x00080004),
        (795.21f, MapEffect.PandoraArena, 0x00020001),
        (795.21f, MapEffect.OracleFloor, 0x00040004),
        (953.68f, MapEffect.PandoraArena, 0x00100008),
        (958.77f, MapEffect.PandoraArena, 0x00200001),
    ];

    // UNVERIFIED: the log carries no weather; these follow the arena's changes.
    public static readonly (float At, byte Weather)[] Weather =
    [
        (148.61f, WeatherId.Usurper),
        (430.07f, WeatherId.Oracle),
        (499.68f, WeatherId.Oracle),
        (795.21f, WeatherId.Pandora),
    ];

    public static readonly (float At, uint Line, uint NameId)[] BattleTalk =
    [
        (0.34f, 0x02, BNpcNameId.Fatebreaker),
        (31.03f, 0x01, BNpcNameId.Fatebreaker),
        (152.71f, 0x03, UsurperBattleTalk),
        (207.55f, 0x04, UsurperBattleTalk),
        (326.03f, 0x10, UsurperBattleTalk),
        (333.56f, 0x11, RyneBattleTalk),
        (340.47f, 0x12, RyneBattleTalk),
        (345.19f, 0x13, GaiaBattleTalk),
        (349.2f, 0x14, GaiaBattleTalk),
        (353.92f, 0x15, GaiaBattleTalk),
        (361.27f, 0x16, GaiaBattleTalk),
        (405.76f, 0x17, GaiaBattleTalk),
        (411.77f, 0x18, UsurperBattleTalk),
        (418.8f, 0x19, GaiaBattleTalk),
        (426.82f, 0x1A, BNpcNameId.Oracle),
        (433.86f, 0x1B, BNpcNameId.Oracle),
        (438.36f, 0x0C, BNpcNameId.Oracle),
        (443.4f, 0x0D, BNpcNameId.Oracle),
        (533.55f, 0x0B, BNpcNameId.Oracle),
        (593.87f, 0x1C, UsurperBattleTalk),
        (601.99f, 0x1D, UsurperBattleTalk),
        (611.2f, 0x05, UsurperBattleTalk),
        (625.88f, 0x06, UsurperBattleTalk),
        (633.9f, 0x07, BNpcNameId.Gaia),
        (638.94f, 0x08, BNpcNameId.Ryne),
        (644.92f, 0x09, BNpcNameId.Gaia),
        (662.69f, 0x35, BNpcNameId.UsurperAndOracle),
        (682.38f, 0x0E, BNpcNameId.Oracle),
        (687.41f, 0x0F, BNpcNameId.Oracle),
        (768.01f, 0x36, UsurperBattleTalk),
        (840.48f, 0x24, BNpcNameId.Pandora),
        (881.87f, 0x23, BNpcNameId.Pandora),
        (887.88f, 0x27, RyneBattleTalk),
        (892.91f, 0x28, GaiaBattleTalk),
        (930.05f, 0x29, GaiaBattleTalk),
        (935.1f, 0x2A, RyneBattleTalk),
        (940.63f, 0x22, BNpcNameId.Pandora),
        (947.66f, 0x26, BNpcNameId.Pandora),
        (973.24f, 0x2B, RyneBattleTalk),
        (978.28f, 0x2C, GaiaBattleTalk),
        (985.32f, 0x25, BNpcNameId.Pandora),
        (1073.31f, 0x2D, GaiaBattleTalk),
        (1078.35f, 0x2E, RyneBattleTalk),
        (1083.33f, 0x2F, BNpcNameId.Pandora),
        (1089.79f, 0x30, BNpcNameId.Pandora),
        (1095.31f, 0x31, GaiaBattleTalk),
        (1100.35f, 0x32, RyneBattleTalk),
    ];

    public static readonly (float At, ushort Bgm)[] Music =
    [
        (0f, BgmId.Fatebreaker),
        (148.62f, BgmId.Usurper),
        (363.37f, BgmId.Intermission),
        (402.6f, BgmId.Oracle),
        (600.47f, BgmId.OracleAndUsurper),
        (827.72f, BgmId.Pandora),
    ];
}
