using System;
using System.Runtime.InteropServices;

namespace WinSW.Gui.Services
{
    /// <summary>
    /// The event tracing calls <see cref="TrafficTrace"/> is made of. Apart from
    /// <see cref="NativeMethods"/>, whose calls all succeed for a standard user: controlling a
    /// trace session takes an administrator, or a member of Performance Log Users.
    /// </summary>
    /// <remarks>
    /// Every structure here is blittable and laid out as evntrace.h and evntcons.h lay it out, so
    /// that it is handed over in place. A field out of step is read as garbage or corrupts memory
    /// rather than failing, which is why the tests hold each one to its size.
    /// </remarks>
    internal static class TraceNative
    {
        internal const int ERROR_SUCCESS = 0;
        internal const int ERROR_ACCESS_DENIED = 5;

        internal const uint WNODE_FLAG_TRACED_GUID = 0x00020000;
        internal const uint EVENT_TRACE_REAL_TIME_MODE = 0x00000100;

        internal const uint PROCESS_TRACE_MODE_REAL_TIME = 0x00000100;
        internal const uint PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;

        internal const uint EVENT_TRACE_CONTROL_QUERY = 0;
        internal const uint EVENT_TRACE_CONTROL_STOP = 1;
        internal const uint EVENT_TRACE_CONTROL_FLUSH = 3;

        internal const uint EVENT_CONTROL_CODE_ENABLE_PROVIDER = 1;
        internal const byte TRACE_LEVEL_INFORMATION = 4;

        /// <summary>What OpenTrace returns when it fails, on 64-bit Windows: INVALID_HANDLE_VALUE.</summary>
        internal const ulong INVALID_PROCESSTRACE_HANDLE = ulong.MaxValue;

        /// <summary>Called on the thread inside <see cref="ProcessTrace"/>, once per event.</summary>
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        internal delegate void EventRecordCallback(ref EVENT_RECORD record);

        [StructLayout(LayoutKind.Sequential)]
        internal struct WNODE_HEADER
        {
            public uint BufferSize;
            public uint ProviderId;
            public ulong HistoricalContext;
            public long TimeStamp;
            public Guid Guid;
            public uint ClientContext;
            public uint Flags;
        }

        /// <summary>Followed in memory by room for the session's name, at <see cref="LoggerNameOffset"/>.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct EVENT_TRACE_PROPERTIES
        {
            public WNODE_HEADER Wnode;

            /// <summary>In kilobytes.</summary>
            public uint BufferSize;
            public uint MinimumBuffers;
            public uint MaximumBuffers;
            public uint MaximumFileSize;
            public uint LogFileMode;

            /// <summary>In seconds.</summary>
            public uint FlushTimer;
            public uint EnableFlags;
            public int AgeLimit;
            public uint NumberOfBuffers;
            public uint FreeBuffers;
            public uint EventsLost;
            public uint BuffersWritten;
            public uint LogBuffersLost;
            public uint RealTimeBuffersLost;
            public IntPtr LoggerThreadId;
            public uint LogFileNameOffset;
            public uint LoggerNameOffset;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct EVENT_TRACE_HEADER
        {
            public ushort Size;
            public ushort FieldTypeFlags;
            public uint Version;
            public uint ThreadId;
            public uint ProcessId;
            public long TimeStamp;
            public Guid Guid;
            public ulong ProcessorTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct EVENT_TRACE
        {
            public EVENT_TRACE_HEADER Header;
            public uint InstanceId;
            public uint ParentInstanceId;
            public Guid ParentGuid;
            public IntPtr MofData;
            public uint MofLength;
            public uint ClientContext;
        }

        /// <summary>Not read here; it only has to take up its 172 bytes, aligned to four.</summary>
        [StructLayout(LayoutKind.Sequential, Size = 172)]
        internal struct TIME_ZONE_INFORMATION
        {
            public int Bias;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct TRACE_LOGFILE_HEADER
        {
            public uint BufferSize;
            public uint Version;
            public uint ProviderVersion;
            public uint NumberOfProcessors;
            public long EndTime;
            public uint TimerResolution;
            public uint MaximumFileSize;
            public uint LogFileMode;
            public uint BuffersWritten;
            public Guid LogInstanceGuid;
            public IntPtr LoggerName;
            public IntPtr LogFileName;
            public TIME_ZONE_INFORMATION TimeZone;
            public long BootTime;
            public long PerfFreq;
            public long StartTime;
            public uint ReservedFlags;
            public uint BuffersLost;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct EVENT_TRACE_LOGFILEW
        {
            public IntPtr LogFileName;
            public IntPtr LoggerName;
            public long CurrentTime;
            public uint BuffersRead;
            public uint ProcessTraceMode;
            public EVENT_TRACE CurrentEvent;
            public TRACE_LOGFILE_HEADER LogfileHeader;
            public IntPtr BufferCallback;
            public uint BufferSize;
            public uint Filled;
            public uint EventsLost;
            public IntPtr EventRecordCallback;
            public uint IsKernelTrace;
            public IntPtr Context;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct EVENT_DESCRIPTOR
        {
            public ushort Id;
            public byte Version;
            public byte Channel;
            public byte Level;
            public byte Opcode;
            public ushort Task;
            public ulong Keyword;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct EVENT_HEADER
        {
            public ushort Size;
            public ushort HeaderType;
            public ushort Flags;
            public ushort EventProperty;
            public uint ThreadId;
            public uint ProcessId;
            public long TimeStamp;
            public Guid ProviderId;
            public EVENT_DESCRIPTOR EventDescriptor;
            public ulong ProcessorTime;
            public Guid ActivityId;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct EVENT_RECORD
        {
            public EVENT_HEADER EventHeader;

            /// <summary>ETW_BUFFER_CONTEXT, of which nothing is read.</summary>
            public uint BufferContext;
            public ushort ExtendedDataCount;
            public ushort UserDataLength;
            public IntPtr ExtendedData;
            public IntPtr UserData;
            public IntPtr UserContext;
        }

        // These return their error code rather than setting the last error, except OpenTraceW.

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        internal static extern int StartTraceW(out ulong session, string name, IntPtr properties);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        internal static extern int ControlTraceW(ulong session, string? name, IntPtr properties, uint controlCode);

        [DllImport("advapi32.dll")]
        internal static extern int EnableTraceEx2(ulong session, in Guid provider, uint controlCode, byte level, ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, IntPtr parameters);

        [DllImport("advapi32.dll", SetLastError = true)]
        internal static extern ulong OpenTraceW(ref EVENT_TRACE_LOGFILEW logFile);

        /// <summary>Delivers events until the session ends or the trace is closed; does not return before.</summary>
        [DllImport("advapi32.dll")]
        internal static extern int ProcessTrace([In] ulong[] traces, uint count, IntPtr startTime, IntPtr endTime);

        [DllImport("advapi32.dll")]
        internal static extern int CloseTrace(ulong trace);
    }
}
