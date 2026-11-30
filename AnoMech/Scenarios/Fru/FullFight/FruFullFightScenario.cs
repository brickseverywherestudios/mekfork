using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AnoMech.Core.Game;
using AnoMech.Core.Game.Ai;
using AnoMech.Core.Game.Party;
using AnoMech.Core.SimObjects;
using AnoMech.Scenarios.Fru.P2DiamondDust;
using AnoMech.Scenarios.Fru.P2LightRampant;
using AnoMech.Scenarios.Fru.P3Apocalypse;
using AnoMech.Scenarios.Fru.P3UltimateRelativity;
using AnoMech.Scenarios.Fru.P4CrystallizeTime;
using AnoMech.Scenarios.Fru.P4DarklitDragonsong;
using AnoMech.Scenarios.Fru.P5FulgentBlade;
using AnoMech.Scenarios.Fru.P5ParadiseRegained;
using static AnoMech.Scenarios.Fru.FruConstants;
using Actions = AnoMech.Scenarios.Fru.FruActions;

namespace AnoMech.Scenarios.Fru.FullFight;

// The whole fight at a real clear's times, from the pull or from any phase's start. Each simulated
// mechanic is its own scenario, started at its time on the bosses already standing; the rest (the
// casts between mechanics, the bosses coming and going, the arena, the battle talk) is played from
// here. Times below are that clear's, from the pull: P1 died at 148.61s and P4 at 765.6s. P2 to P4
// move with P1's kill (P2), P5 with P4's (P5).
public sealed class FruFullFightScenario : IScenario
{
    private const float LogP2StartAt = 148.61f;
    private const float LogP4KillAt = 765.6f;
    private const float LogIntermissionStartAt = 324.52f;
    private const float LogP3StartAt = 428f;
    private const float LogP4StartAt = 591.5f;
    private const uint NoActor = 0xE0000000;

    private static readonly uint[] Bosses =
    [
        BNpcBaseId.UsurperP2, BNpcBaseId.OracleP3, BNpcBaseId.UsurperP4, BNpcBaseId.OracleP4, BNpcBaseId.FragmentOfFate,
        BNpcBaseId.GreatWyrm, BNpcBaseId.VisionOfGaia, BNpcBaseId.VisionOfRyne, BNpcBaseId.Pandora,
    ];

    private readonly FruP2DiamondDustScenario diamondDust = new();
    private readonly FruP2LightRampantScenario lightRampant = new();
    private readonly FruP3UltimateRelativityScenario ultimateRelativity = new();
    private readonly FruP3ApocalypseScenario apocalypse = new();
    private readonly FruP4DarklitDragonsongScenario darklitDragonsong = new();
    private readonly FruP4CrystallizeTimeScenario crystallizeTime = new();
    private readonly FruP5FulgentBladeScenario fulgentBlade = new();
    private readonly FruP5ParadiseRegainedScenario paradiseRegained = new();
    private readonly FruFullFightSettingsWindow settingsWindow;

    private SimWorld world = null!;
    private string? region;
    private IScenario? mechanic;
    private float mechanicStartedAt;
    private float elapsed;

    public FruFullFightScenario() => settingsWindow = new FruFullFightSettingsWindow(Mechanics);

    public string Name => "P1 to P5";
    public IPhase Phase => FruZone.FullFight;
    public IPhase StagePhase => StageAt(LogStartAt(settingsWindow.Overrides.Start));

    public IReadOnlyList<IScenarioAi> AiStrats => [new FruFullFightAi("NA"), new FruFullFightAi("JP")];

    public void DrawSettings() => settingsWindow.Draw();
    public object SettingsOverrides => settingsWindow.Overrides;
    public bool HasPerPlayerSettings => Mechanics.Any(m => m.HasPerPlayerSettings);
    public void DrawPerPlayerSettings() => settingsWindow.DrawPerPlayer();
    public IReadOnlyList<string> SettingsConflicts => Mechanics.SelectMany(m => m.SettingsConflicts).ToList();

    private IReadOnlyList<IScenario> Mechanics =>
        [diamondDust, lightRampant, ultimateRelativity, apocalypse, darklitDragonsong, crystallizeTime, fulgentBlade, paradiseRegained];

