using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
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
    private static readonly TimeSpan ReliableMemory = TimeSpan.FromSeconds(15);
    private const string IdAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly ConcurrentQueue<GeckosMessage> inbox = new();
    private readonly Dictionary<string, DateTime> seenReliable = new();
    private readonly CancellationTokenSource closing = new();
    private RTCPeerConnection? peer;
    private RTCDataChannel? channel;
    private string? baseUrl;
    private string? connectionId;

    public bool IsOpen => channel?.readyState == RTCDataChannelState.open;
    public event Action? Closed;

    // url like "https://server.na2.xivsim.com", port like "3000".
    public async Task ConnectAsync(string url, string port, TimeSpan timeout)
    {
        baseUrl = $"{url.TrimEnd('/')}:{port}{Route}";
        using var offerResponse = await http.PostAsync($"{baseUrl}/connections", new StringContent("", Encoding.UTF8, "application/json"));
        offerResponse.EnsureSuccessStatusCode();
        using var offer = JsonDocument.Parse(await offerResponse.Content.ReadAsStringAsync());
        connectionId = offer.RootElement.GetProperty("id").GetString() ?? throw new InvalidOperationException("geckos: no connection id");
        var sdp = offer.RootElement.GetProperty("localDescription").GetProperty("sdp").GetString();

        peer = new RTCPeerConnection(new RTCConfiguration());
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.ondatachannel += dc =>
        {
            channel = dc;
            dc.onmessage += (_, _, data) => Receive(Encoding.UTF8.GetString(data));
            dc.onopen += () => opened.TrySetResult();
            dc.onclose += () => Closed?.Invoke();
            if (dc.readyState == RTCDataChannelState.open) opened.TrySetResult();
        };
        peer.onconnectionstatechange += state =>
        {
            if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed) Closed?.Invoke();
        };
        var set = peer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp });
        if (set != SetDescriptionResultEnum.OK) throw new InvalidOperationException($"geckos: offer refused ({set})");
        var answer = peer.createAnswer();
        await peer.setLocalDescription(answer);
        var body = JsonSerializer.Serialize(new { type = "answer", sdp = answer.sdp });
        using (var posted = await http.PostAsync($"{baseUrl}/connections/{connectionId}/remote-description",
                   new StringContent(body, Encoding.UTF8, "application/json")))
            posted.EnsureSuccessStatusCode();
        _ = FetchCandidatesAsync();
        await opened.Task.WaitAsync(timeout);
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
                    peer?.addIceCandidate(new RTCIceCandidateInit
                    {
                        candidate = c.GetProperty("candidate").GetString(),
                        sdpMid = c.TryGetProperty("sdpMid", out var mid) ? mid.GetString() : "0",
                        sdpMLineIndex = 0,
                    });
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
