using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Warden.Tests
{
    public class NetworkUsageTests
    {
        private static byte[] Event(uint pid, uint size, byte[] daddr, byte[] saddr)
        {
            var head = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(head, pid);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), size);
            return head.Concat(daddr).Concat(saddr).Concat(new byte[4]).ToArray();
        }

        private static readonly byte[] Local4 = { 192, 168, 1, 5 }, Remote4 = { 8, 8, 8, 8 };
        private static byte[] V6(byte first, byte last) { var a = new byte[16]; a[0] = first; a[15] = last; return a; }

        [Theory]
        [InlineData(10, true)]
        [InlineData(11, false)]
        [InlineData(42, true)]
        [InlineData(43, false)]
        public void Parses_Ipv4(ushort id, bool isSend)
        {
            Assert.True(NetworkEvent.TryParse(id, Event(1234, 1460, Remote4, Local4), out uint pid, out uint size, out bool send));
            Assert.Equal((1234u, 1460u, isSend), (pid, size, send));
        }

        [Theory]
        [InlineData(26, true)]
        [InlineData(27, false)]
        [InlineData(58, true)]
        [InlineData(59, false)]
        public void Parses_Ipv6(ushort id, bool isSend)
        {
            Assert.True(NetworkEvent.TryParse(id, Event(7, 900, V6(0x20, 1), V6(0x20, 2)), out uint pid, out uint size, out bool send));
            Assert.Equal((7u, 900u, isSend), (pid, size, send));
        }

        [Fact]
        public void Ignores_Loopback_Unknown_And_Truncated()
        {
            Assert.False(NetworkEvent.TryParse(10, Event(1, 100, new byte[] { 127, 0, 0, 1 }, new byte[] { 127, 0, 0, 1 }), out _, out _, out _));
            Assert.False(NetworkEvent.TryParse(10, Event(1, 100, Local4, Local4), out _, out _, out _));
            Assert.False(NetworkEvent.TryParse(26, Event(1, 100, V6(0, 1), V6(0, 1)), out _, out _, out _));
            Assert.False(NetworkEvent.TryParse(18, Event(1, 100, Remote4, Local4), out _, out _, out _));   // kopyalama: çift sayım olur
            Assert.False(NetworkEvent.TryParse(10, new byte[10], out _, out _, out _));
        }

        // ── Ping sıçramaları ────────────────────────────────────────────

        private DateTime _now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        private readonly PingSpikeTracker _tracker = new();
        private readonly List<PingIncident> _incidents = new();

        private void Feed(int count, double? ping, double downMbps = 0.2, double? gateway = 1, string app = "Game")
        {
            for (int i = 0; i < count; i++)
            {
                _now = _now.AddSeconds(1);
                double down = downMbps * 1e6 / 8;
                var started = _tracker.Add(new NetworkSample(_now, down, 1000, down, 1000, new PingResult(ping), new PingResult(gateway),
                                                             new[] { new NetworkTopApp(app, down, 1000) }));
                if (started != null) _incidents.Add(started);
            }
        }

        [Fact]
        public void SteadyPing_And_SingleLatePacket_AreNotSpikes()
        {
            Feed(30, 40);
            Feed(1, 400);
            Feed(30, 45);
            Assert.Empty(_incidents);
        }

        [Fact]
        public void Spike_HasDuration_Peak_And_Ends()
        {
            Feed(30, 40);
            Feed(5, 200);
            Assert.True(Assert.Single(_incidents).Ongoing);
            Feed(5, 40);
            var i = Assert.Single(_incidents);
            Assert.False(i.Ongoing);
            Assert.Equal((40d, 200d, 5, 0), (i.BaselineMs, i.PeakMs, i.Samples, i.Lost));
        }

        [Fact]
        public void TrafficThatAppearsWithTheSpike_IsBlamed_EvenOnASlowLine()
        {
            Feed(30, 80);
            Feed(10, null, downMbps: 3, app: "Steam");
            var i = Assert.Single(_incidents);
            Assert.Equal(PingCause.AppTraffic, i.Cause);
            Assert.Equal("Steam", i.Top[0].Name);
            Assert.Equal(10, i.Lost);
        }

        [Fact]
        public void TrafficTheLineAlreadyCarriedFine_IsNotBlamed()
        {
            Feed(5, 40, downMbps: 90);
            Feed(30, 40);
            Feed(10, 200, downMbps: 5);
            Assert.Equal(PingCause.Upstream, Assert.Single(_incidents).Cause);
        }

        [Fact]
        public void SlowRouter_PointsToLocalNetwork()
        {
            Feed(30, 40);
            Feed(10, 200, gateway: 150);
            Assert.Equal(PingCause.LocalNetwork, Assert.Single(_incidents).Cause);
        }

        [Fact]
        public void RouterThatNeverAnswers_IsNotBlamed()
        {
            Feed(30, 40, gateway: null);
            Feed(10, 200, gateway: null);
            Assert.Equal(PingCause.Upstream, Assert.Single(_incidents).Cause);
        }

        [Fact]
        public void Sleep_EndsTheIncident()
        {
            Feed(30, 40);
            Feed(3, 200);
            _now = _now.AddHours(1);
            Feed(1, 200);
            var i = Assert.Single(_incidents);
            Assert.False(i.Ongoing);
            Assert.True(i.EndUtc - i.StartUtc < TimeSpan.FromSeconds(5));
        }
    }
}
