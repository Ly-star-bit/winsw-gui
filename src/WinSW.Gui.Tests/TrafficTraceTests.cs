using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WinSW.Gui.Services;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>
    /// The trace itself. The layouts can be checked anywhere; the rest needs Windows and an
    /// administrator, which the build machine is, and passes without looking elsewhere.
    /// </summary>
    public class TrafficTraceTests
    {
        /// <summary>The sizes evntrace.h and evntcons.h give these on 64-bit Windows, which is all the console is built for.</summary>
        [Fact]
        public void TheStructuresAreLaidOutAsWindowsLaysThemOut()
        {
            Assert.Equal(8, IntPtr.Size);

            Assert.Equal(48, Marshal.SizeOf<TraceNative.WNODE_HEADER>());
            Assert.Equal(120, Marshal.SizeOf<TraceNative.EVENT_TRACE_PROPERTIES>());
            Assert.Equal(48, Marshal.SizeOf<TraceNative.EVENT_TRACE_HEADER>());
            Assert.Equal(88, Marshal.SizeOf<TraceNative.EVENT_TRACE>());
            Assert.Equal(172, Marshal.SizeOf<TraceNative.TIME_ZONE_INFORMATION>());
            Assert.Equal(280, Marshal.SizeOf<TraceNative.TRACE_LOGFILE_HEADER>());
            Assert.Equal(448, Marshal.SizeOf<TraceNative.EVENT_TRACE_LOGFILEW>());
            Assert.Equal(16, Marshal.SizeOf<TraceNative.EVENT_DESCRIPTOR>());
            Assert.Equal(80, Marshal.SizeOf<TraceNative.EVENT_HEADER>());
            Assert.Equal(112, Marshal.SizeOf<TraceNative.EVENT_RECORD>());
        }

        [Theory]
        [InlineData(typeof(TraceNative.EVENT_TRACE_PROPERTIES), nameof(TraceNative.EVENT_TRACE_PROPERTIES.LogFileMode), 64)]
        [InlineData(typeof(TraceNative.EVENT_TRACE_PROPERTIES), nameof(TraceNative.EVENT_TRACE_PROPERTIES.FlushTimer), 68)]
        [InlineData(typeof(TraceNative.EVENT_TRACE_PROPERTIES), nameof(TraceNative.EVENT_TRACE_PROPERTIES.EventsLost), 88)]
        [InlineData(typeof(TraceNative.EVENT_TRACE_PROPERTIES), nameof(TraceNative.EVENT_TRACE_PROPERTIES.RealTimeBuffersLost), 100)]
        [InlineData(typeof(TraceNative.EVENT_TRACE_PROPERTIES), nameof(TraceNative.EVENT_TRACE_PROPERTIES.LoggerNameOffset), 116)]
        [InlineData(typeof(TraceNative.EVENT_TRACE_LOGFILEW), nameof(TraceNative.EVENT_TRACE_LOGFILEW.LoggerName), 8)]
        [InlineData(typeof(TraceNative.EVENT_TRACE_LOGFILEW), nameof(TraceNative.EVENT_TRACE_LOGFILEW.ProcessTraceMode), 28)]
        [InlineData(typeof(TraceNative.EVENT_TRACE_LOGFILEW), nameof(TraceNative.EVENT_TRACE_LOGFILEW.LogfileHeader), 120)]
        [InlineData(typeof(TraceNative.EVENT_TRACE_LOGFILEW), nameof(TraceNative.EVENT_TRACE_LOGFILEW.EventRecordCallback), 424)]
        [InlineData(typeof(TraceNative.EVENT_HEADER), nameof(TraceNative.EVENT_HEADER.ProviderId), 24)]
        [InlineData(typeof(TraceNative.EVENT_HEADER), nameof(TraceNative.EVENT_HEADER.EventDescriptor), 40)]
        [InlineData(typeof(TraceNative.EVENT_RECORD), nameof(TraceNative.EVENT_RECORD.UserDataLength), 86)]
        [InlineData(typeof(TraceNative.EVENT_RECORD), nameof(TraceNative.EVENT_RECORD.UserData), 96)]
        public void TheFieldsThatAreUsedAreWhereWindowsPutsThem(Type structure, string field, int offset)
        {
            Assert.Equal(offset, (int)Marshal.OffsetOf(structure, field));
        }

        /// <summary>
        /// Sends a megabyte to itself and finds it counted, both ways, as this process's and as local.
        /// At least a megabyte: the test host has connections of its own.
        /// </summary>
        [Fact]
        public async Task WhatThisProcessSendsAndReceivesIsCounted()
        {
            const int Size = 1024 * 1024;

            using var trace = TryStart("WinSW.Gui.Tests.Traffic.Counted");
            if (trace is null)
            {
                return;
            }

            await SendToSelfAsync(Size);

            var counted = default(TrafficCount);
            var waited = Stopwatch.StartNew();
            while ((counted.Local.Sent < Size || counted.Local.Received < Size) && waited.Elapsed < TimeSpan.FromSeconds(20))
            {
                trace.Flush();
                Thread.Sleep(200);

                var drain = trace.Drain();
                Assert.False(drain.Ended);
                if (drain.Counts.TryGetValue(Environment.ProcessId, out var count))
                {
                    counted += count;
                }
            }

            Assert.True(counted.Local.Sent >= Size, $"{counted.Local.Sent} bytes counted as sent");
            Assert.True(counted.Local.Received >= Size, $"{counted.Local.Received} bytes counted as received");
        }

        /// <summary>
        /// A console that crashed leaves its session behind, and the next one has to get past it; the
        /// one that had it, if it is still there, learns that it no longer has.
        /// </summary>
        [Fact]
        public void StartingAgainTakesTheSessionOver()
        {
            const string Name = "WinSW.Gui.Tests.Traffic.TakenOver";

            using var first = TryStart(Name);
            if (first is null)
            {
                return;
            }

            using var second = TrafficTrace.Start(Name);

            Assert.True(SpinWait.SpinUntil(() => first.Drain().Ended, TimeSpan.FromSeconds(20)));
            Assert.False(second.Drain().Ended);

            // And lets it be: the handle it still holds may be the second one's by now.
            first.Dispose();
            Assert.False(SpinWait.SpinUntil(() => second.Drain().Ended, TimeSpan.FromSeconds(2)));
        }

        private static TrafficTrace? TryStart(string name)
        {
            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

            try
            {
                return TrafficTrace.Start(name);
            }
            catch (Win32Exception e) when (e.NativeErrorCode == TraceNative.ERROR_ACCESS_DENIED && !Elevation.IsElevated)
            {
                return null;
            }
        }

        private static async Task SendToSelfAsync(int size)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                using var client = new TcpClient();
                var accepting = listener.AcceptTcpClientAsync();
                await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
                using var server = await accepting;

                var sending = client.GetStream().WriteAsync(new byte[size]).AsTask();
                await server.GetStream().ReadExactlyAsync(new byte[size]);
                await sending;
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
