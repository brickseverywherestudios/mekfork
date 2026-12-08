using System;
using System.Collections.Generic;
using AnoMech.Core;
using Microsoft.Extensions.Logging;

namespace AnoMech.Xivsim;

// SIPSorcery's own log, kept for the connection report: its latest lines in memory, a run of
// identical lines (an unanswered ICE check, resent every 500 ms) collapsed to one, and its
// errors in the Dalamud log. Not its warnings: a healthy xivsim connection logs a steady stream of
// duplicate SCTP chunks, which the receiver drops. SIPSorcery takes a logger once per type, so this has to be
// installed before any SIPSorcery type is first used.
internal sealed class WebRtcLog : ILoggerFactory
{
    private const int KeptLines = 300;

    private static readonly WebRtcLog Instance = new();
    private static bool installed;
    private readonly Queue<string> lines = new();
    private string? lastText;
    private int repeats;

    public static void Install()
    {
        if (installed) return;
        installed = true;
        SIPSorcery.LogFactory.Set(Instance);
    }

    public static IReadOnlyList<string> Recent
    {
        get
        {
            lock (Instance.lines)
            {
                var recent = new List<string>(Instance.lines);
                if (Instance.repeats > 0) recent.Add($"(last line repeated {Instance.repeats} more times)");
                return recent;
            }
        }
    }

    public static void Clear()
    {
        lock (Instance.lines)
        {
            Instance.lines.Clear();
            Instance.lastText = null;
            Instance.repeats = 0;
        }
    }

    private void Add(string category, LogLevel level, string text)
    {
        if (level >= LogLevel.Error) DiagnosticLog.Warn($"[Xivsim/WebRTC] {category}: {text}");
        var line = $"{level} {category}: {text}";
        lock (lines)
        {
            if (line == lastText)
            {
                repeats++;
                return;
            }
            if (repeats > 0) lines.Enqueue($"(repeated {repeats} more times)");
            lastText = line;
            repeats = 0;
            lines.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {line}");
            while (lines.Count > KeptLines) lines.Dequeue();
        }
    }

    public ILogger CreateLogger(string categoryName) => new Category(this, categoryName[(categoryName.LastIndexOf('.') + 1)..]);

    public void AddProvider(ILoggerProvider provider) { }

    public void Dispose() { }

    private sealed class Category(WebRtcLog log, string name) : ILogger
    {
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var text = formatter(state, exception);
            if (exception is not null) text += $" ({exception.GetType().Name}: {exception.Message})";
            log.Add(name, logLevel, text);
        }
    }
}
