using System;
using System.IO;
using System.Text.Json.Nodes;
using AnoMech.Core;

namespace AnoMech.Xivsim;

// Writes everything a xivsim room sends, one JSON object per line stamped with the server's
// clock: {"t", "e", "d"} for an event, {"t", "raw"} for a pipe update. For working out what a
// fight's timeline sends.
internal sealed class XivsimRecorder : IDisposable
{
    private readonly StreamWriter writer;

    public string Path { get; }
    public int Lines { get; private set; }

    public XivsimRecorder(string directory)
    {
        Directory.CreateDirectory(directory);
        Path = System.IO.Path.Combine(directory, $"xivsim-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl");
        writer = new StreamWriter(Path) { AutoFlush = false };
    }

    public void Event(long serverMs, string eventName, JsonNode? data)
        => Write(new JsonObject { ["t"] = serverMs, ["e"] = eventName, ["d"] = data?.DeepClone() });

    public void Raw(long serverMs, string raw) => Write(new JsonObject { ["t"] = serverMs, ["raw"] = raw });

    private void Write(JsonObject line)
    {
        try
        {
            writer.WriteLine(line.ToJsonString());
            if (++Lines % 200 == 0) writer.Flush();
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[Xivsim] Recording failed: {e.Message}");
        }
    }

    public void Dispose()
    {
        writer.Flush();
        writer.Dispose();
    }
}
