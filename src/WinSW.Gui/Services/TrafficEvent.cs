using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace WinSW.Gui.Services
{
    /// <summary>Bytes a process sent and received.</summary>
    public readonly record struct TrafficBytes(long Sent, long Received)
    {
        public long Total => this.Sent + this.Received;

        public static TrafficBytes operator +(TrafficBytes left, TrafficBytes right) =>
            new(left.Sent + right.Sent, left.Received + right.Received);
    }

    /// <summary>
    /// What was sent and received, the part that never left the machine kept apart, so that
    /// whether it counts can be decided when the figures are shown.
    /// </summary>
    /// <param name="Network">To and from other machines.</param>
    /// <param name="Local">Between programs on this one; see <see cref="TrafficEvent.IsLocal"/>.</param>
    public readonly record struct TrafficCount(TrafficBytes Network, TrafficBytes Local)
    {
        public TrafficBytes Shown(bool includeLocal) => includeLocal ? this.Network + this.Local : this.Network;

        public static TrafficCount operator +(TrafficCount left, TrafficCount right) =>
            new(left.Network + right.Network, left.Local + right.Local);

        /// <summary>What there is here that <paramref name="other"/> does not account for.</summary>
        public TrafficCount Beyond(TrafficCount other)
        {
            return new TrafficCount(Rest(this.Network, other.Network), Rest(this.Local, other.Local));

            static TrafficBytes Rest(TrafficBytes of, TrafficBytes less) =>
                new(Math.Max(0, of.Sent - less.Sent), Math.Max(0, of.Received - less.Received));
        }
    }

    /// <summary>
    /// One send or receive, as the kernel's network provider reports it.
    /// </summary>
    /// <param name="ProcessId">The process the connection or socket belongs to.</param>
    /// <param name="Size">Bytes of data, without the TCP, UDP and IP headers around them.</param>
    /// <param name="IsSend">Sent rather than received.</param>
    /// <param name="IsLocal">
    /// Between programs on this machine: over the loopback address, or from one of its addresses to
    /// the same one. It goes through no network card, so it is not network use in the sense anyone
    /// paying for a line means it — and it is counted on both sides, once as sent by the one
    /// program and once as received by the other.
    /// </param>
    public readonly record struct TrafficEvent(int ProcessId, uint Size, bool IsSend, bool IsLocal)
    {
        /// <summary>Microsoft-Windows-Kernel-Network, on every Windows since 7.</summary>
        internal static readonly Guid Provider = new("7dd42a49-5329-4832-8dfd-43d979153a88");

        /// <summary>Its two keywords: IPv4 (0x10) and IPv6 (0x20).</summary>
        internal const ulong Keywords = 0x10 | 0x20;

        /// <summary>The most of an event that is read: two IDs and two IPv6 addresses.</summary>
        internal const int MaxPayload = 40;

        /// <summary>
        /// Reads an event of the provider. False for the ones that carry no data: connections made
        /// and closed, failures, and retransmissions — and "protocol copied data on behalf of
        /// user" (18 and 34), which reports bytes a receive has already been counted for.
        /// </summary>
        /// <remarks>
        /// Every event read here begins the same way: the process ID and the size, 32 bits each,
        /// then the remote and the local address, of 4 bytes or 16. The process is taken from
        /// there and not from the event's header, which names whatever process the kernel happened
        /// to be running when the packet came in.
        /// </remarks>
        public static bool TryParse(int eventId, ReadOnlySpan<byte> payload, out TrafficEvent parsed)
        {
            parsed = default;

            bool isSend;
            int addressLength;
            switch (eventId)
            {
                // TCP and UDP over IPv4.
                case 10 or 42:
                    (isSend, addressLength) = (true, 4);
                    break;
                case 11 or 43:
                    (isSend, addressLength) = (false, 4);
                    break;

                // TCP and UDP over IPv6.
                case 26 or 58:
                    (isSend, addressLength) = (true, 16);
                    break;
                case 27 or 59:
                    (isSend, addressLength) = (false, 16);
                    break;
                default:
                    return false;
            }

            if (payload.Length < 8 + (2 * addressLength))
            {
                return false;
            }

            var remote = payload.Slice(8, addressLength);
            var local = payload.Slice(8 + addressLength, addressLength);
            parsed = new TrafficEvent(
                BinaryPrimitives.ReadInt32LittleEndian(payload),
                BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]),
                isSend,
                IsLoopback(remote) || IsLoopback(local) || (remote.SequenceEqual(local) && remote.ContainsAnyExcept((byte)0)));
            return true;
        }

        /// <summary>127.0.0.0/8, ::1, or the former written as an IPv6 address; in network order.</summary>
        private static bool IsLoopback(ReadOnlySpan<byte> address)
        {
            if (address.Length == 4)
            {
                return address[0] == 127;
            }

            // ::ffff:127.x.x.x, which a socket serving both families sees an IPv4 client as.
            if (address[..10].ContainsAnyExcept((byte)0))
            {
                return false;
            }

            return address[10] == 0xFF && address[11] == 0xFF
                ? address[12] == 127
                : !address[10..15].ContainsAnyExcept((byte)0) && address[15] == 1;
        }
    }

    /// <summary>
    /// Adds events up per process, on the thread they arrive on, until somebody takes the sum.
    /// </summary>
    internal sealed class TrafficCounter
    {
        private readonly object gate = new();
        private Dictionary<int, TrafficCount> counts = new();

        public void Add(in TrafficEvent traffic)
        {
            var bytes = traffic.IsSend ? new TrafficBytes(traffic.Size, 0) : new TrafficBytes(0, traffic.Size);

            lock (this.gate)
            {
                ref var count = ref CollectionsMarshal.GetValueRefOrAddDefault(this.counts, traffic.ProcessId, out _);
                count += traffic.IsLocal ? new TrafficCount(default, bytes) : new TrafficCount(bytes, default);
            }
        }

        /// <summary>What each process sent and received since this was last called.</summary>
        public IReadOnlyDictionary<int, TrafficCount> Drain()
        {
            lock (this.gate)
            {
                var drained = this.counts;
                this.counts = new Dictionary<int, TrafficCount>();
                return drained;
            }
        }
    }
}