    public void Run(SimWorld worldParam, int? selectedAi)
    {
        world = worldParam;
        region = selectedAi is { } i && i < AiStrats.Count ? AiStrats[i].Group : null;
        mechanic = null;
        mechanicStartedAt = 0f;
        elapsed = 0f;
        world.Map.BattleTalkMuted = true;

        var o = settingsWindow.Overrides;
        var p1Kill = o.P1KillAt;
        var p4Kill = MathF.Max(o.P4KillAt, o.EarliestP4KillAt);
        var steps = new List<(float At, Action Do)>();
        void P1(float logAt, Action step)
        {
            if (logAt < p1Kill) steps.Add((logAt, step));
        }
        void P2(float logAt, Action step) => steps.Add((p1Kill + logAt - LogP2StartAt, step));
        void P5(float logAt, Action step) => steps.Add((p4Kill + logAt - LogP4KillAt, step));
        float Fight(float logAt) => logAt < LogP2StartAt ? logAt : logAt < LogP4KillAt - 5f ? p1Kill + logAt - LogP2StartAt : p4Kill + logAt - LogP4KillAt;

        P1(0f, SpawnFatebreaker);
        P1(1.28f, () => Fatebreaker()?.MoveTo(Vector3.Zero, speed: 6f, finalRotation: MathF.PI));
        P1(7.46f, () => Fatebreaker()?.Cast(ActionId.CyclonicBreak, animationLock: 2.1f));
        P1(19.51f, () => Fatebreaker()?.Cast(Actions.PowderMarkTrail, MainTank()));
        P1(31.12f, () => Fatebreaker()?.Cast(ActionId.UtopianSky, animationLock: 2.1f));
        P1(35.09f, () => Fatebreaker()?.SetTargetable(false));
        P1(80.25f, ReturnFatebreaker);
        P1(81.5f, () => Fatebreaker()?.Cast(Actions.BurnishedGlory));
        P1(93.02f, () => Fatebreaker()?.Cast(ActionId.FallOfFaith, animationLock: 2.1f));
        P1(116.92f, () => Fatebreaker()?.Cast(Actions.BurnishedGlory));
        P1(125.41f, () => Fatebreaker()?.Cast(Actions.PowderMarkTrail, MainTank()));
        P1(135.44f, () => Fatebreaker()?.Cast(ActionId.BurntStrike, animationLock: 2.1f));
        steps.Add((p1Kill, () => Fatebreaker()?.Defeat(corpseFadeDelay: 3f)));

        P2(148.61f, SpawnUsurperP2);
        P2(152.71f, () => Show(UsurperP2(), ActionTimelineId.WarpEnd));
        P2(158.98f, () => CastAtMainTank(UsurperP2(), Actions.QuadrupleSlap));
        P2(165.61f, () => CastAtMainTank(UsurperP2(), Actions.QuadrupleSlapSecond));
        P2(172.61f, () => StartMechanic(diamondDust));
        P2(226.92f, () => UsurperP2()?.ActorControl.HeadMarker(LockonId.HallowedRay));
        P2(227.01f, () => UsurperP2()?.Cast(ActionId.HallowedRay, animationLock: 2.1f));
        P2(232.53f, () => UsurperP2()?.Cast(Actions.HallowedRayHit));
        P2(238.66f, () => UsurperP2()?.Cast(ActionId.MirrorMirror, animationLock: 2.1f));
        P2(249.78f, () => UsurperP2()?.Cast(ActionId.ScytheKick, animationLock: 2.1f));
        P2(266.95f, () => UsurperP2()?.Cast(ActionId.BanishSpreadCast, animationLock: 3.1f));
        P2(273.38f, () => StartMechanic(lightRampant));

        P2(LogIntermissionStartAt, ClearLeftovers);
        P2(LogIntermissionStartAt, EnsureUsurperP2Standing);
        P2(327.63f, () => UsurperP2()?.Cast(Actions.AbsoluteZero));
        P2(337.61f, () => UsurperP2()?.SetTargetable(false));
        P2(359.28f, SpawnCrystalsAndIceVeil);
        P2(364.39f, () => Boss(BNpcBaseId.IceVeil)?.Cast(ActionId.EndlessIceAge, animationLock: 2.1f));
        P2(389.4f, () => DefeatAll(BNpcBaseId.CrystalOfLight));
        P2(402.69f, () => UsurperP2()?.PlayActionTimeline(TimelineId.UsurperIntermissionEnd));
        P2(403.43f, () => DefeatAll(BNpcBaseId.CrystalOfDarkness));
        P2(412.06f, () => DefeatAll(BNpcBaseId.IceVeil));
        P2(413.55f, SpawnOracleP3);
        P2(427.89f, () => UsurperP2()?.PlayActionTimeline(TimelineId.UsurperHide));

        P2(LogP3StartAt, SpawnOracleP3);
        P2(429.84f, () => UsurperP2()?.Despawn());
        P2(430.12f, () => Boss(BNpcBaseId.OracleP3)?.SetTargetable(true));
        P2(430.2f, () => Boss(BNpcBaseId.OracleP3)?.Cast(ActionId.HellsJudgment, animationLock: 2.1f));
        P2(437.45f, () => StartMechanic(ultimateRelativity));
        P2(499.33f, ClearLeftovers);
        P2(499.77f, () => Boss(BNpcBaseId.OracleP3)?.Cast(Actions.ShockwavePulsar));
        P2(507.74f, () => FaceMainTank(Boss(BNpcBaseId.OracleP3)));
        P2(507.92f, () => CastAtMainTank(Boss(BNpcBaseId.OracleP3), Actions.BlackHalo));
        P2(518.34f, () => StartMechanic(apocalypse));
        P2(563.17f, ClearLeftovers);
        P2(577.96f, () => Boss(BNpcBaseId.OracleP3)?.Cast(Actions.MemorysEnd));

        P2(591.51f, () => Boss(BNpcBaseId.OracleP3)?.SetTargetable(false));
        P2(591.6f, () => Boss(BNpcBaseId.OracleP3)?.PlayActionTimeline(TimelineId.OracleP3EndFirst));
        P2(591.68f, SpawnP4Bosses);
        P2(596.9f, () => Show(Boss(BNpcBaseId.UsurperP4), ActionTimelineId.WarpEnd));
        P2(598.02f, () => Boss(BNpcBaseId.OracleP3)?.PlayActionTimeline(TimelineId.OracleP3EndSecond));
        P2(599.62f, () => Boss(BNpcBaseId.OracleP3)?.PlayActionTimeline(TimelineId.OracleHide));
        P2(602.12f, () => Boss(BNpcBaseId.UsurperP4)?.Cast(ActionId.Materialization, animationLock: 2.1f));
        P2(603.67f, () => Boss(BNpcBaseId.OracleP3)?.Despawn());
        P2(608.48f, () => Boss(BNpcBaseId.UsurperP4)?.MoveTo(Vector3.Zero, speed: 3.8f, finalRotation: MathF.PI));
        P2(609.87f, () => StartMechanic(darklitDragonsong));
        P2(670.92f, () => Boss(BNpcBaseId.OracleP4)?.Cast(Actions.MornAfah));
        P2(681.46f, () => StartMechanic(crystallizeTime));
        P2(743.66f, ClearLeftovers);
        P2(753.32f, () => Boss(BNpcBaseId.OracleP4)?.Cast(Actions.MornAfah));

        P5(762.4f, () => HideP4Bosses());
        P5(765.16f, () => Boss(BNpcBaseId.FragmentOfFate)?.FadeOut());
        P5(LogP4KillAt, EnsureP4BossesForP5);
        P5(765.7f, () => Boss(BNpcBaseId.UsurperP4)?.SetPosition(new Placement(new Vector3(-5.5f, 0f, 0f), 0f)));
        P5(765.7f, () => Boss(BNpcBaseId.OracleP4)?.SetPosition(new Placement(new Vector3(5.5f, 0f, 0f), 0f)));
        P5(765.92f, () => Show(Boss(BNpcBaseId.UsurperP4), ActionTimelineId.WarpEnd, targetable: false));
        P5(765.92f, () => Show(Boss(BNpcBaseId.OracleP4), TimelineId.OracleShow, targetable: false));
        P5(772.87f, SpawnPandora);
        P5(774.78f, () => FadeOutAll(BNpcBaseId.VisionOfGaia, BNpcBaseId.VisionOfRyne));
        P5(837.38f, () => FadeOutAll(BNpcBaseId.UsurperP4, BNpcBaseId.OracleP4, BNpcBaseId.GreatWyrm));
        P5(839.46f, () => Boss(BNpcBaseId.Pandora)?.SetTargetable(true));
        P5(843.21f, () => StartMechanic(fulgentBlade));
        P5(880.66f, () => StartMechanic(paradiseRegained));
        P5(939.69f, () => Boss(BNpcBaseId.Pandora)?.Cast(ActionId.PandorasBox, animationLock: 2.1f));
        P5(956.38f, () => StartMechanic(fulgentBlade));
        P5(997.96f, () => StartMechanic(paradiseRegained));
        P5(1046.98f, () => StartMechanic(fulgentBlade));
        P5(1089.88f, () => Boss(BNpcBaseId.Pandora)?.Cast(ActionId.ParadiseLost, animationLock: 2.1f));
        // Retail kills her here. Faded out instead: a run ended on her death crashed the client.
        // UNVERIFIED that her death was the cause.
        P5(1106.1f, () => FadeOutAll(BNpcBaseId.Pandora));

        foreach (var (at, slot, flags) in FruFullFightLog.Arena)
            steps.Add((Fight(at), () => world.Map.AddEffect(flags, slot)));
        foreach (var (at, weather) in FruFullFightLog.Weather)
            steps.Add((Fight(at), () => world.Map.SetWeather(weather)));
        foreach (var (at, line, nameId) in FruFullFightLog.BattleTalk)
            steps.Add((Fight(at), () => world.Map.BattleTalk(line, nameId, Speaker(nameId))));

        var from = Fight(LogStartAt(o.Start));
        foreach (var (at, step) in steps.Where(s => s.At >= from).OrderBy(s => s.At))
            world.Events.Add(at - from, step);
        var music = FruFullFightLog.Music.Select(m => (At: Fight(m.At), m.Bgm)).ToList();
        var playing = music.Last(m => m.At <= from);
        world.Events.Add(0f, () => ScenarioSession.PlayMusic(world, playing.Bgm, from - playing.At));
        foreach (var (at, bgm) in music.Where(m => m.At > from))
            world.Events.Add(at - from, () => ScenarioSession.PlayMusic(world, bgm, 0f));
    }

