using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using AnoMech.Xivsim;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace AnoMech.Windows;

// Joins a xivsim room as this character and shows the room as its server reports it: players,
// enemies, the hitboxes in flight and the latest messages.
internal sealed class XivsimWindow : Window
{
    private const int LoggedMessages = 40;

    private readonly XivsimBridge bridge;
    private readonly RunController runs;
    private readonly Queue<string> log = new();
    private string link = "";
    private string name = "";
    private string? linkError;
    private string? startError;
    private XivsimClient? watched;

    public XivsimWindow(XivsimBridge bridge, RunController runs) : base("AnoMech: xivsim###AnoMechXivsim")
    {
        this.bridge = bridge;
        this.runs = runs;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 300) };
    }

    public override void Draw()
    {
        Watch(bridge.Client);
        DrawJoin();
        if (bridge.Client is not { } client) return;
        ImGui.Separator();
        DrawStatus(client);
        if (ImGui.CollapsingHeader($"Players ({client.Players.Count})###xivsimplayers", ImGuiTreeNodeFlags.DefaultOpen)) DrawPlayers(client);
        if (ImGui.CollapsingHeader($"Enemies ({client.Enemies.Count})###xivsimenemies")) DrawEnemies(client);
        if (ImGui.CollapsingHeader($"Hitboxes ({client.Abilities.Count})###xivsimabilities")) DrawAbilities(client);
        if (ImGui.CollapsingHeader("Messages###xivsimlog"))
            foreach (var line in log.Reverse()) ImGui.TextUnformatted(line);
    }

    private void Watch(XivsimClient? client)
    {
        if (ReferenceEquals(client, watched)) return;
        if (watched is not null) watched.Received -= OnReceived;
        watched = client;
        log.Clear();
        if (client is not null) client.Received += OnReceived;
    }

    private void OnReceived(string eventName, JsonNode? data)
    {
        if (eventName is "enemiesUpdate" or "pong") return;
        var text = data?.ToJsonString() ?? "";
        log.Enqueue($"{eventName} {(text.Length > 160 ? text[..160] + "…" : text)}");
        while (log.Count > LoggedMessages) log.Dequeue();
    }

    private void DrawJoin()
    {
        ImGui.TextWrapped("Paste the room link from xivsim.com (the address bar once in the room).");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##xivsimlink", "https://www.xivsim.com/fru/#https://server...3000...password", ref link, 512);
        ImGui.SetNextItemWidth(200);
        ImGui.InputTextWithHint("Name##xivsimname", "shown to the room", ref name, 32);
        if (bridge.Client is null)
        {
            var record = bridge.Record;
            if (ImGui.Checkbox("Record what the room sends", ref record)) bridge.Record = record;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Saved to {XivsimBridge.RecordingDirectory}");
            if (ImGui.Button("Join"))
            {
                if (XivsimRoomLink.TryParse(link, out var room))
                {
                    linkError = null;
                    var job = XivsimJobs.FromAbbreviation(Plugin.ObjectTable.LocalPlayer?.ClassJob.Value.Abbreviation.ExtractText() ?? "war");
                    bridge.Join(room, name.Length > 0 ? name : job.ToUpperInvariant(), job);
                }
                else
                {
                    linkError = "That isn't a xivsim room link.";
                }
            }
            if (linkError is not null) ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), linkError);
        }
        else if (ImGui.Button("Leave"))
        {
            bridge.Leave();
        }
    }

    private void DrawStatus(XivsimClient client)
    {
        ImGui.TextWrapped($"Status: {client.Status}{(client.Failure is { } f ? $" ({f})" : "")}");
        if (client.Recorder is { } recorder)
        {
            ImGui.TextUnformatted($"Recording {recorder.Lines} messages to {recorder.Path}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Copy path")) ImGui.SetClipboardText(recorder.Path);
        }
        DrawShowInGame(client);
        if (ImGui.SmallButton("Copy diagnostics")) ImGui.SetClipboardText(client.ConnectionReport());
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Copies how the connection went (addresses, WebRTC log) to paste in a bug report. Holds no room password.");
        ImGui.TextUnformatted($"Seat {client.PlayerId?.ToString() ?? "-"}, map {client.Map ?? "-"}, latency {client.LatencyMs?.ToString() ?? "-"} ms, "
                              + $"clock {(client.ClockDeltaMs is { } d ? $"{d:+0;-0} ms" : "syncing")}");
        ImGui.TextDisabled(bridge.UsesArena
            ? "Reporting your position in the arena."
            : "Not in an AnoMech zone: reporting your position from where you stood on joining.");
    }

    private void DrawShowInGame(XivsimClient client)
    {
        if (Plugin.Game.ActiveScenario is XivsimMirror)
        {
            ImGui.TextUnformatted("Showing the room in FRU's P4 arena.");
            ImGui.SameLine();
            if (ImGui.SmallButton("Stop")) runs.Leave();
            return;
        }
        if (client.Status != XivsimStatus.Joined) return;
        if (ImGui.Button("Show in game"))
        {
            var selection = new ScenarioSelection(new XivsimMirror(), null, 0, null, null);
            if (runs.StartRefusal(selection, solo: true) is { } refusal) startError = refusal;
            else
            {
                startError = null;
                runs.Start(selection, solo: true);
            }
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Opens FRU's P4 arena and shows what the room does there: hourglasses, dragon heads, tethers, AoEs, your debuffs and knockbacks. xivsim decides every hit.");
        if (startError is not null)
        {
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), startError);
        }
    }

    private static void DrawPlayers(XivsimClient client)
    {
        foreach (var player in client.Players.Values)
        {
            var at = player.Last is { } u ? $"({u.Position.X:F2}, {u.Position.Y:F2}) {u.State}" : "no update yet";
            ImGui.TextUnformatted($"{player.Id} {player.Name} [{player.Job}] {at}{(player.Id == client.PlayerId ? " (you)" : "")}");
            foreach (var (buff, (start, duration)) in player.Buffs)
            {
                var left = (start + duration - client.ServerNowMs) / 1000f;
                ImGui.TextDisabled($"    {XivsimBuffs.Name(buff)} {Math.Max(0f, left):F1}s");
            }
        }
    }

    private static void DrawEnemies(XivsimClient client)
    {
        foreach (var enemy in client.Enemies.Values)
            ImGui.TextUnformatted($"{enemy.Id} {enemy.Name} ({enemy.Position.X:F2}, {enemy.Position.Y:F2}) state {enemy.State}{(enemy.Visible ? "" : " hidden")}");
    }

    private static void DrawAbilities(XivsimClient client)
    {
        foreach (var ability in client.Abilities)
        {
            var left = (ability.EndsMs - client.ServerNowMs) / 1000f;
            var shape = ability.Shape["type"]?.GetValue<string>() ?? "?";
            ImGui.TextUnformatted($"{ability.Name} [{shape}] {(left > 0 ? $"in {left:F1}s" : "done")}{(ability.Visible ? "" : " hidden")}");
        }
    }
}
