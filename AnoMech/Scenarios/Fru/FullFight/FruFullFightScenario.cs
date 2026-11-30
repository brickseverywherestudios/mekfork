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
// mechanic is its own scenario, started at its time; what lands between them is cast from here.
// Times are from the pull with P1 dying at 148.61s and P4 at 765.6s; P2 to P4 move with P1's
// kill, P5 with P4's.
public sealed class FruFullFightScenario : IScenario
{
    private const float LogP2StartAt = 148.61f;
    private const float LogP5StartAt = 765.6f;
    private const float ClearAt = 1106.1f;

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

        var o = settingsWindow.Overrides;
        var p1Kill = o.P1KillAt;
        var p4Kill = MathF.Max(o.P4KillAt, o.EarliestP4KillAt);
        float P2(float logAt) => p1Kill + logAt - LogP2StartAt;
        float P5(float logAt) => p4Kill + logAt - LogP5StartAt;

        var steps = new List<(float At, Action Do)>();
        void At(float at, Action step) => steps.Add((at, step));
        void P1At(float at, Action step)
        {
            if (at < p1Kill) At(at, step);
        }

        At(0f, () => EnterPhase(FruZone.P1));
        At(0f, SpawnFatebreaker);
        P1At(7.46f, () => Fatebreaker()?.Cast(ActionId.CyclonicBreak, animationLock: 2.1f));
        P1At(19.51f, () => Fatebreaker()?.Cast(Actions.PowderMarkTrail, MainTank()));
        P1At(31.12f, () => Fatebreaker()?.Cast(ActionId.UtopianSky, animationLock: 2.1f));
        P1At(35.09f, () => Fatebreaker()?.SetTargetable(false));
        P1At(80.25f, ReturnFatebreaker);
        P1At(81.5f, () => Fatebreaker()?.Cast(Actions.BurnishedGlory));
        P1At(93.02f, () => Fatebreaker()?.Cast(ActionId.FallOfFaith, animationLock: 2.1f));
        P1At(116.92f, () => Fatebreaker()?.Cast(Actions.BurnishedGlory));
        P1At(125.41f, () => Fatebreaker()?.Cast(Actions.PowderMarkTrail, MainTank()));
        P1At(135.44f, () => Fatebreaker()?.Cast(ActionId.BurntStrike, animationLock: 2.1f));
        At(p1Kill, () => Fatebreaker()?.Defeat(corpseFadeDelay: 3f));

        At(P2(148.61f), () => EnterPhase(FruZone.P2));
        At(P2(148.61f), () => EnsureUsurperP2());
        At(P2(158.98f), () => UsurperP2()?.Cast(Actions.QuadrupleSlap, MainTank()));
        At(P2(165.61f), () => UsurperP2()?.Cast(Actions.QuadrupleSlapSecond, MainTank()));
        At(P2(172.61f), () => StartMechanic(diamondDust));
        At(P2(238.66f), () => UsurperP2()?.Cast(ActionId.MirrorMirror, animationLock: 2.1f));
        At(P2(249.78f), () => UsurperP2()?.Cast(ActionId.ScytheKick, animationLock: 2.1f));
        At(P2(266.95f), () => UsurperP2()?.Cast(ActionId.BanishSpreadCast, animationLock: 3.1f));
        At(P2(273.38f), () => StartMechanic(lightRampant));

        At(P2(324.63f), () => EnterPhase(FruZone.Intermission));
        At(P2(324.63f), () => EnsureUsurperP2());
        At(P2(327.63f), () => UsurperP2()?.Cast(Actions.AbsoluteZero));
        At(P2(337.61f), () => UsurperP2()?.SetTargetable(false));
        At(P2(359.28f), SpawnCrystalsAndIceVeil);
        At(P2(364.39f), () => Boss(BNpcBaseId.IceVeil)?.Cast(ActionId.EndlessIceAge, animationLock: 2.1f));
        At(P2(389.4f), () => DefeatAll(BNpcBaseId.CrystalOfLight));
        At(P2(403.43f), () => DefeatAll(BNpcBaseId.CrystalOfDarkness));
        At(P2(412.06f), () => DefeatAll(BNpcBaseId.IceVeil));

        At(P2(413.55f), () => EnterPhase(FruZone.P3));
        At(P2(413.55f), SpawnOracleP3);
        At(P2(429.84f), () => UsurperP2()?.FadeOut());
        At(P2(430.12f), () => Boss(BNpcBaseId.OracleP3)?.SetTargetable(true));
        At(P2(430.2f), () => Boss(BNpcBaseId.OracleP3)?.Cast(ActionId.HellsJudgment, animationLock: 2.1f));
        At(P2(437.45f), () => StartMechanic(ultimateRelativity));
        At(P2(499.77f), () => Boss(BNpcBaseId.OracleP3)?.Cast(Actions.ShockwavePulsar));
        At(P2(507.92f), () => Boss(BNpcBaseId.OracleP3)?.Cast(Actions.BlackHalo, MainTank()));
        At(P2(518.34f), () => StartMechanic(apocalypse));
        At(P2(577.96f), () => Boss(BNpcBaseId.OracleP3)?.Cast(Actions.MemorysEnd));

        At(P2(591.68f), () => EnterPhase(FruZone.P4));
        At(P2(591.68f), SpawnP4Bosses);
        At(P2(602.12f), () => Boss(BNpcBaseId.UsurperP4)?.Cast(ActionId.Materialization, animationLock: 2.1f));
        At(P2(603.67f), () => Boss(BNpcBaseId.OracleP3)?.FadeOut());
        At(P2(609.87f), () => StartMechanic(darklitDragonsong));
        At(P2(670.92f), () => Boss(BNpcBaseId.OracleP4)?.Cast(Actions.MornAfah));
        At(P2(681.46f), () => StartMechanic(crystallizeTime));
        At(P2(753.32f), () => Boss(BNpcBaseId.OracleP4)?.Cast(Actions.MornAfah));
        At(p4Kill, () => FadeOutAll(BNpcBaseId.UsurperP4, BNpcBaseId.OracleP4));

