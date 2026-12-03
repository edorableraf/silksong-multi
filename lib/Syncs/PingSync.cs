using System;
using System.Collections.Generic;
using System.Net.Sockets;
using UnityEngine;

namespace SilklessLib.Syncs;

public class ForwardPingPacket : SilklessPacket
{
    public string TargetId;
    public int PingId;
}

public class BackwardPingPacket : SilklessPacket
{
    public string TargetId;
    public int PingId;
}

public sealed class PlayerPingStats
{
    public string PlayerId { get; }
    public double LastLatencyMs { get; set; }

    public int PacketsSent { get; set; }
    public int PacketsReceived { get; set; }
    public long BytesSent { get; set; }
    public long BytesReceived { get; set; }

    // Rolling windows
    public Queue<(DateTime Timestamp, bool Acked)> PingWindow { get; } = [];
    public Queue<(DateTime Timestamp, int Bytes)> SentWindow { get; } = [];
    public Queue<(DateTime Timestamp, int Bytes)> ReceivedWindow { get; } = [];

    public PlayerPingStats(string playerId)
    {
        PlayerId = playerId;
    }

    public double GetPacketLossPercent()
    {
        if (PingWindow.Count == 0)
            return 0.0;

        int lost = 0;
        foreach (var entry in PingWindow)
        {
            if (!entry.Acked)
                lost++;
        }

        return (lost * 100.0) / PingWindow.Count;
    }

    public double GetOutboundBytesPerSecond(double windowSeconds)
    {
        if (windowSeconds <= 0.0 || SentWindow.Count == 0)
            return 0.0;

        long totalBytes = 0;
        foreach (var entry in SentWindow)
        {
            totalBytes += entry.Bytes;
        }

        return totalBytes / windowSeconds;
    }

    public double GetInboundBytesPerSecond(double windowSeconds)
    {
        if (windowSeconds <= 0.0 || ReceivedWindow.Count == 0)
            return 0.0;

        long totalBytes = 0;
        foreach (var entry in ReceivedWindow)
        {
            totalBytes += entry.Bytes;
        }

        return totalBytes / windowSeconds;
    }

    public double GetOutboundPacketsPerSecond(double windowSeconds)
    {
        if (windowSeconds <= 0.0 || SentWindow.Count == 0)
            return 0.0;

        return SentWindow.Count / windowSeconds;
    }

    public double GetInboundPacketsPerSecond(double windowSeconds)
    {
        if (windowSeconds <= 0.0 || ReceivedWindow.Count == 0)
            return 0.0;

        return ReceivedWindow.Count / windowSeconds;
    }
}

public class PingSync : Sync
{
    private const int MaxPingWindowSize = 50;
    private const double ThroughputWindowSeconds = 3.0;
    private static readonly long PingTimeoutTicks = TimeSpan.FromSeconds(2).Ticks;
    private int _pingId;
    private readonly Dictionary<(string PlayerId, int PingId), long> _pingTimes = [];
    private readonly Dictionary<string, PlayerPingStats> _statsByPlayer = [];
    private readonly HashSet<string> _players = [];
    public IReadOnlyDictionary<string, PlayerPingStats> StatsByPlayer => _statsByPlayer;
    protected override void OnEnable()
    {
        SilklessAPI.AddHandler<ForwardPingPacket>(OnForwardPingPacket);
        SilklessAPI.AddHandler<BackwardPingPacket>(OnBackwardPingPacket);
        // extra
        SilklessAPI.OnPacketSent += HandlePacketSent;
        SilklessAPI.OnPacketReceived += HandlePacketReceived;
    }
    protected override void OnDisable()
    {
        SilklessAPI.RemoveHandler<ForwardPingPacket>(OnForwardPingPacket);
        SilklessAPI.RemoveHandler<BackwardPingPacket>(OnBackwardPingPacket);
        // extra
        SilklessAPI.OnPacketSent -= HandlePacketSent;
        SilklessAPI.OnPacketReceived -= HandlePacketReceived;
    }
    protected override void OnPlayerJoin(string id)
    {
        _players.Add(id);
        GetOrCreateStats(id);
    }
    protected override void OnPlayerLeave(string id)
    {
        _players.Remove(id);
        _statsByPlayer.Remove(id);

        List<(string PlayerId, int PingId)> staleKeys = [];
        foreach (var key in _pingTimes.Keys)
        {
            if (key.PlayerId == id)
                staleKeys.Add(key);
        }

        foreach (var key in staleKeys)
        {
            _pingTimes.Remove(key);
        }
    }
    protected override void Tick()
    {
        DateTime nowUtc = DateTime.UtcNow;
        long nowTicks = nowUtc.Ticks;

        PruneTimedOutPings(nowTicks, nowUtc);
        PruneThroughputWindows(nowUtc);

        foreach (string id in _players)
        {
            SendForwardPing(id, nowTicks, nowUtc);
        }
    }

