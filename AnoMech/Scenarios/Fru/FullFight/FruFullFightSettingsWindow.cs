using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;

namespace AnoMech.Scenarios.Fru.FullFight;

public sealed class FruFullFightSettingsWindow(IReadOnlyList<IScenario> mechanics)
{
    private static readonly string[] Starts = Enum.GetNames<FruFullFightStart>();

    public FruFullFightStateOverrides Overrides { get; } = new();

    public void Draw()
    {
        if (SettingsGrid.Begin("##frufullfight"))
        {
            DrawStart();
            DrawKillTimes();
            SettingsGrid.End();
        }
        foreach (var mechanic in mechanics)
        {
            if (!ImGui.CollapsingHeader($"{mechanic.DisplayName()}##frufullfight")) continue;
            ImGui.PushID(mechanic.Name);
            DrawStrat(mechanic);
            mechanic.DrawSettings();
            ImGui.PopID();
        }
    }

    public void DrawPerPlayer()
    {
        foreach (var mechanic in mechanics.Where(m => m.HasPerPlayerSettings))
        {
            if (!ImGui.CollapsingHeader($"{mechanic.DisplayName()}##frufullfightplayer")) continue;
            ImGui.PushID(mechanic.Name);
            mechanic.DrawPerPlayerSettings();
            ImGui.PopID();
        }
    }

    private void DrawStart()
    {
        SettingsGrid.Row("Start at:");
        for (var i = 0; i < Starts.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            if (ImGui.RadioButton($"{Starts[i]}##frufullstart", (int)Overrides.Start == i)) Overrides.Start = (FruFullFightStart)i;
        }
    }

    private void DrawKillTimes()
    {
        SettingsGrid.Row("P1 kill (s):");
        var p1 = Overrides.P1KillAt;
        SettingsGrid.ItemWidth(120f);
        if (ImGui.InputFloat("##frufullp1kill", ref p1, 1f, 10f, "%.1f")) Overrides.P1KillAt = Math.Clamp(p1, 30f, 300f);
        ImGui.SameLine();
        ImGui.TextDisabled(Clock(Overrides.P1KillAt));

        SettingsGrid.Row("P4 kill (s):");
        var p4 = Math.Max(Overrides.P4KillAt, Overrides.EarliestP4KillAt);
        SettingsGrid.ItemWidth(120f);
        if (ImGui.InputFloat("##frufullp4kill", ref p4, 1f, 10f, "%.1f")) Overrides.P4KillAt = Math.Max(p4, Overrides.EarliestP4KillAt);
        ImGui.SameLine();
        ImGui.TextDisabled(Clock(Math.Max(Overrides.P4KillAt, Overrides.EarliestP4KillAt)));
    }

    private void DrawStrat(IScenario mechanic)
    {
        var names = new[] { "Region's" }.Concat(mechanic.AiStrats.Select(s => s.Name)).ToArray();
        var current = Overrides.Strats.TryGetValue(mechanic.Name, out var index) ? index + 1 : 0;
        SettingsGrid.ItemWidth(260f);
        if (!ImGui.Combo("Strat##frufullstrat", ref current, names, names.Length)) return;
        if (current == 0) Overrides.Strats.Remove(mechanic.Name);
        else Overrides.Strats[mechanic.Name] = current - 1;
    }

    private static string Clock(float seconds) => TimeSpan.FromSeconds(seconds).ToString(@"m\:ss\.f");
}