        At(P5(765.6f), () => EnterPhase(FruZone.P5));
        At(P5(765.6f), SpawnPandora);
        At(P5(843.21f), () => StartMechanic(fulgentBlade));
        At(P5(880.66f), () => StartMechanic(paradiseRegained));
        At(P5(939.69f), () => Boss(BNpcBaseId.Pandora)?.Cast(ActionId.PandorasBox, animationLock: 2.1f));
        At(P5(956.38f), () => StartMechanic(fulgentBlade));
        At(P5(997.96f), () => StartMechanic(paradiseRegained));
        At(P5(1046.98f), () => StartMechanic(fulgentBlade));
        At(P5(1089.88f), () => Boss(BNpcBaseId.Pandora)?.Cast(ActionId.ParadiseLost, animationLock: 2.1f));
        At(P5(ClearAt), () => Boss(BNpcBaseId.Pandora)?.Defeat());

        var music = new List<(float At, ushort Bgm)>
        {
            (0f, BgmId.Fatebreaker),
            (P2(148.62f), BgmId.Usurper),
            (P2(363.37f), BgmId.Intermission),
            (P2(402.6f), BgmId.Oracle),
            (P2(600.47f), BgmId.OracleAndUsurper),
            (P5(827.72f), BgmId.Pandora),
        };

        var from = o.Start switch
        {
            FruFullFightStart.P1 => 0f,
            FruFullFightStart.P2 => P2(148.61f),
            FruFullFightStart.Intermission => P2(324.63f),
            FruFullFightStart.P3 => P2(413.55f),
            FruFullFightStart.P4 => P2(591.68f),
            _ => P5(765.6f),
        };
        foreach (var (at, step) in steps.Where(s => s.At >= from).OrderBy(s => s.At))
            world.Events.Add(at - from, step);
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

    // Each mechanic spawns its own bosses at its start and reads the clock from it.
    private void StartMechanic(IScenario next)
    {
        world.ClearActors();
        world.Events.RestartClock();
        mechanic = next;
        mechanicStartedAt = elapsed;
        next.Run(world, StratOf(next));
    }

    private int? StratOf(IScenario next)
    {
        if (region is null) return null;
        if (settingsWindow.Overrides.Strats.TryGetValue(next.Name, out var forced) && forced < next.AiStrats.Count) return forced;
        var index = next.AiStrats.ToList().FindIndex(s => s.Group == region);
        return index < 0 ? 0 : index;
    }

    private void EnterPhase(IPhase phase)
    {
        if (phase.Weather is { } weather) world.Map.SetWeather(weather);
        world.Map.SetEffectSnapshot(phase.ArenaMapEffects(), zoneIn: false);
    }

    private SimCharacter? MainTank() => world.Party.Get(PartyRole.MainTank);

    private SimEnemy? Boss(uint bnpcBaseId)
        => world.Children.OfType<SimEnemy>().LastOrDefault(e => e.BNpcBaseId == bnpcBaseId && e.IsActive && !e.Dead);

    private SimEnemy? Fatebreaker() => Boss(BNpcBaseId.Fatebreaker);
    private SimEnemy? UsurperP2() => Boss(BNpcBaseId.UsurperP2);

    private void DefeatAll(uint bnpcBaseId)
    {
        foreach (var enemy in world.Children.OfType<SimEnemy>().Where(e => e.BNpcBaseId == bnpcBaseId).ToList())
            enemy.Defeat(corpseFadeDelay: 1f);
    }

    private void FadeOutAll(params uint[] bnpcBaseIds)
    {
        foreach (var enemy in world.Children.OfType<SimEnemy>().Where(e => bnpcBaseIds.Contains(e.BNpcBaseId)).ToList())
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
        boss.SetTargetable(true);
    }

    private void EnsureUsurperP2()
    {
        if (UsurperP2() is not null) return;
        world.SpawnEnemy(new EnemySpawnConfig(
            BNpcBaseId: BNpcBaseId.UsurperP2,
            NameId: BNpcNameId.Usurper,
            Level: Level,
            Targetable: true,
            Placement: new Placement(Vector3.Zero, 0f),
            InitialModeAttributeFlags: 0xF0,
            LayoutId: LayoutId.UsurperP2));
    }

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

    private void SpawnP4Bosses()
    {
        world.SpawnEnemy(new EnemySpawnConfig(
            BNpcBaseId: BNpcBaseId.UsurperP4,
            NameId: BNpcNameId.Usurper,
            Level: Level,
            Targetable: true,
            Placement: new Placement(new Vector3(0f, 0f, 10f), MathF.PI),
            InitialModeAttributeFlags: 0xFC,
            LayoutId: LayoutId.UsurperP4));
        world.SpawnEnemy(new EnemySpawnConfig(
            BNpcBaseId: BNpcBaseId.OracleP4,
            NameId: BNpcNameId.Oracle,
            Level: Level,
            Placement: new Placement(new Vector3(3.54f, 0f, 0f), MathF.PI / 4),
            LayoutId: LayoutId.OracleP4,
            Appearance: Appearance.Oracle));
    }

    private void SpawnPandora()
        => world.SpawnEnemy(new EnemySpawnConfig(
            BNpcBaseId: BNpcBaseId.Pandora,
            NameId: BNpcNameId.Pandora,
            Level: Level,
            Placement: new Placement(Vector3.Zero, 0f),
            LayoutId: LayoutId.PandoraP5));
}
