using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Xml;
using Microsoft.Win32;
using WinSW.Gui.Model;
using WinSW.Gui.Localization;

namespace WinSW.Gui.Services
{
    /// <summary>
    /// One point-in-time reading of a service and the process hosting it.
    /// </summary>
    /// <remarks>
    /// Plain values, and deliberately not a <see cref="ServiceEntry"/>: this is what crosses
    /// back from the sampling thread, and an entry carries bindings that may only be touched
    /// on the UI thread. <see cref="StatusReading.Sample"/> produces one and
    /// <see cref="ServiceDiscovery.Apply"/> is where the two meet.
    /// </remarks>
    public readonly struct ServiceSample
    {
        /// <summary>False when the service could not be queried at all — usually uninstalled.</summary>
        public bool Queried { get; init; }

        public ServiceControllerStatus Status { get; init; }

        /// <summary>The hosting process, or 0 when the service is not running.</summary>
        public int ProcessId { get; init; }

        public int LastExitCode { get; init; }

        /// <summary>False when the process could not be opened, so the metrics below are unset.</summary>
        public bool HasProcess { get; init; }

        public TimeSpan ProcessorTime { get; init; }

        public long WorkingSet { get; init; }

        public int Handles { get; init; }

        /// <summary>Local time; null when the process was not in the snapshot.</summary>
        public DateTime? StartedAt { get; init; }

        /// <summary>
        /// While running: everything under the wrapper, to know later what outlived it. Default
        /// (not merely empty) when nothing was read. Immutable, and a struct: a reading crosses
        /// from the worker to the UI thread, and carries nothing either side could change.
        /// </summary>
        public ImmutableArray<ProcessMark> Descendants { get; init; }

        /// <summary>
        /// While stopped: the service's program, still running outside it, or whatever holds a port
        /// it last listened on; see <see cref="StrayProcesses"/>. In any other state, what an earlier
        /// run left that still runs, as <see cref="StrayWatch"/> tells it, or a holder of its port
        /// that its banner already names; see <see cref="PortWatch"/>.
        /// </summary>
        public StrayFinding? Stray { get; init; }

        /// <summary>
        /// What the service's runs have had running that is worth remembering after this reading:
        /// what is under the wrapper, and what earlier runs had that still runs; see
        /// <see cref="StrayWatch"/>. Default when nothing was looked at, which is at a reading
        /// without the process snapshot.
        /// </summary>
        public ImmutableArray<ProcessMark> Remembered { get; init; }

        /// <summary>
        /// While running: what the wrapper and everything under it listen on, in the order the panel
        /// shows it. Default (not merely empty) when the ports were not read at this reading, which
        /// is only when nothing needed them; see <see cref="PortWatch"/>.
        /// </summary>
        public ImmutableArray<ListeningPort> Listening { get; init; }
    }

    /// <summary>
    /// Finds the installed services that are hosted by a WinSW wrapper.
    /// </summary>
    /// <remarks>
    /// The wrapper installs a service whose image path is
    /// <c>"&lt;wrapper.exe&gt;"</c> optionally followed by <c>"&lt;config.xml&gt;"</c>
    /// (see the <c>install</c> command in <c>WinSW/Program.cs</c>). Reading it back from the
    /// registry gives both halves without needing the wrapper to be runnable, and works for
    /// a standard user. <c>winsw dev list</c> answers the same question, but only for one
    /// wrapper executable and only when that executable is at hand.
    /// </remarks>
    public static class ServiceDiscovery
    {
        private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";

        /// <summary>Version-info product name stamped on every WinSW build.</summary>
        private const string WrapperProduct = "Windows Service Wrapper";