    public void Tick(float delta, float elapsedParam)
    {
        elapsed = elapsedParam;
        mechanic?.Tick(delta, elapsed - mechanicStartedAt);
    }

    public void OnActionResolved(ActionResolved resolved) => mechanic?.OnActionResolved(resolved);
    public void OnStatusAdded(StatusAdded added) => mechanic?.OnStatusAdded(added);
    public void OnStatusLost(StatusLost lost) => mechanic?.OnStatusLost(lost);
    public void OnTetherEnded(TetherEnded ended) => mechanic?.OnTetherEnded(ended);

    private static float LogStartAt(FruFullFightStart start) => start switch
    {
        FruFullFightStart.P1 => 0f,
        FruFullFightStart.P2 => LogP2StartAt,
        FruFullFightStart.Intermission => LogIntermissionStartAt,
        FruFullFightStart.P3 => LogP3StartAt,
        FruFullFightStart.P4 => LogP4StartAt,
        _ => LogP4KillAt,
    };

    // The arena and weather as they stand at `logAt`, for a run that starts there.
    private static IPhase StageAt(float logAt)
    {
        var arena = new Dictionary<byte, ushort>();
        foreach (var (at, slot, flags) in FruFullFightLog.Arena.Where(e => e.At < logAt))
            arena[slot] = (ushort)(flags & 0xFFFF);
        var weather = FruFullFightLog.Weather.LastOrDefault(w => w.At <= logAt).Weather;
        return new Phase(FruZone.Instance, FruZone.FullFight.Name, weather == 0 ? null : weather, bgm: 0, arenaMapEffectOverrides: arena);
    }

