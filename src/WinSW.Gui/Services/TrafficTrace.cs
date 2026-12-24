using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace WinSW.Gui.Services
{
    /// <summary>What was counted between one <see cref="TrafficTrace.Drain"/> and the next.</summary>
    /// <param name="Counts">By process ID.</param>
    /// <param name="Elapsed">The time it was counted over.</param>
    /// <param name="Dropped">
    /// Events and buffers of events the session has lost since it began, for want of anywhere to
    /// put them. The two are not one unit; what matters is whether the number has grown.
    /// </param>
    /// <param name="Ended">The session is gone: something other than this console stopped it.</param>
    public sealed record TrafficDrain(IReadOnlyDictionary<int, TrafficCount> Counts, TimeSpan Elapsed, long Dropped, bool Ended);

    /// <summary>
    /// Counts what every process on the machine sends and receives, from the events the kernel's
    /// network provider writes for each send and receive.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Windows keeps no such figure per process. A process's I/O counters lump the network in with
    /// the disk; the per-connection statistics have to be switched on connection by connection,
    /// know nothing of UDP, and are gone with a connection that opened and closed between two
    /// looks. The events miss nothing, and are what Resource Monitor counts too. The price is that
    /// tracing takes an administrator, and that counting starts when the trace does: what went
    /// before cannot be had.
    /// </para>
    /// <para>
    /// A trace session belongs to the machine, not to the process that started it, and outlives a
    /// console that crashed. So it goes by a name each Windows session has one of, and starting
    /// stops whatever was left under that name first. One console runs per Windows session; a
    /// second one that does start counting ends the first one's session, which then says so
    /// (<see cref="TrafficDrain.Ended"/>).
    /// </para>
    /// </remarks>
    public sealed class TrafficTrace : IDisposable
    {
        /// <summary>
        /// Room for the longest session name and log file name there can be: what
        /// <see cref="TraceNative.ControlTraceW"/> writes back, whatever the session was given.
        /// </summary>
        private const int NameBytes = 1024 * sizeof(char);

        private readonly TrafficCounter counter = new();
        private readonly byte[] payload = new byte[TrafficEvent.MaxPayload];

        /// <summary>Held here for as long as the session calls it: the native side keeps only its address.</summary>
        private readonly TraceNative.EventRecordCallback callback;

        private ulong session;
        private ulong consumer;
        private long flushedAt = Stopwatch.GetTimestamp();
        private long drainedUpTo = Stopwatch.GetTimestamp();
        private volatile bool ended;
        private int disposed;

        private TrafficTrace() => this.callback = this.OnEvent;

        /// <summary>
        /// Starts counting. Throws <see cref="Win32Exception"/> with
        /// <see cref="TraceNative.ERROR_ACCESS_DENIED"/> for a user who may not trace, and with
        /// whatever else kept the session from starting.
        /// </summary>
        public static TrafficTrace Start() => Start(SessionName(CurrentWindowsSession()));

        /// <summary>The same under a name of the caller's; the tests keep clear of a running console's with it.</summary>
        internal static TrafficTrace Start(string name)
        {
            // Left by a console that ended without stopping it. Nothing there is the usual case,
            // and a refusal here is the same one StartTrace is about to give.
            Control(0, name, TraceNative.EVENT_TRACE_CONTROL_STOP, out _);

            var trace = new TrafficTrace();
            try
            {
                trace.Open(name);
                return trace;
            }
            catch
            {
                trace.Dispose();
                throw;
            }
        }

        internal static string SessionName(int windowsSession) =>
            "WinSW.Gui.Traffic." + windowsSession.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// Has the session hand over what it holds in its buffers, which it otherwise does once a
        /// second or as they fill. Without it two readings two seconds apart would cover anything
        /// from one second to three, and the rates would jump about while the traffic did not.
        /// The events arrive a moment later, on the consumer's thread.
        /// </summary>
        public void Flush()
        {
            Control(this.session, null, TraceNative.EVENT_TRACE_CONTROL_FLUSH, out _);
            this.flushedAt = Stopwatch.GetTimestamp();
        }

        /// <summary>Takes what has been counted up to the last <see cref="Flush"/>.</summary>
        public TrafficDrain Drain()
        {
            var elapsed = Stopwatch.GetElapsedTime(this.drainedUpTo, this.flushedAt);
            this.drainedUpTo = this.flushedAt;

            long dropped = Control(this.session, null, TraceNative.EVENT_TRACE_CONTROL_QUERY, out var properties) == TraceNative.ERROR_SUCCESS
                ? (long)properties.EventsLost + properties.RealTimeBuffersLost
                : 0;

            return new TrafficDrain(this.counter.Drain(), elapsed, dropped, this.ended);
        }

        /// <summary>Stops the session, which ends the consumer's thread as well.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref this.disposed, 1) != 0)
            {
                return;
            }

            // Not when the session is gone already. A handle is hardly more than the session's number,
            // and the number of one that was taken over is likely to be its successor's by now:
            // stopping it would end the other console's counting.
            if (this.session != 0 && !this.ended)
            {
                Control(this.session, null, TraceNative.EVENT_TRACE_CONTROL_STOP, out _);
            }

            if (this.consumer != 0)
            {
                TraceNative.CloseTrace(this.consumer);
            }
        }

        private static int CurrentWindowsSession()
        {
            using var self = Process.GetCurrentProcess();
            return self.SessionId;
        }

        private void Open(string name)
        {
            Check(StartSession(name, out this.session));

            Check(TraceNative.EnableTraceEx2(
                this.session,
                TrafficEvent.Provider,
                TraceNative.EVENT_CONTROL_CODE_ENABLE_PROVIDER,
                TraceNative.TRACE_LEVEL_INFORMATION,
                TrafficEvent.Keywords,
                0,
                0,
                IntPtr.Zero));

            IntPtr loggerName = Marshal.StringToHGlobalUni(name);
            try
            {
                var logFile = new TraceNative.EVENT_TRACE_LOGFILEW
                {
                    LoggerName = loggerName,
                    ProcessTraceMode = TraceNative.PROCESS_TRACE_MODE_REAL_TIME | TraceNative.PROCESS_TRACE_MODE_EVENT_RECORD,
                    EventRecordCallback = Marshal.GetFunctionPointerForDelegate(this.callback),
                };

                ulong opened = TraceNative.OpenTraceW(ref logFile);
                if (opened == TraceNative.INVALID_PROCESSTRACE_HANDLE)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }

                this.consumer = opened;
            }
            finally
            {
                Marshal.FreeHGlobal(loggerName);
            }

            new Thread(this.Consume) { IsBackground = true, Name = "Traffic trace" }.Start();
        }

        /// <summary>Inside ProcessTrace until the session ends, whoever ends it.</summary>
        private void Consume()
        {
            TraceNative.ProcessTrace(new[] { this.consumer }, 1, IntPtr.Zero, IntPtr.Zero);

            // Also what keeps this object, and with it the callback, alive until here.
            this.ended = true;
        }

        private void OnEvent(ref TraceNative.EVENT_RECORD record)
        {
            // The session opens with an event of its own, describing it.
            if (record.EventHeader.ProviderId != TrafficEvent.Provider || record.UserData == IntPtr.Zero)
            {
                return;
            }

            int length = Math.Min(record.UserDataLength, this.payload.Length);
            Marshal.Copy(record.UserData, this.payload, 0, length);
            if (TrafficEvent.TryParse(record.EventHeader.EventDescriptor.Id, this.payload.AsSpan(0, length), out var traffic))
            {
                this.counter.Add(traffic);
            }
        }

        private static int StartSession(string name, out ulong session)
        {
            IntPtr properties = AllocateProperties(new TraceNative.EVENT_TRACE_PROPERTIES
            {
                Wnode = new TraceNative.WNODE_HEADER
                {
                    Flags = TraceNative.WNODE_FLAG_TRACED_GUID,

                    // Time stamps from the performance counter. None are read, but a clock has to be named.
                    ClientContext = 1,
                },
                LogFileMode = TraceNative.EVENT_TRACE_REAL_TIME_MODE,

                // At least two buffers per processor, whatever is asked for. The ceiling, 16 MB, is
                // for a burst arriving faster than the consumer's thread is given time to run.
                BufferSize = 64,
                MaximumBuffers = 256,
                FlushTimer = 1,
            });

            try
            {
                return TraceNative.StartTraceW(out session, name, properties);
            }
            finally
            {
                Marshal.FreeHGlobal(properties);
            }
        }

        private static int Control(ulong session, string? name, uint controlCode, out TraceNative.EVENT_TRACE_PROPERTIES result)
        {
            int size = Marshal.SizeOf<TraceNative.EVENT_TRACE_PROPERTIES>();
            IntPtr properties = AllocateProperties(new TraceNative.EVENT_TRACE_PROPERTIES
            {
                // Both names are written back, so both need somewhere to go.
                LogFileNameOffset = (uint)(size + NameBytes),
            });

            try
            {
                int error = TraceNative.ControlTraceW(session, name, properties, controlCode);
                result = Marshal.PtrToStructure<TraceNative.EVENT_TRACE_PROPERTIES>(properties);
                return error;
            }
            finally
            {
                Marshal.FreeHGlobal(properties);
            }
        }

        /// <summary>
        /// The properties followed by zeroed room for the two names. StartTrace copies the session's
        /// name there itself, from its argument.
        /// </summary>
        private static IntPtr AllocateProperties(TraceNative.EVENT_TRACE_PROPERTIES properties)
        {
            int size = Marshal.SizeOf<TraceNative.EVENT_TRACE_PROPERTIES>();
            int total = size + (2 * NameBytes);
            properties.Wnode.BufferSize = (uint)total;
            properties.LoggerNameOffset = (uint)size;

            IntPtr buffer = Marshal.AllocHGlobal(total);
            Marshal.Copy(new byte[total], 0, buffer, total);
            Marshal.StructureToPtr(properties, buffer, fDeleteOld: false);
            return buffer;
        }

        private static void Check(int error)
        {
            if (error != TraceNative.ERROR_SUCCESS)
            {
                throw new Win32Exception(error);
            }
        }
    }
}