        public static IReadOnlyList<ServiceEntry> Discover()
        {
            var results = new List<ServiceEntry>();

            using var servicesKey = Registry.LocalMachine.OpenSubKey(ServicesKey);
            if (servicesKey is null)
            {
                return results;
            }

            // Services installed under one install root share a single wrapper executable by
            // design, so the same file would otherwise be opened once per service on a sweep
            // that already runs every thirty seconds. Scoped to this sweep, not static: the
            // point of the next one is to notice that the file has changed.
            var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var controllers = new Dictionary<string, ServiceController>(StringComparer.OrdinalIgnoreCase);
            foreach (var controller in ServiceController.GetServices())
            {
                controllers[controller.ServiceName] = controller;
            }

            // One connection for the sweep, for the recovery settings: the registry holds them
            // too, but as an undocumented binary value, and the documented question is as cheap.
            IntPtr manager = NativeMethods.OpenServiceManager();

            try
            {
                foreach (string name in servicesKey.GetSubKeyNames())
                {
                    if (!controllers.TryGetValue(name, out var controller))
                    {
                        // Drivers and other non-Win32 services never host a wrapper.
                        continue;
                    }

                    using var key = servicesKey.OpenSubKey(name);
                    if (key?.GetValue("ImagePath") is not string imagePath || imagePath.Length == 0)
                    {
                        continue;
                    }

                    if (!TryDescribe(name, imagePath, out string wrapperPath, out string? configPath, out string? problem))
                    {
                        continue;
                    }

                    // Read once for both of the things taken from it: the program it runs and the
                    // failure actions it declares.
                    var model = LoadConfiguration(configPath);

                    var startType = StartTypeOf(key);
                    NativeMethods.QueryRecovery(manager, name, out var recovery, out bool? delayedByManager);
                    bool delayed = delayedByManager ?? (key.GetValue("DelayedAutostart") is int flag && flag != 0);

                    var entry = new ServiceEntry(name, SafeDisplayName(controller, name), wrapperPath, configPath)
                    {
                        Description = key.GetValue("Description") as string ?? string.Empty,
                        StartMode = DescribeStartMode(startType, delayed),
                        StartType = startType,
                        DelayedAutoStart = delayed,
                        Recovery = recovery,
                        DeclaredRecovery = model is null ? null : RecoverySettings.FromConfig(model),
                        Account = key.GetValue("ObjectName") as string ?? "LocalSystem",
                        Problem = problem,
                        WrapperVersion = VersionOf(versions, wrapperPath),
                        ConfigWrittenAt = WrittenAt(configPath),
                        ExecutablePath = ExecutableOf(model, configPath),
                        DeclaredId = ServiceByName.DeclaredIdOf(model),

                        // Written by the service control manager when a service is removed while it
                        // is still running or open, and gone with the whole key once it is not.
                        IsMarkedForDeletion = key.GetValue("DeleteFlag") is int deleted && deleted != 0,
                        DependsOn = Names(() => controller.ServicesDependedOn),
                        DependedBy = Names(() => controller.DependentServices),

                        // What the console knew of the service's runs when it last ran, for a row
                        // new to this session; a row already on the list keeps its own, since the
                        // rescan merges into it. See StrayWatch.
                        RememberedProcesses = RememberedRuns.Current.ProcessesOf(name),
                    };

                    results.Add(entry);
                }
            }
            finally
            {
                foreach (var controller in controllers.Values)
                {
                    controller.Dispose();
                }

                if (manager != IntPtr.Zero)
                {
                    NativeMethods.CloseServiceHandle(manager);
                }
            }

            results.Sort(static (x, y) => string.Compare(x.ServiceName, y.ServiceName, StringComparison.OrdinalIgnoreCase));
            return results;
        }