    // Each mechanic reads the clock from its own start, and takes over the bosses standing.
    private void StartMechanic(IScenario next)
    {
        world.ClearActors(keep: e => Bosses.Contains(e.BNpcBaseId));
        world.Events.RestartClock();
        mechanic = next;
        mechanicStartedAt = elapsed;
        next.Run(world, StratOf(next));
    }

    private void ClearLeftovers() => world.ClearActors(keep: e => Bosses.Contains(e.BNpcBaseId) || e.BNpcBaseId == BNpcBaseId.Fatebreaker);

    private int? StratOf(IScenario next)
    {
        if (region is null) return null;
        if (settingsWindow.Overrides.Strats.TryGetValue(next.Name, out var forced) && forced < next.AiStrats.Count) return forced;
        var index = next.AiStrats.ToList().FindIndex(s => s.Group == region);
        return index < 0 ? 0 : index;
    }

    private uint Speaker(uint nameId)
    {
        uint[] bases = nameId switch
        {
            BNpcNameId.Fatebreaker => [BNpcBaseId.Fatebreaker],
            UsurperBattleTalk or RyneBattleTalk => [BNpcBaseId.UsurperP2, BNpcBaseId.UsurperP4],
            BNpcNameId.UsurperAndOracle => [BNpcBaseId.UsurperP4],
            BNpcNameId.Oracle => [BNpcBaseId.OracleP3, BNpcBaseId.OracleP4],
            BNpcNameId.Gaia => [BNpcBaseId.VisionOfGaia],
            BNpcNameId.Ryne => [BNpcBaseId.VisionOfRyne],
            BNpcNameId.Pandora => [BNpcBaseId.Pandora],
            _ => [],
        };
        return bases.Select(Boss).FirstOrDefault(b => b is not null)?.EntityId ?? NoActor;
    }

