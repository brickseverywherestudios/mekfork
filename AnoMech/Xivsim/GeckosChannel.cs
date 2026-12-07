using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AnoMech.Core;
using SIPSorcery.Net;

namespace AnoMech.Xivsim;

// One geckos.io client connection (xivsim's transport): HTTP signaling at /.wrtc/v2, where the
// server makes the offer and opens the data channel, then text messages over that channel. A JSON
// message is {"event": data}; anything else is a raw message (xivsim's pipe updates). A reliable
// message is sent RelaySends times, RelayInterval apart, under one id, and its receiver drops the
// repeats.
//
// What arrives is queued; Drain hands it to the Framework thread.
internal sealed class GeckosChannel : IDisposable
{
    private const string Route = "/.wrtc/v2";
    private const int ReliableSends = 10;
    private static readonly TimeSpan ReliableInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan GatheringWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReliableMemory = TimeSpan.FromSeconds(15);
    // Only for the connection report: its answer shows whether any UDP reply reaches this process.
    private const string StunProbe = "stun:stun.l.google.com:19302";
    private const string IdAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly ConcurrentQueue<GeckosMessage> inbox = new();
    private readonly Dictionary<string, DateTime> seenReliable = new();
    private readonly CancellationTokenSource closing = new();
    private RTCPeerConnection? peer;
    private RTCDataChannel? channel;
    private string? baseUrl;
    private string? connectionId;
    private string? offerSdp;
    private string? answerSdp;
    private string? answerReply;
    private readonly ConcurrentQueue<string> serverCandidates = new();
    private RTCDtlsTransportInfo? dtls;
    private RTCIceCandidate? publicCandidate;

    static GeckosChannel() => WebRtcLog.Install();

    public bool IsOpen => channel?.readyState == RTCDataChannelState.open;
    public event Action? Closed;