        /// <summary>
        /// Writes a reading onto its entry. Must run on the UI thread: every property here
        /// raises PropertyChanged, and <see cref="ServiceEntry.Sample"/> keeps the running CPU
        /// history that the sparkline is bound to. The reading itself comes from
        /// <see cref="StatusReading.Sample"/>, on whatever thread took it.
        /// </summary>
        public static void Apply(ServiceEntry entry, in ServiceSample sample)
        {
            if (!sample.Queried)
            {
                entry.Status = null;
                entry.ProcessId = 0;
                entry.NoteStray(null, DateTime.UtcNow);
                entry.ListeningPorts = ImmutableArray<ListeningPort>.Empty;
                entry.ClearSample();
                return;
            }

            bool sameProcess = sample.ProcessId != 0 && sample.ProcessId == entry.ProcessId;

            // A new wrapper does not wipe what the last one had: what an earlier run left and still
            // runs is exactly what is looked for beside the new one, and the reading has already
            // dropped whatever of it has gone. Taken before the finding, which is judged by it.
            // See StrayWatch.
            if (!sample.Remembered.IsDefault)
            {
                entry.RememberedProcesses = sample.Remembered;
            }

            if (sample.HasProcess && sample.StartedAt is DateTime runStartedAt)
            {
                entry.RunStartedAt = runStartedAt;
            }

            entry.Status = sample.Status;
            entry.ProcessId = sample.ProcessId;
            entry.LastExitCode = sample.LastExitCode;
            entry.NoteStray(sample.Stray, DateTime.UtcNow);

            // The ports are read only at a reading that needed them, which for the service on
            // screen is every reading while it runs. Not read, they stay with the process they
            // were read for, as its counters do under ApplyStatus.
            if (!sample.HasProcess || (sample.Listening.IsDefault && !sameProcess))
            {
                entry.ListeningPorts = ImmutableArray<ListeningPort>.Empty;
            }
            else if (!sample.Listening.IsDefault)
            {
                entry.ListeningPorts = sample.Listening;
            }

            if (!sample.HasProcess)
            {
                entry.ClearSample();
                return;
            }

            entry.Sample(sample.ProcessorTime, sample.WorkingSet, sample.Handles, sample.StartedAt);
        }

        /// <summary>
        /// Writes the state half of a reading taken without the process snapshot, as the dashboard
        /// takes while its page is hidden: the status, the process ID and the exit code. Like
        /// <see cref="Apply"/>, on the UI thread.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Such a reading says nothing about the process, which is not the same as saying it has
        /// none: given to <see cref="Apply"/>, a running service would lose its counters, its CPU
        /// trace and its hour of memory trace on every hidden tick. They are left as the last full
        /// reading left them while the process is the one they describe. A process that has gone
        /// or been replaced takes them with it, as it would under <see cref="Apply"/>, so the next
        /// full reading starts from nothing rather than from another process's figures.
        /// </para>
        /// <para>
        /// What the service's runs have left running is not looked for, in any state, so a finding
        /// stays as the last full reading left it until the next one, and so does what is remembered
        /// to recognise one by, which a new wrapper does not empty; see <see cref="StrayWatch"/>. A
        /// finding is made in every state, and one cleared here whenever the service was not stopped
        /// would go and come back, after the wait for a new one, at every restart of a loop. The
        /// ports a running service listens on are not read either, and stay with the process they
        /// were read for, as its counters do.
        /// </para>
        /// </remarks>
        public static void ApplyStatus(ServiceEntry entry, in ServiceSample sample)
        {
            if (!sample.Queried)
            {
                Apply(entry, sample);
                return;
            }

            bool sameProcess = sample.ProcessId != 0 && sample.ProcessId == entry.ProcessId;

            entry.Status = sample.Status;
            entry.ProcessId = sample.ProcessId;
            entry.LastExitCode = sample.LastExitCode;

            if (!sameProcess)
            {
                entry.ListeningPorts = ImmutableArray<ListeningPort>.Empty;
                entry.ClearSample();
            }
        }

        /// <summary>
        /// Re-reads the wrapper's file version. Nothing else does: the periodic poll refreshes
        /// status and metrics, and re-reading a version resource for every service on every
        /// tick would be work for a value that changes only when the file is replaced.
        /// </summary>
        public static void RefreshWrapperVersion(ServiceEntry entry) => entry.WrapperVersion = ReadVersion(entry.WrapperPath);

