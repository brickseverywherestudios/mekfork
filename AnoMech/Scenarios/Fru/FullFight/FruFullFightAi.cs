using AnoMech.Core.Game.Ai;

namespace AnoMech.Scenarios.Fru.FullFight;

public sealed class FruFullFightAi(string region) : IScenarioAi
{
    public string Name => region;
    public string Group => region;
}