    private void SendForwardPing(string targetId, long nowTicks, DateTime nowUtc)
    {
        int pingId = _pingId++;
        _pingTimes[(targetId, pingId)] = nowTicks;

        var packet = new ForwardPingPacket
        {
            TargetId = targetId,
            PingId = pingId
        };

        LogUtil.LogDebug($"Sending forward ping to player {targetId} with PingId {pingId}.");
        SilklessAPI.SendPacket(packet);

        // Track ping packet sent to this target
        PlayerPingStats stats = GetOrCreateStats(targetId);
        //extra to remove
        //RecordSent(stats, nowUtc, EstimateSerializedSize(packet));
    }

    private void OnForwardPingPacket(ForwardPingPacket packet)
    {
        string selfId = SilklessAPI.GetId();
        if (packet.TargetId == selfId)
        {
            DateTime nowUtc = DateTime.UtcNow;
            PlayerPingStats senderStats = GetOrCreateStats(packet.ID);
            RecordReceived(senderStats, nowUtc, EstimateSerializedSize(packet));

            var reply = new BackwardPingPacket
            {
                TargetId = packet.ID,
                PingId = packet.PingId
            };

            LogUtil.LogDebug($"Received forward ping packet from player {packet.ID} with PingId {packet.PingId}. Sending backward ping.");
            SilklessAPI.SendPacket(reply);
            //extra to remove
            //RecordSent(senderStats, nowUtc, EstimateSerializedSize(reply));
        }
        else
        {
            LogUtil.LogWarning($"Received forward ping packet for player {packet.TargetId} from player {packet.ID}, but this player is not the target.");
        }
    }

    private void OnBackwardPingPacket(BackwardPingPacket backwards_packet)
    {
        DateTime nowUtc = DateTime.UtcNow;
        long nowTicks = nowUtc.Ticks;

        PlayerPingStats peerStats = GetOrCreateStats(backwards_packet.ID);
        //extra to remove
        //RecordReceived(peerStats, nowUtc, EstimateSerializedSize(backwards_packet));

        var key = (backwards_packet.ID, backwards_packet.PingId);
        if (_pingTimes.TryGetValue(key, out long timestamp))
        {
            _pingTimes.Remove(key);
            double latency = (double)(nowTicks - timestamp) / TimeSpan.TicksPerMillisecond;
            peerStats.LastLatencyMs = latency;
            RecordPingResult(peerStats, nowUtc, acked: true);

            LogUtil.LogDebug(
                $"Player {backwards_packet.ID} has round-trip latency {latency:F2} ms " +
                $"(loss: {peerStats.GetPacketLossPercent():F1}%, " +
                $"in: {peerStats.GetInboundBytesPerSecond(ThroughputWindowSeconds):F1} B/s, " +
                $"out: {peerStats.GetOutboundBytesPerSecond(ThroughputWindowSeconds):F1} B/s)." +
                $"in: {peerStats.GetInboundPacketsPerSecond(ThroughputWindowSeconds):F1} packets/s, " +
                $"out: {peerStats.GetOutboundPacketsPerSecond(ThroughputWindowSeconds):F1} packets/s)." 
            );
        }
        else
        {
            LogUtil.LogWarning($"Received backward ping packet with unknown PingId {backwards_packet.PingId} from player {backwards_packet.TargetId}.");
        }
    }
    //extra functions
    private void HandlePacketSent(SilklessPacket packet, int byteCount)
    {
        if (packet == null) return;
        DateTime nowUtc = DateTime.UtcNow;

        if (packet is ForwardPingPacket fwd && !string.IsNullOrEmpty(fwd.TargetId))
        {
            RecordSent(GetOrCreateStats(fwd.TargetId), nowUtc, byteCount);
            return;
        }

        if (packet is BackwardPingPacket bwd && !string.IsNullOrEmpty(bwd.TargetId))
        {
            RecordSent(GetOrCreateStats(bwd.TargetId), nowUtc, byteCount);
            return;
        }

        foreach (string playerId in _players)
        {
            RecordSent(GetOrCreateStats(playerId), nowUtc, byteCount);
        }
    }

