using System;
using System.Buffers.Binary;
using System.Linq;
using System.Net;
using WinSW.Gui.Services;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>
    /// Reading the kernel network provider's events, built here byte by byte as its manifest lays
    /// them out. That Windows does deliver them so is <see cref="TrafficTraceTests"/>' to say.
    /// </summary>
    public class TrafficEventTests
    {
        [Theory]
        [InlineData(10, true, "203.0.113.7", "192.168.1.20")]
        [InlineData(11, false, "203.0.113.7", "192.168.1.20")]
        [InlineData(42, true, "203.0.113.7", "192.168.1.20")]
        [InlineData(43, false, "203.0.113.7", "192.168.1.20")]
        [InlineData(26, true, "2001:db8::7", "2001:db8::20")]
        [InlineData(27, false, "2001:db8::7", "2001:db8::20")]
        [InlineData(58, true, "2001:db8::7", "2001:db8::20")]
        [InlineData(59, false, "2001:db8::7", "2001:db8::20")]
        public void ASendOrReceiveIsReadWithItsProcessAndSize(int eventId, bool isSend, string remote, string local)
        {
            Assert.True(TrafficEvent.TryParse(eventId, Payload(4312, 1460, remote, local), out var traffic));

            Assert.Equal(new TrafficEvent(4312, 1460, isSend, IsLocal: false), traffic);
        }

        /// <summary>
        /// Connections, failures and retransmissions; and 18 and 34, which report bytes a receive was
        /// already counted for: reading those as well would count such data twice.
        /// </summary>
        [Theory]
        [InlineData(12)]
        [InlineData(13)]
        [InlineData(14)]
        [InlineData(15)]
        [InlineData(16)]
        [InlineData(17)]
        [InlineData(18)]
        [InlineData(28)]
        [InlineData(30)]
        [InlineData(34)]
        [InlineData(49)]
        [InlineData(0)]
        public void AnyOtherEventIsNotTraffic(int eventId)
        {
            Assert.False(TrafficEvent.TryParse(eventId, Payload(4312, 1460, "2001:db8::7", "2001:db8::20"), out _));
        }

        [Theory]
        [InlineData(10, "127.0.0.1", "127.0.0.1", true)]
        [InlineData(10, "127.0.0.53", "127.0.0.1", true)]
        [InlineData(26, "::1", "::1", true)]
        [InlineData(26, "::ffff:127.0.0.1", "::ffff:127.0.0.1", true)]

        // Its own address: just as little on the wire.
        [InlineData(10, "192.168.1.20", "192.168.1.20", true)]
        [InlineData(26, "2001:db8::20", "2001:db8::20", true)]

        // Addresses that only resemble the loopback one, and another machine on the same network.
        [InlineData(10, "10.127.0.1", "192.168.1.20", false)]
        [InlineData(10, "192.168.1.21", "192.168.1.20", false)]
        [InlineData(26, "2001:db8::1", "2001:db8::20", false)]
        [InlineData(26, "::ffff:10.0.0.1", "::ffff:10.0.0.2", false)]

        // A socket bound to no address says nothing about where the data went.
        [InlineData(42, "0.0.0.0", "0.0.0.0", false)]
        [InlineData(58, "::", "::", false)]
        public void TrafficThatStaysOnTheMachineIsToldApart(int eventId, string remote, string local, bool isLocal)
        {
            Assert.True(TrafficEvent.TryParse(eventId, Payload(4312, 100, remote, local), out var traffic));

            Assert.Equal(isLocal, traffic.IsLocal);
        }

        /// <summary>An event cut short is left out rather than read past its end.</summary>
        [Theory]
        [InlineData(10, 16)]
        [InlineData(26, 40)]
        public void AnEventTooShortForItsAddressesIsLeftOut(int eventId, int needed)
        {
            Assert.True(needed <= TrafficEvent.MaxPayload);
            Assert.True(TrafficEvent.TryParse(eventId, new byte[needed], out _));
            Assert.False(TrafficEvent.TryParse(eventId, new byte[needed - 1], out _));
            Assert.False(TrafficEvent.TryParse(eventId, ReadOnlySpan<byte>.Empty, out _));
        }

        [Fact]
        public void TheCounterAddsUpPerProcessAndStartsOverWhenDrained()
        {
            var counter = new TrafficCounter();
            counter.Add(new TrafficEvent(1, 100, IsSend: true, IsLocal: false));
            counter.Add(new TrafficEvent(1, 20, IsSend: true, IsLocal: false));
            counter.Add(new TrafficEvent(1, 3, IsSend: false, IsLocal: false));
            counter.Add(new TrafficEvent(1, 7, IsSend: false, IsLocal: true));
            counter.Add(new TrafficEvent(2, uint.MaxValue, IsSend: true, IsLocal: false));
            counter.Add(new TrafficEvent(2, uint.MaxValue, IsSend: true, IsLocal: false));

            var drained = counter.Drain();

            Assert.Equal(new[] { 1, 2 }, drained.Keys.OrderBy(id => id));
            Assert.Equal(new TrafficCount(new TrafficBytes(120, 3), new TrafficBytes(0, 7)), drained[1]);
            Assert.Equal(2L * uint.MaxValue, drained[2].Network.Sent);
            Assert.Empty(counter.Drain());
        }

        [Fact]
        public void LocalTrafficCountsOnlyWhenAskedFor()
        {
            var count = new TrafficCount(new TrafficBytes(100, 10), new TrafficBytes(5, 1));

            Assert.Equal(new TrafficBytes(100, 10), count.Shown(includeLocal: false));
            Assert.Equal(new TrafficBytes(105, 11), count.Shown(includeLocal: true));
        }

        /// <summary>Process ID, size, remote and local address, ports, then what is not read.</summary>
        private static byte[] Payload(int processId, uint size, string remote, string local)
        {
            var head = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(head, processId);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), size);

            return head
                .Concat(IPAddress.Parse(remote).GetAddressBytes())
                .Concat(IPAddress.Parse(local).GetAddressBytes())
                .Concat(new byte[] { 0x01, 0xBB, 0xC3, 0x50, 0, 0, 0, 0, 0, 0, 0, 0 })
                .ToArray();
        }
    }
}
