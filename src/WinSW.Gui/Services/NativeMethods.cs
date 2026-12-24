using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace WinSW.Gui.Services
{
    /// <summary>
    /// The handful of Win32 calls the GUI needs. All of them are query-only and succeed for
    /// a standard user; anything that mutates a service goes through the elevated wrapper.
    /// </summary>
    internal static class NativeMethods
    {
        internal const int SC_MANAGER_CONNECT = 0x0001;
        internal const int SERVICE_QUERY_STATUS = 0x0004;
        internal const int SC_STATUS_PROCESS_INFO = 0;
        internal const int ERROR_INSUFFICIENT_BUFFER = 122;
        internal const int ERROR_CANCELLED = 1223;

        [StructLayout(LayoutKind.Sequential)]
        internal struct SERVICE_STATUS_PROCESS
        {
            public int ServiceType;
            public int CurrentState;
            public int ControlsAccepted;
            public int Win32ExitCode;
            public int ServiceSpecificExitCode;
            public int CheckPoint;
            public int WaitHint;
            public int ProcessId;
            public int ServiceFlags;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, int access);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, int access);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool QueryServiceStatusEx(IntPtr service, int infoLevel, IntPtr buffer, int bufferSize, out int bytesNeeded);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseServiceHandle(IntPtr handle);

        /// <summary>
        /// Connects to the service control manager for querying. Zero when it refused, which
        /// the caller treats as every service being unanswerable rather than as an error.
        /// </summary>
        internal static IntPtr OpenServiceManager() => OpenSCManagerW(null, null, SC_MANAGER_CONNECT);

        /// <summary>
        /// Reads the full SERVICE_STATUS_PROCESS: state, hosting process and the exit codes
        /// the service left behind the last time it stopped.
        /// </summary>
        /// <param name="manager">
        /// A connection from <see cref="OpenServiceManager"/>. Taken rather than made here so
        /// that a pass over every service costs one connection, not one per service: the
        /// connection is a round trip to services.exe of its own, before the query.
        /// </param>
        internal static bool TryQueryServiceStatus(IntPtr manager, string serviceName, out SERVICE_STATUS_PROCESS status)
        {
            status = default;

            if (manager == IntPtr.Zero)
            {
                return false;
            }

            IntPtr service = OpenServiceW(manager, serviceName, SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                int size = Marshal.SizeOf<SERVICE_STATUS_PROCESS>();
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (!QueryServiceStatusEx(service, SC_STATUS_PROCESS_INFO, buffer, size, out _))
                    {
                        return false;
                    }

                    status = Marshal.PtrToStructure<SERVICE_STATUS_PROCESS>(buffer);
                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }

        /// <summary>
        /// True only when the service control manager answers that there is no such service. A
        /// connection that could not be made and a service that may not be asked are both false.
        /// </summary>
        internal static bool IsServiceMissing(IntPtr manager, string serviceName)
        {
            if (manager == IntPtr.Zero)
            {
                return false;
            }

            IntPtr service = OpenServiceW(manager, serviceName, SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero)
            {
                return Marshal.GetLastWin32Error() == ServiceByName.DoesNotExist;
            }

            CloseServiceHandle(service);
            return false;
        }

        /// <summary>ERROR_SERVICE_SPECIFIC_ERROR: the real code is in ServiceSpecificExitCode.</summary>
        internal const int ERROR_SERVICE_SPECIFIC_ERROR = 1066;

        /// <summary>
        /// ERROR_SERVICE_NEVER_STARTED: the exit code the service control manager holds for a
        /// service nobody has started since the machine booted. Not a failure.
        /// </summary>
        internal const int ERROR_SERVICE_NEVER_STARTED = 1077;

        // Service configuration ----------------------------------------------
        //
        // What services.msc shows on the Recovery tab, and the delayed flag of an automatic
        // start. Querying a service's configuration is a right a standard user holds over every
        // service, as reading its state is; changing it is not, and goes through sc.exe elevated.

        internal const int SERVICE_QUERY_CONFIG = 0x0001;

        /// <summary>SERVICE_CONFIG_FAILURE_ACTIONS: a SERVICE_FAILURE_ACTIONSW, with its actions after it in the same buffer.</summary>
        internal const int SERVICE_CONFIG_FAILURE_ACTIONS = 2;

        /// <summary>SERVICE_CONFIG_DELAYED_AUTO_START_INFO: one BOOL.</summary>
        internal const int SERVICE_CONFIG_DELAYED_AUTO_START_INFO = 3;

        /// <summary>SERVICE_CONFIG_FAILURE_ACTIONS_FLAG: one BOOL, "enable actions for stops with errors".</summary>
        internal const int SERVICE_CONFIG_FAILURE_ACTIONS_FLAG = 4;

        /// <summary>
        /// SERVICE_FAILURE_ACTIONSW. The strings and the actions are pointers into the buffer the
        /// structure was read from, and are read before that buffer is freed.
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct SERVICE_FAILURE_ACTIONS
        {
            /// <summary>In seconds; INFINITE when the count never resets.</summary>
            public uint ResetPeriod;

            public IntPtr RebootMessage;
            public IntPtr Command;
            public int ActionCount;
            public IntPtr Actions;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct SC_ACTION
        {
            public int Type;

            /// <summary>In milliseconds.</summary>
            public uint Delay;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool QueryServiceConfig2W(IntPtr service, int infoLevel, IntPtr buffer, int bufferSize, out int bytesNeeded);

        /// <summary>
        /// Reads a service's failure actions and whether its automatic start is delayed, over a
        /// connection from <see cref="OpenServiceManager"/>. What could not be read is null: an
        /// unanswered question is not an answer of "none".
        /// </summary>
        internal static void QueryRecovery(IntPtr manager, string serviceName, out RecoverySettings? recovery, out bool? delayedAutoStart)
        {
            recovery = null;
            delayedAutoStart = null;

            if (manager == IntPtr.Zero)
            {
                return;
            }

            IntPtr service = OpenServiceW(manager, serviceName, SERVICE_QUERY_CONFIG);
            if (service == IntPtr.Zero)
            {
                return;
            }

            try
            {
                if (TryQueryConfig2(service, SERVICE_CONFIG_DELAYED_AUTO_START_INFO, static buffer => Marshal.ReadInt32(buffer) != 0, out bool delayed))
                {
                    delayedAutoStart = delayed;
                }

                // Not knowing is taken as the default, off: the actions then answer crashes alone.
                TryQueryConfig2(service, SERVICE_CONFIG_FAILURE_ACTIONS_FLAG, static buffer => Marshal.ReadInt32(buffer) != 0, out bool onNonCrashFailures);

                if (TryQueryConfig2(service, SERVICE_CONFIG_FAILURE_ACTIONS, buffer =>
                {
                    var head = Marshal.PtrToStructure<SERVICE_FAILURE_ACTIONS>(buffer);
                    var actions = new List<(int, uint)>();
                    if (head.Actions != IntPtr.Zero)
                    {
                        int size = Marshal.SizeOf<SC_ACTION>();
                        for (int i = 0; i < Math.Min(head.ActionCount, 64); i++)
                        {
                            var action = Marshal.PtrToStructure<SC_ACTION>(head.Actions + (i * size));
                            actions.Add((action.Type, action.Delay));
                        }
                    }

                    return RecoverySettings.FromScm(head.ResetPeriod, actions, onNonCrashFailures);
                }, out var read))
                {
                    recovery = read;
                }
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }

        /// <summary>
        /// One QueryServiceConfig2W level, handed to <paramref name="read"/> before the buffer it
        /// was read into is freed. False when the level could not be read.
        /// </summary>
        /// <remarks>
        /// A buffer of a fixed size first, and a second call only when the service control manager
        /// says it wants a larger one: the flags are four bytes, and the failure actions a few dozen
        /// unless someone has set a long reboot message or command. The rescan asks this three
        /// times per service, and asking for the size first would double that for nothing.
        /// </remarks>
        private static bool TryQueryConfig2<T>(IntPtr service, int level, Func<IntPtr, T> read, [MaybeNullWhen(false)] out T value)
        {
            value = default;
            int size = 256;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (QueryServiceConfig2W(service, level, buffer, size, out int needed))
                    {
                        value = read(buffer);
                        return true;
                    }

                    if (Marshal.GetLastWin32Error() != ERROR_INSUFFICIENT_BUFFER || needed <= size)
                    {
                        return false;
                    }

                    size = needed;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            return false;
        }

        // Process snapshot ------------------------------------------------------
        //
        // One NtQuerySystemInformation call describes every process on the machine: its
        // parent, its name, its times and its counters. It is what Task Manager reads, what
        // Toolhelp copies into its own snapshot, and what the runtime takes — once per
        // Process object — to answer WorkingSet64 or HandleCount. Asking for it directly
        // means asking once per poll instead of once per service, and needs no handle to
        // any process, so a standard user reads a LocalSystem service's process as fully as
        // an administrator does.

        /// <summary>SystemProcessInformation, from SYSTEM_INFORMATION_CLASS.</summary>
        internal const int SystemProcessInformation = 5;

        /// <summary>The buffer was too small; the returned length says what would have fitted.</summary>
        internal const uint STATUS_INFO_LENGTH_MISMATCH = 0xC0000004;

        [StructLayout(LayoutKind.Sequential)]
        internal struct UNICODE_STRING
        {
            /// <summary>In bytes, without a terminator.</summary>
            public ushort Length;

            public ushort MaximumLength;

            /// <summary>Points into the same buffer the entry was read from.</summary>
            public IntPtr Buffer;
        }

        /// <summary>
        /// The head of one entry in a SystemProcessInformation buffer, up to the last field
        /// that is read. The pool, page-file and I/O counters that follow it, and then the
        /// entry's SYSTEM_THREAD_INFORMATION array, are stepped over with NextEntryOffset.
        /// </summary>
        /// <remarks>
        /// Field for field the layout the runtime's own System.Diagnostics.Process declares,
        /// which is what keeps it right on x86, x64 and ARM64 alike: the handles and sizes
        /// are pointer-sized, everything else is fixed. The runtime leaves the 48 bytes
        /// between NumberOfThreads and ImageName as reserved; they are the process's times,
        /// as every process viewer since Windows 2000 has read them, and CreateTime is the
        /// reason to read them here — the start time of a process this user may not open.
        /// </remarks>
        [StructLayout(LayoutKind.Sequential)]
        internal struct SYSTEM_PROCESS_INFORMATION
        {
            public uint NextEntryOffset;
            public uint NumberOfThreads;
            public long WorkingSetPrivateSize;
            public uint HardFaultCount;
            public uint NumberOfThreadsHighWatermark;
            public ulong CycleTime;

            /// <summary>A FILETIME: 100-nanosecond intervals since 1601, UTC. Zero for Idle and System.</summary>
            public long CreateTime;

            /// <summary>In 100-nanosecond units, like a TimeSpan's ticks.</summary>
            public long UserTime;

            public long KernelTime;

            /// <summary>The image file's name alone, "WinSW.exe"; empty for Idle and System.</summary>
            public UNICODE_STRING ImageName;

            public int BasePriority;
            public IntPtr UniqueProcessId;
            public IntPtr InheritedFromUniqueProcessId;
            public uint HandleCount;
            public uint SessionId;
            public UIntPtr UniqueProcessKey;
            public UIntPtr PeakVirtualSize;
            public UIntPtr VirtualSize;
            public uint PageFaultCount;
            public UIntPtr PeakWorkingSetSize;
            public UIntPtr WorkingSetSize;
        }

        /// <summary>
        /// Returns an NTSTATUS: negative on failure, <see cref="STATUS_INFO_LENGTH_MISMATCH"/>
        /// with <paramref name="returnLength"/> set when the buffer has to grow.
        /// </summary>
        [DllImport("ntdll.dll")]
        internal static extern int NtQuerySystemInformation(int informationClass, IntPtr buffer, int bufferLength, out int returnLength);

        // Window resize border ------------------------------------------------
        //
        // What WindowResizeBorder answers WM_NCHITTEST with. The codes are the window
        // manager's own: it reads the answer and starts the matching resize drag.

        internal const int WM_NCHITTEST = 0x0084;

        internal const int HTNOWHERE = 0;
        internal const int HTLEFT = 10;
        internal const int HTRIGHT = 11;
        internal const int HTTOP = 12;
        internal const int HTTOPLEFT = 13;
        internal const int HTTOPRIGHT = 14;
        internal const int HTBOTTOM = 15;
        internal const int HTBOTTOMLEFT = 16;
        internal const int HTBOTTOMRIGHT = 17;

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        /// <summary>The window's outer rectangle in screen pixels.</summary>
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetWindowRect(IntPtr window, out RECT rect);

        // Window fit ------------------------------------------------------------
        //
        // Which monitor a window is on, and how much of it the taskbar leaves free; see
        // WindowFit. Both answer in screen pixels.

        /// <summary>A point on no monitor is taken to the monitor nearest to it.</summary>
        internal const int MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MONITORINFO
        {
            /// <summary>Has to be set to the structure's size before the call, or the call fails.</summary>
            public int Size;
            public RECT Monitor;

            /// <summary>The monitor less the taskbar and any other docked bar.</summary>
            public RECT WorkArea;
            public int Flags;
        }

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromPoint(POINT point, int flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);

        // Notification area ---------------------------------------------------
        //
        // WPF has no tray control. Windows Forms has one, and using it cost the whole
        // Windows Forms framework — about 15 MB of the self-contained build — for a single
        // class. Shell_NotifyIcon is what that class calls.

        internal const int NIM_ADD = 0x0;
        internal const int NIM_MODIFY = 0x1;
        internal const int NIM_DELETE = 0x2;
        internal const int NIM_SETVERSION = 0x4;

        internal const int NIF_MESSAGE = 0x1;
        internal const int NIF_ICON = 0x2;
        internal const int NIF_TIP = 0x4;
        internal const int NIF_INFO = 0x10;

        internal const int NIIF_INFO = 0x1;
        internal const int NIIF_ERROR = 0x3;

        /// <summary>
        /// Version 4 reports the cursor position with the message and sends NIN_SELECT and
        /// NIN_BALLOONUSERCLICK rather than raw mouse messages, which is the difference
        /// between reading the notification and guessing at it.
        /// </summary>
        internal const int NOTIFYICON_VERSION_4 = 4;

        internal const int WM_APP = 0x8000;

        /// <summary>The private message the icon reports through. Any WM_APP + n will do.</summary>
        internal const int WM_TRAYICON = WM_APP + 1;

        // The notifications that arrive in lParam are WM_USER-based, not WM_APP-based, and
        // the two bases are nowhere near each other. They share the message space with
        // WM_TRAYICON above but never the same position: WM_TRAYICON is the message, these
        // are what it carries.
        internal const int WM_USER = 0x0400;

        internal const int NIN_SELECT = WM_USER + 0;
        internal const int NIN_KEYSELECT = WM_USER + 1;
        internal const int NIN_BALLOONTIMEOUT = WM_USER + 4;
        internal const int NIN_BALLOONUSERCLICK = WM_USER + 5;

        internal const int WM_LBUTTONDBLCLK = 0x203;
        internal const int WM_RBUTTONUP = 0x205;
        internal const int WM_CONTEXTMENU = 0x7B;

        internal const int SM_CXSMICON = 49;

        /// <summary>WS_CHILD. A message-only window is parented and never shown.</summary>
        internal const int WS_CHILD = unchecked((int)0x40000000);

        /// <summary>A message-only window: it has a queue but is never shown or enumerated.</summary>
        internal static readonly IntPtr HWND_MESSAGE = new(-3);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct NOTIFYICONDATA
        {
            public int Size;
            public IntPtr Window;
            public int Id;
            public int Flags;
            public int CallbackMessage;
            public IntPtr Icon;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Tip;

            public int State;
            public int StateMask;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string Info;

            /// <summary>Overlaps uTimeout, which is ignored from Vista on.</summary>
            public int Version;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string InfoTitle;

            public int InfoFlags;
            public Guid ItemGuid;
            public IntPtr BalloonIcon;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool Shell_NotifyIconW(int message, ref NOTIFYICONDATA data);

        /// <summary>
        /// Explorer broadcasts this when the taskbar is created, which includes every time it
        /// restarts. An icon added before that is gone and has to be added again.
        /// </summary>
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern int RegisterWindowMessageW(string message);

        /// <summary>
        /// A menu opened from a tray icon stays up after a click elsewhere unless its owner
        /// is the foreground window first.
        /// </summary>
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        internal static extern int GetSystemMetrics(int index);

        internal const int PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern IntPtr OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, [Out] char[] name, ref int size);

        /// <summary>
        /// The full path of a process's executable, or null when it cannot be read — a protected
        /// process, or one running as an account whose processes this user may not look into.
        /// Limited query rights are all it asks for, which a standard user holds over most.
        /// </summary>
        internal static string? ImagePathOf(int processId)
        {
            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (process == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var buffer = new char[1024];
                int size = buffer.Length;
                return QueryFullProcessImageNameW(process, 0, buffer, ref size) ? new string(buffer, 0, size) : null;
            }
            finally
            {
                CloseHandle(process);
            }
        }

        /// <summary>
        /// Not in Microsoft's documentation, though process viewers have long gone by it. Known
        /// since Windows 8.1, which is Server 2012 R2; what does not know it refuses it.
        /// </summary>
        private const int ProcessCommandLineInformation = 60;

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr process, int informationClass, IntPtr buffer, int bufferLength, out int returnLength);

        /// <summary>
        /// What a process was started with, or null when it cannot be read; see
        /// <see cref="ImagePathOf"/>, which asks for the same rights.
        /// </summary>
        internal static string? CommandLineOf(int processId)
        {
            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (process == IntPtr.Zero)
            {
                return null;
            }

            IntPtr buffer = IntPtr.Zero;
            try
            {
                // Without a buffer it fails, and says how large one has to be: the string's head
                // with its characters behind it.
                _ = NtQueryInformationProcess(process, ProcessCommandLineInformation, IntPtr.Zero, 0, out int size);
                if (size < Marshal.SizeOf<UNICODE_STRING>())
                {
                    return null;
                }

                buffer = Marshal.AllocHGlobal(size);
                if (NtQueryInformationProcess(process, ProcessCommandLineInformation, buffer, size, out _) < 0)
                {
                    return null;
                }

                var text = Marshal.PtrToStructure<UNICODE_STRING>(buffer);
                return text.Buffer == IntPtr.Zero ? null : Marshal.PtrToStringUni(text.Buffer, text.Length / sizeof(char));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                CloseHandle(process);
            }
        }

        private const int PROCESS_VM_READ = 0x0010;

        private const int ProcessBasicInformation = 0;

        /// <summary>Where the process's environment block has the address of its parameters, in 64-bit Windows.</summary>
        private const int PebProcessParameters = 0x20;

        /// <summary>Where those have its working directory, a <see cref="UNICODE_STRING"/>.</summary>
        private const int ParametersCurrentDirectory = 0x38;

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_BASIC_INFORMATION
        {
            public IntPtr ExitStatus;
            public IntPtr PebBaseAddress;
            public IntPtr AffinityMask;
            public IntPtr BasePriority;
            public IntPtr UniqueProcessId;
            public IntPtr InheritedFromUniqueProcessId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, [Out] byte[] buffer, nint size, out nint read);

        /// <summary>
        /// A process's working directory, or null when it cannot be read.
        /// </summary>
        /// <remarks>
        /// No call returns it; it is in the process's own memory, at places that have been the same
        /// in every 64-bit Windows. Reading there takes more than limited query rights, and is
        /// watched by security software where the process holds credentials: not for a round of all
        /// processes.
        /// </remarks>
        internal static string? DirectoryOf(int processId)
        {
            if (!Environment.Is64BitProcess)
            {
                return null;
            }

            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ, false, processId);
            if (process == IntPtr.Zero)
            {
                return null;
            }

            int size = Marshal.SizeOf<PROCESS_BASIC_INFORMATION>();
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (NtQueryInformationProcess(process, ProcessBasicInformation, buffer, size, out _) < 0)
                {
                    return null;
                }

                var block = Marshal.PtrToStructure<PROCESS_BASIC_INFORMATION>(buffer).PebBaseAddress;
                if (Read(block + PebProcessParameters, IntPtr.Size) is not { } parameters
                    || Read((IntPtr)BitConverter.ToInt64(parameters) + ParametersCurrentDirectory, Marshal.SizeOf<UNICODE_STRING>()) is not { } text)
                {
                    return null;
                }

                var path = MemoryMarshal.Read<UNICODE_STRING>(text);
                if (Read(path.Buffer, path.Length) is not { } characters)
                {
                    return null;
                }

                // It ends in a backslash, which only a drive's root needs.
                string directory = System.Text.Encoding.Unicode.GetString(characters);
                return directory.Length > 3 ? directory.TrimEnd('\\') : directory;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                CloseHandle(process);
            }

            byte[]? Read(IntPtr address, int length)
            {
                var bytes = new byte[length];
                return ReadProcessMemory(process, address, bytes, length, out nint read) && read == length ? bytes : null;
            }
        }

        /// <summary>Any process may take the foreground next; see <see cref="AllowSetForegroundWindow"/>.</summary>
        internal const int ASFW_ANY = -1;

        /// <summary>
        /// Lets another process bring its window to the front. Windows refuses that to a process
        /// the user is not interacting with, so a console woken by a second launch would only
        /// flash in the taskbar; the second launch is the one the user just started, and it can
        /// pass its turn on.
        /// </summary>
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool AllowSetForegroundWindow(int processId);

        // Listening ports ------------------------------------------------------
        //
        // What PortTable reads: every TCP listener on the machine with the process that opened
        // it, as netstat -ano prints it. The owner-PID tables ask for no rights, so a standard
        // user sees the listeners of LocalSystem services as readily as their own.

        internal const int AF_INET = 2;
        internal const int AF_INET6 = 23;

        /// <summary>TCP_TABLE_OWNER_PID_LISTENER: a MIB_TCPTABLE_OWNER_PID (or its IPv6 twin) of listeners alone.</summary>
        internal const int TCP_TABLE_OWNER_PID_LISTENER = 3;

        /// <summary>
        /// Returns NO_ERROR, or ERROR_INSUFFICIENT_BUFFER with <paramref name="size"/> set to what
        /// the table needs — also for a null <paramref name="table"/>, which is how the size is asked.
        /// </summary>
        [DllImport("iphlpapi.dll")]
        internal static extern int GetExtendedTcpTable(byte[]? table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int addressFamily, int tableClass, int reserved);
    }
}