    // url like "https://server.na2.xivsim.com", port like "3000".
    public async Task ConnectAsync(string url, string port, TimeSpan timeout)
    {
        baseUrl = $"{url.TrimEnd('/')}:{port}{Route}";
        WebRtcLog.Clear();
        using var offerResponse = await http.PostAsync($"{baseUrl}/connections", new StringContent("", Encoding.UTF8, "application/json"));
        offerResponse.EnsureSuccessStatusCode();
        using var offer = JsonDocument.Parse(await offerResponse.Content.ReadAsStringAsync());
        connectionId = offer.RootElement.GetProperty("id").GetString() ?? throw new InvalidOperationException("geckos: no connection id");
        var sdp = offerSdp = offer.RootElement.GetProperty("localDescription").GetProperty("sdp").GetString();

        // IPv4 only, as xivsim's servers offer no IPv6 candidates.
        peer = new RTCPeerConnection(new RTCConfiguration
        {
            X_BindAddress = IPAddress.Any,
            iceServers = [new RTCIceServer { urls = StunProbe }],
        });
        LikeABrowser(peer.GetRtpChannel());
        peer.onicecandidate += c => { if (c.type == RTCIceCandidateType.srflx) publicCandidate = c; };
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.ondatachannel += dc =>
        {
            channel = dc;
            dc.onmessage += (_, _, data) => Receive(Encoding.UTF8.GetString(data));
            dc.onopen += () => opened.TrySetResult();
            dc.onclose += () => Closed?.Invoke();
            if (dc.readyState == RTCDataChannelState.open) opened.TrySetResult();
        };
        peer.ondtlsstatechange += info => dtls = info;
        peer.onconnectionstatechange += state =>
        {
            if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed) Closed?.Invoke();
        };
        var set = peer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp });
        if (set != SetDescriptionResultEnum.OK) throw new InvalidOperationException($"geckos: offer refused ({set})");
        // Our public address, from STUN, goes in the answer so the server can also check towards us.
        var gathering = System.Diagnostics.Stopwatch.StartNew();
        while (peer.iceGatheringState != RTCIceGatheringState.complete && gathering.Elapsed < GatheringWait)
            await Task.Delay(20);
        var answer = peer.createAnswer();
        await peer.setLocalDescription(answer);
        answerSdp = BrowserShaped(answer.sdp);
        var body = JsonSerializer.Serialize(new { type = "answer", sdp = answerSdp });
        using (var posted = await http.PostAsync($"{baseUrl}/connections/{connectionId}/remote-description",
                   new StringContent(body, Encoding.UTF8, "application/json")))
        {
            answerReply = $"{(int)posted.StatusCode} {await posted.Content.ReadAsStringAsync()}";
            posted.EnsureSuccessStatusCode();
        }
        _ = FetchCandidatesAsync();
        try
        {
            await opened.Task.WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"no connection after {timeout.TotalSeconds:0} s: {Stage()}");
        }
    }

    // xivsim's server drops SIPSorcery's ICE checks unanswered and answers Firefox's. Two things
    // differ that SIPSorcery doesn't let us configure, so they're overwritten before any check:
    // its 4-character ufrag (browsers use 8 or more), and its PRIORITY, which it writes
    // little-endian; a priority whose four bytes are equal reads the same either way. UNVERIFIED
    // which of the two the server minds.
    private const uint SymmetricHostPriority = 0x7E7E7E7E;

    private static void LikeABrowser(RtpIceChannel ice)
    {
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        typeof(RtpIceChannel).GetField(nameof(RtpIceChannel.LocalIceUser), Fields)!.SetValue(ice, RandomHex(8));
        typeof(RtpIceChannel).GetField(nameof(RtpIceChannel.LocalIcePassword), Fields)!.SetValue(ice, RandomHex(32));
        if (typeof(RtpIceChannel).GetField("_localChecklistCandidate", Fields)?.GetValue(ice) is RTCIceCandidate host)
        {
            host.priority = SymmetricHostPriority;
            host.usernameFragment = ice.LocalIceUser;
        }
        else
        {
            DiagnosticLog.Warn("[Xivsim] SIPSorcery's local ICE candidate wasn't found; its checks keep their own priority.");
        }
    }

    private static string RandomHex(int length) => Convert.ToHexString(RandomNumberGenerator.GetBytes(length / 2)).ToLowerInvariant();

    // The answer as a browser writes it: xivsim's server ignores the checks of a SIPSorcery answer
    // as written (UNVERIFIED which of its differences matters), and answers Firefox's.
    private static string BrowserShaped(string sdp)
    {
        var lines = new List<string>();
        foreach (var raw in sdp.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith("a=group:BUNDLE")) continue;
            if (line.StartsWith("a=ice-options:")) line = "a=ice-options:trickle";
            lines.Add(line);
            if (line.StartsWith("a=mid:")) lines.Add("a=sendrecv");
        }
        return string.Join("\r\n", lines) + "\r\n";
    }

    // The server trickles its ICE candidates; the browser client polls for them on a backoff.
    private async Task FetchCandidatesAsync()
    {
        var delay = 50.0;
        for (var i = 0; i < 10 && !closing.IsCancellationRequested && !IsOpen; i++, delay *= 1.8)
        {
            try
            {
                await Task.Delay((int)delay, closing.Token);
                var json = await http.GetStringAsync($"{baseUrl}/connections/{connectionId}/additional-candidates", closing.Token);
                using var candidates = JsonDocument.Parse(json);
                foreach (var c in candidates.RootElement.EnumerateArray())
                {
                    var candidate = c.GetProperty("candidate").GetString();
                    serverCandidates.Enqueue(candidate ?? "");
                    peer?.addIceCandidate(new RTCIceCandidateInit
                    {
                        candidate = candidate,
                        sdpMid = c.TryGetProperty("sdpMid", out var mid) ? mid.GetString() : "0",
                        sdpMLineIndex = 0,
                    });
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                DiagnosticLog.Warn($"[Xivsim] Fetching ICE candidates failed: {e.Message}");
            }
        }
    }

    // Where the connection got to, for a failure message: ICE (did the server answer our checks?),
    // then DTLS, then the server's data channel.
    public string Stage()
    {
        if (peer is null) return "signaling didn't finish";
        var ice = peer.iceConnectionState;
        if (ice != RTCIceConnectionState.connected)
        {
            var pairs = peer.GetRtpChannel().GetChecklistSnapshot();
            var offered = offerSdp?.Split('\n').Count(l => l.StartsWith("a=candidate")) ?? 0;
            return $"ICE {ice}, {offered + serverCandidates.Count} server candidates, {pairs.Sum(p => p.ChecksSent)} checks sent, "
                   + $"{pairs.Sum(p => p.ResponsesReceived)} answered, {pairs.Sum(p => p.RequestsReceived)} checks from the server, "
                   + $"public STUN {(publicCandidate is null ? "unanswered" : "answered")}";
        }
        if (dtls is not { State: RTCDtlsTransportState.connected })
            return $"ICE connected, DTLS {dtls?.State.ToString() ?? "not started"}{(dtls?.Reason is { } r ? $" ({r})" : "")}";
        if (channel is null) return $"ICE and DTLS connected, SCTP {peer.sctp?.state.ToString() ?? "not started"}, no data channel from the server";
        return $"data channel {channel.readyState}";
    }

    // Everything known about the connection attempt, for a bug report. Holds no room password.
    public string Report()
    {
        var text = new StringBuilder();
        text.AppendLine($"xivsim connection to {baseUrl ?? "-"}");
        text.AppendLine($"Stage: {Stage()}");
        if (peer is not null)
        {
            text.AppendLine($"ICE {peer.iceConnectionState}, gathering {peer.iceGatheringState}, peer {peer.connectionState}, DTLS {dtls?.ToString() ?? "not started"}, SCTP {peer.sctp?.state.ToString() ?? "-"}");
            text.AppendLine($"Public STUN ({StunProbe}): {(publicCandidate is { } mine ? $"answered, we are {mine.address}:{mine.port}" : "no answer")}");
            text.AppendLine("Our candidates:");
            foreach (var c in peer.GetRtpChannel().Candidates) text.AppendLine($"  {c}");
            text.AppendLine("Candidate pairs:");
            foreach (var p in peer.GetRtpChannel().GetChecklistSnapshot()) text.AppendLine($"  {p}");
        }
        text.AppendLine("Server candidates (trickled):");
        foreach (var c in serverCandidates) text.AppendLine($"  {c}");
        text.AppendLine("Server offer:");
        foreach (var line in (offerSdp ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)) text.AppendLine($"  {line.TrimEnd('\r')}");
        text.AppendLine($"Our answer (server replied {answerReply ?? "-"}):");
        foreach (var line in (answerSdp ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)) text.AppendLine($"  {line.TrimEnd('\r')}");
        text.AppendLine("WebRTC log:");
        foreach (var line in WebRtcLog.Recent) text.AppendLine($"  {line}");
        return text.ToString();
    }

    private void Receive(string text)
    {
        if (!text.StartsWith('{'))
        {
            inbox.Enqueue(new GeckosMessage(GeckosMessage.RawEvent, null, text));
            return;
        }
        JsonObject? obj;
        try
        {
            obj = JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            inbox.Enqueue(new GeckosMessage(GeckosMessage.RawEvent, null, text));
            return;
        }
        if (obj is null || obj.Count == 0) return;
        foreach (var (name, data) in obj)
        {
            if (data is JsonObject wrapped && wrapped["RELIABLE"]?.GetValue<int>() == 1 && wrapped["ID"]?.GetValue<string>() is { } id)
            {
                if (!FirstSight(id)) return;
                inbox.Enqueue(new GeckosMessage(name, wrapped["MESSAGE"]?.DeepClone(), null));
            }
            else
            {
                inbox.Enqueue(new GeckosMessage(name, data?.DeepClone(), null));
            }
            return;
        }
    }

    private bool FirstSight(string id)
    {
        lock (seenReliable)
        {
            var now = DateTime.UtcNow;
            if (seenReliable.Count > 256)
                foreach (var old in new List<string>(seenReliable.Keys))
                    if (now - seenReliable[old] > ReliableMemory) seenReliable.Remove(old);
            return seenReliable.TryAdd(id, now);
        }
    }

    public IEnumerable<GeckosMessage> Drain()
    {
        while (inbox.TryDequeue(out var message)) yield return message;
    }

    public void Emit(string eventName, JsonNode? data) => SendText(new JsonObject { [eventName] = data }.ToJsonString());

    public void EmitReliable(string eventName, JsonNode? data)
    {
        var text = new JsonObject
        {
            [eventName] = new JsonObject { ["MESSAGE"] = data ?? new JsonObject(), ["RELIABLE"] = 1, ["ID"] = ReliableId() },
        }.ToJsonString();
        _ = RepeatAsync(text);
    }

    private async Task RepeatAsync(string text)
    {
        for (var i = 0; i < ReliableSends && !closing.IsCancellationRequested; i++)
        {
            SendText(text);
            try
            {
                await Task.Delay(ReliableInterval, closing.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public void EmitRaw(string text) => SendText(text);

    private void SendText(string text)
    {
        if (!IsOpen) return;
        try
        {
            channel!.send(text);
        }
        catch (Exception e)
        {
            DiagnosticLog.Warn($"[Xivsim] Send failed: {e.Message}");
        }
    }

    private static string ReliableId()
    {
        Span<char> id = stackalloc char[24];
        for (var i = 0; i < id.Length; i++) id[i] = IdAlphabet[RandomNumberGenerator.GetInt32(IdAlphabet.Length)];
        return new string(id);
    }

    public void Dispose()
    {
        closing.Cancel();
        if (baseUrl is not null && connectionId is not null)
            _ = http.PostAsync($"{baseUrl}/connections/{connectionId}/close", new StringContent("", Encoding.UTF8, "application/json"))
                .ContinueWith(_ => http.Dispose());
        else
            http.Dispose();
        channel?.close();
        peer?.close();
    }
}

// One message off the channel: a JSON event's name and data, or a raw message's text.
internal readonly record struct GeckosMessage(string Event, JsonNode? Data, string? Raw)
{
    public const string RawEvent = "rawMessage";
}