    private SimCharacter? MainTank() => world.Party.Get(PartyRole.MainTank);

    private SimEnemy? Boss(uint bnpcBaseId)
        => world.Children.OfType<SimEnemy>().LastOrDefault(e => e.BNpcBaseId == bnpcBaseId && e.IsActive && !e.Dead);

    private SimEnemy? Fatebreaker() => Boss(BNpcBaseId.Fatebreaker);
    private SimEnemy? UsurperP2() => Boss(BNpcBaseId.UsurperP2);

    private void CastAtMainTank(SimEnemy? boss, Core.EnemyActions.EnemyAction action)
    {
        FaceMainTank(boss);
        boss?.Cast(action, MainTank());
    }

    // UNVERIFIED: retail turns a buster's caster to its target with an unnamed action first.
    private void FaceMainTank(SimEnemy? boss)
    {
        if (boss is null || MainTank() is not { } tank) return;
        boss.SetTarget(tank, follow: false);
        boss.Face(tank);
    }

    private static void Show(SimEnemy? boss, ushort timeline, bool targetable = true)
    {
        if (boss is null) return;
        boss.PlayActionTimeline(timeline);
        boss.SetTargetable(targetable);
    }

    private void HideP4Bosses()
    {
        foreach (var (bnpcBaseId, timeline) in new[] { (BNpcBaseId.UsurperP4, TimelineId.UsurperHide), (BNpcBaseId.OracleP4, TimelineId.OracleHide) })
        {
            if (Boss(bnpcBaseId) is not { } boss) continue;
            boss.SetTargetable(false);
            boss.PlayActionTimeline(timeline);
        }
    }

    private void DefeatAll(uint bnpcBaseId)
    {
        foreach (var enemy in world.Children.OfType<SimEnemy>().Where(e => e.BNpcBaseId == bnpcBaseId && e.IsActive).ToList())
            enemy.Defeat(corpseFadeDelay: 1f);
    }

    private void FadeOutAll(params uint[] bnpcBaseIds)
    {
        foreach (var enemy in world.Children.OfType<SimEnemy>().Where(e => bnpcBaseIds.Contains(e.BNpcBaseId) && e.IsActive).ToList())
        {
            enemy.SetTargetable(false);
            enemy.FadeOut();
        }
    }

    private void SpawnFatebreaker()
    {
        var boss = world.SpawnEnemy(new EnemySpawnConfig(
            BNpcBaseId: BNpcBaseId.Fatebreaker,
            NameId: BNpcNameId.Fatebreaker,
            Level: Level,
            Targetable: true,
            Placement: new Placement(new Vector3(0f, 0f, -10f), 0f)));
        boss?.SetTarget(MainTank(), follow: false);
    }

    private void ReturnFatebreaker()
    {
        if (Fatebreaker() is not { } boss) return;
        boss.SetPosition(new Placement(Vector3.Zero, MathF.PI));
        Show(boss, ActionTimelineId.WarpEnd);
    }

    private void SpawnUsurperP2() => world.SpawnOrAdoptEnemy(UsurperP2Config(SpawnVisibility.HiddenUntilShown, targetable: false));

    private void EnsureUsurperP2Standing()
    {
        if (UsurperP2() is null) world.SpawnEnemy(UsurperP2Config(SpawnVisibility.Visible, targetable: true));
    }