    private void HandlePacketReceived(SilklessPacket packet, int byteCount)
    {
        if (string.IsNullOrEmpty(packet?.ID)) return;

        PlayerPingStats stats = GetOrCreateStats(packet.ID);
        RecordReceived(stats, DateTime.UtcNow, byteCount);
    }
    //end extra functions
    private void PruneTimedOutPings(long nowTicks, DateTime nowUtc)
    {
        List<(string PlayerId, int PingId)> timedOut = [];
        foreach (var entry in _pingTimes)
        {
            if (nowTicks - entry.Value > PingTimeoutTicks)
                timedOut.Add(entry.Key);
        }

        foreach (var key in timedOut)
        {
            _pingTimes.Remove(key);
            PlayerPingStats stats = GetOrCreateStats(key.PlayerId);
            RecordPingResult(stats, nowUtc, acked: false);
        }
    }

    private void PruneThroughputWindows(DateTime nowUtc)
    {
        TimeSpan maxAge = TimeSpan.FromSeconds(ThroughputWindowSeconds);
        foreach (PlayerPingStats stats in _statsByPlayer.Values)
        {
            while (stats.SentWindow.Count > 0 && nowUtc - stats.SentWindow.Peek().Timestamp > maxAge)
                stats.SentWindow.Dequeue();

            while (stats.ReceivedWindow.Count > 0 && nowUtc - stats.ReceivedWindow.Peek().Timestamp > maxAge)
                stats.ReceivedWindow.Dequeue();
        }
    }

    private static void RecordPingResult(PlayerPingStats stats, DateTime timestamp, bool acked)
    {
        stats.PingWindow.Enqueue((timestamp, acked));
        while (stats.PingWindow.Count > MaxPingWindowSize)
            stats.PingWindow.Dequeue();
    }

    private static void RecordSent(PlayerPingStats stats, DateTime timestamp, int bytes)
    {
        stats.PacketsSent++;
        stats.BytesSent += bytes;
        stats.SentWindow.Enqueue((timestamp, bytes));
    }

    private static void RecordReceived(PlayerPingStats stats, DateTime timestamp, int bytes)
    {
        stats.PacketsReceived++;
        stats.BytesReceived += bytes;
        stats.ReceivedWindow.Enqueue((timestamp, bytes));
    }

    private PlayerPingStats GetOrCreateStats(string playerId)
    {
        if (!_statsByPlayer.TryGetValue(playerId, out PlayerPingStats stats))
        {
            stats = new PlayerPingStats(playerId);
            _statsByPlayer[playerId] = stats;
        }
        return stats;
    }

    // Matches how SilklessAPI.Serialize writes key, ID, and public fields
    private static int EstimateSerializedSize(SilklessPacket packet)
    {
        int size = 0;
        string key = packet.GetType().Name;
        size += sizeof(int) + System.Text.Encoding.UTF8.GetByteCount(key);

        string senderId = packet.ID ?? SilklessAPI.GetId() ?? string.Empty;
        size += sizeof(int) + System.Text.Encoding.UTF8.GetByteCount(senderId);

        if (packet is ForwardPingPacket fwd)
        {
            size += sizeof(int) + System.Text.Encoding.UTF8.GetByteCount(fwd.TargetId ?? string.Empty);
            size += sizeof(int);
        }
        else if (packet is BackwardPingPacket bwd)
        {
            size += sizeof(int) + System.Text.Encoding.UTF8.GetByteCount(bwd.TargetId ?? string.Empty);
            size += sizeof(int);
        }

        // SilklessPacket.timestamp (DateTime) serialized via SilklessSerialization
        size += sizeof(long);
        return size;
    }

    protected override void Reset() { }
}