        /// <summary>
        /// Re-reads the service ID in the entry's configuration file. For just before a command is
        /// given to the wrapper, which goes by that ID: the rescan's may be half a minute old, and the
        /// file is most likely to have been edited in the last of it.
        /// </summary>
        public static void RefreshDeclaredId(ServiceEntry entry) => entry.DeclaredId = ServiceByName.DeclaredIdOf(LoadConfiguration(entry.ConfigPath));

        /// <summary>The configuration file read into a model, or null when there is none or it cannot be read.</summary>
        private static ServiceConfigModel? LoadConfiguration(string? configPath)
        {
            if (configPath is null)
            {
                return null;
            }

            try
            {
                return ServiceConfigModel.Load(configPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>
        /// The program the configuration runs, as a full path, for finding it running outside the
        /// service once the service has stopped. Null when it is named bare — <c>java</c>, found
        /// on the PATH — because a bare name matches every copy on the machine, and when the
        /// configuration cannot be read.
        /// </summary>
        private static string? ExecutableOf(ServiceConfigModel? model, string? configPath)
        {
            if (model is null || configPath is null || string.IsNullOrWhiteSpace(model.Executable))
            {
                return null;
            }

            try
            {
                string expanded = ConfigPaths.Expand(model.Executable!, configPath);
                if (!Path.IsPathRooted(expanded))
                {
                    return null;
                }

                string full = Path.GetFullPath(expanded);
                return Path.HasExtension(full) ? full : full + ".exe";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>
        /// When the configuration was last written, for telling whether the running process
        /// predates it. Read here, once a sweep, rather than on every status poll: the answer
        /// only matters at the scale of an edit, and the poll is kept to the one snapshot.
        /// </summary>
        private static DateTime? WrittenAt(string? configPath)
        {
            if (configPath is null)
            {
                return null;
            }

            try
            {
                return File.GetLastWriteTime(configPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>The wrapper's file version, read once per distinct path per sweep.</summary>
        private static string VersionOf(Dictionary<string, string> cache, string path)
        {
            if (!cache.TryGetValue(path, out string? version))
            {
                version = ReadVersion(path);
                cache[path] = version;
            }

            return version;
        }

        private static string ReadVersion(string path)
        {
            try
            {
                return File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileVersion ?? string.Empty : string.Empty;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return string.Empty;
            }
        }

        private static string[] Names(Func<ServiceController[]> query)
        {
            try
            {
                var related = query();
                var names = new string[related.Length];
                for (int i = 0; i < related.Length; i++)
                {
                    names[i] = related[i].ServiceName;
                    related[i].Dispose();
                }

                Array.Sort(names, StringComparer.OrdinalIgnoreCase);
                return names;
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return Array.Empty<string>();
            }
        }

        /// <summary>
        /// Decides whether a registered service image belongs to WinSW, and resolves the
        /// configuration file it was installed with.
        /// </summary>
        private static bool TryDescribe(
            string serviceName,
            string imagePath,
            out string wrapperPath,
            out string? configPath,
            out string? problem)
        {
            wrapperPath = string.Empty;
            configPath = null;
            problem = null;

            var tokens = SplitCommandLine(imagePath);
            if (tokens.Count == 0)
            {
                return false;
            }

            wrapperPath = tokens[0];
            if (!wrapperPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Global-tool form: the configuration is passed as the single argument.
            // Bundled form: no argument, and the configuration sits next to the executable
            // under the same base name.
            string? candidate = tokens.Count > 1 && tokens[1].EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                ? tokens[1]
                : Path.ChangeExtension(wrapperPath, ".xml");

            if (candidate != null && File.Exists(candidate) && DeclaresService(candidate))
            {
                configPath = Path.GetFullPath(candidate);
                return true;
            }

            // No usable configuration. Only claim the service if the image really is a
            // wrapper, and then surface the missing file rather than hiding the service.
            // A wrapper is registered with no arguments or with just its configuration, so
            // anything else is ruled out before paying for a version-info read: that check
            // would otherwise run once per ordinary service on the machine.
            bool shapedLikeWrapper = tokens.Count == 1
                || (tokens.Count == 2 && tokens[1].EndsWith(".xml", StringComparison.OrdinalIgnoreCase));

            if (!shapedLikeWrapper || !IsWrapperExecutable(wrapperPath))
            {
                return false;
            }

            problem = candidate is null
                ? Localizer.Format("M.Discovery.NoConfig", serviceName)
                : Localizer.Format("M.Discovery.ConfigMissing", candidate);
            return true;
        }

        private static bool DeclaresService(string path)
        {
            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    IgnoreComments = true,
                    IgnoreWhitespace = true,
                };

                using var reader = XmlReader.Create(path, settings);
                return reader.MoveToContent() == XmlNodeType.Element
                    && reader.Name.Equals("service", StringComparison.Ordinal);
            }
            catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>True when the file's version information identifies it as a WinSW build.</summary>
        public static bool IsWrapperExecutable(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return false;
                }

                // 'winsw customize' rewrites the company name but leaves the product alone,
                // so re-branded wrappers are still recognised here.
                return FileVersionInfo.GetVersionInfo(path).ProductName?.Contains(WrapperProduct, StringComparison.OrdinalIgnoreCase) == true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static string SafeDisplayName(ServiceController controller, string fallback)
        {
            try
            {
                string name = controller.DisplayName;
                return string.IsNullOrEmpty(name) ? fallback : name;
            }
            catch (InvalidOperationException)
            {
                return fallback;
            }
        }

        /// <summary>The registry's Start value, which is ServiceStartMode's numbering; null when it is missing or out of range.</summary>
        private static ServiceStartMode? StartTypeOf(RegistryKey key) =>
            key.GetValue("Start") is int value && value is >= (int)ServiceStartMode.Boot and <= (int)ServiceStartMode.Disabled
                ? (ServiceStartMode)value
                : null;

        /// <summary>
        /// The start type as the detail panel shows it, in the interface's language: the words
        /// services.msc uses for it. Called on the worker a rescan runs on as well, as the problem
        /// text is; <see cref="ServiceEntry.RefreshLocalized"/> says it again after a language change.
        /// </summary>
        internal static string DescribeStartMode(ServiceStartMode? startType, bool delayed) =>
            Localizer.Get(StartModeKey(startType, delayed));

        /// <summary>
        /// The dictionary key for a start type. Boot and System belong to drivers and are not
        /// a type a service can be given, but the registry can hold anything, and whatever it
        /// holds is shown in words rather than as the enumeration's own name.
        /// </summary>
        internal static string StartModeKey(ServiceStartMode? startType, bool delayed) => startType switch
        {
            ServiceStartMode.Boot => "M.StartMode.Boot",
            ServiceStartMode.System => "M.StartMode.System",
            ServiceStartMode.Automatic => delayed ? "M.StartMode.AutomaticDelayed" : "M.StartMode.Automatic",
            ServiceStartMode.Manual => "M.StartMode.Manual",
            ServiceStartMode.Disabled => "M.StartMode.Disabled",
            _ => "M.StartMode.Unknown",
        };

        /// <summary>
        /// Splits a registry image path the way the service control manager does: quoted
        /// segments are taken whole, everything else is separated by whitespace.
        /// </summary>
        internal static List<string> SplitCommandLine(string value)
        {
            var tokens = new List<string>();
            int index = 0;

            while (index < value.Length)
            {
                while (index < value.Length && char.IsWhiteSpace(value[index]))
                {
                    index++;
                }

                if (index >= value.Length)
                {
                    break;
                }

                int start;
                if (value[index] == '"')
                {
                    start = ++index;
                    while (index < value.Length && value[index] != '"')
                    {
                        index++;
                    }

                    tokens.Add(value.Substring(start, index - start));
                    if (index < value.Length)
                    {
                        index++;
                    }
                }
                else
                {
                    start = index;
                    while (index < value.Length && !char.IsWhiteSpace(value[index]))
                    {
                        index++;
                    }

                    tokens.Add(value.Substring(start, index - start));
                }
            }

            return tokens;
        }
    }
}