    private static EnemySpawnConfig UsurperP2Config(SpawnVisibility visibility, bool targetable) => new(
        BNpcBaseId: BNpcBaseId.UsurperP2,
        NameId: BNpcNameId.Usurper,
        Level: Level,
        Targetable: targetable,
        Visibility: visibility,
        Placement: new Placement(Vector3.Zero, 0f),
        InitialModeAttributeFlags: 0xF0,
        LayoutId: LayoutId.UsurperP2);

    private void SpawnCrystalsAndIceVeil()
    {
        Vector3[] light = [new(-15f, 0f, 0f), new(0f, 0f, 15f), new(15f, 0f, 0f), new(0f, 0f, -15f)];
        Vector3[] dark = [new(5.66f, 0f, 5.66f), new(5.66f, 0f, -5.66f), new(-5.66f, 0f, 5.66f), new(-5.66f, 0f, -5.66f)];
        foreach (var at in light) SpawnAdd(BNpcBaseId.CrystalOfLight, BNpcNameId.CrystalOfLight, at);
        foreach (var at in dark) SpawnAdd(BNpcBaseId.CrystalOfDarkness, BNpcNameId.CrystalOfDarkness, at);
        SpawnAdd(BNpcBaseId.IceVeil, BNpcNameId.IceVeil, Vector3.Zero);
    }

    private void SpawnAdd(uint bnpcBaseId, uint nameId, Vector3 at)
        => world.SpawnEnemy(new EnemySpawnConfig(
            BNpcBaseId: bnpcBaseId,
            NameId: nameId,
            Level: Level,
            Targetable: true,
            Placement: new Placement(at, MathF.Atan2(-at.X, -at.Z))));

    private void SpawnOracleP3()
    {
        if (Boss(BNpcBaseId.OracleP3) is not null) return;
        world.SpawnEnemy(new EnemySpawnConfig(
            BNpcBaseId: BNpcBaseId.OracleP3,
            NameId: BNpcNameId.Oracle,
            Level: Level,
            Placement: new Placement(new Vector3(0f, 0f, 10f), MathF.PI),
            LayoutId: LayoutId.OracleP3,
            Appearance: Appearance.Oracle));
    }

    // As Darklit Dragonsong spawns them, which takes them over: the Oracle shows partway in.
    private void SpawnP4Bosses()
    {
        world.SpawnOrAdoptEnemy(UsurperP4Config(new Placement(new Vector3(0f, 0f, 10f), MathF.PI)));
        world.SpawnOrAdoptEnemy(OracleP4Config(new Placement(new Vector3(3.54f, 0f, 0f), MathF.PI / 4)));
    }

    private void EnsureP4BossesForP5()
    {
        if (Boss(BNpcBaseId.UsurperP4) is null) world.SpawnEnemy(UsurperP4Config(new Placement(new Vector3(-5.5f, 0f, 0f), 0f)));
        if (Boss(BNpcBaseId.OracleP4) is null) world.SpawnEnemy(OracleP4Config(new Placement(new Vector3(5.5f, 0f, 0f), 0f)));
    }

    private static EnemySpawnConfig UsurperP4Config(Placement placement) => new(
        BNpcBaseId: BNpcBaseId.UsurperP4,
        NameId: BNpcNameId.Usurper,
        Level: Level,
        EnemyList: EnemyListMode.Always,
        Visibility: SpawnVisibility.HiddenUntilShown,
        Placement: placement,
        InitialModeAttributeFlags: 0xFC,
        LayoutId: LayoutId.UsurperP4);

    private static EnemySpawnConfig OracleP4Config(Placement placement) => new(
        BNpcBaseId: BNpcBaseId.OracleP4,
        NameId: BNpcNameId.Oracle,
        Level: Level,
        EnemyList: EnemyListMode.OnlyWhenVisible,
        Visibility: SpawnVisibility.HiddenUntilShown,
        Placement: placement,
        LayoutId: LayoutId.OracleP4,
        Appearance: Appearance.Oracle);

    private void SpawnPandora()
        => world.SpawnOrAdoptEnemy(new EnemySpawnConfig(
            BNpcBaseId: BNpcBaseId.Pandora,
            NameId: BNpcNameId.Pandora,
            Level: Level,
            Placement: new Placement(Vector3.Zero, 0f),
            LayoutId: LayoutId.PandoraP5));
}
