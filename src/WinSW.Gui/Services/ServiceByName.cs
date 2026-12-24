using System;
using System.IO;
using System.ServiceProcess;
using System.Threading.Tasks;
using WinSW.Gui.Localization;
using WinSW.Gui.Model;

namespace WinSW.Gui.Services
{
    /// <summary>What the service control manager says of a service, as far as removing it is concerned.</summary>
    public enum ServicePresence
    {
        /// <summary>There is no service of that name.</summary>
        Gone,

        Stopped,

        /// <summary>Installed and in any other state, or in one that could not be read.</summary>
        Active,
    }

    /// <summary>
    /// Stops, ends and removes a service by the name the service control manager knows it by, for
    /// where the wrapper's own commands cannot be used.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The wrapper is given a configuration file, and takes the service's name from its
    /// <c>&lt;id&gt;</c>. When that was edited after the service was installed, the wrapper looks for
    /// another service: its <c>stop</c> fails with 1060, "not installed", for a service plainly
    /// running, and its <c>uninstall</c> takes the missing service for one already removed and
    /// reports success. If the new ID is another service's, that one is stopped or removed.
    /// </para>
    /// <para>
    /// Removing a running service is the other half. Windows only marks it for deletion, and it
    /// runs on until something stops it, still on the list, while the command has succeeded.
    /// So it is stopped first, and is not called removed until it is gone.
    /// </para>
    /// </remarks>
    public static class ServiceByName
    {
        /// <summary>ERROR_SERVICE_DOES_NOT_EXIST.</summary>
        public const int DoesNotExist = 1060;

        /// <summary>ERROR_SERVICE_NOT_ACTIVE: a stop was sent to a service that is not running.</summary>
        public const int NotActive = 1062;

        /// <summary>ERROR_SERVICE_MARKED_FOR_DELETE: removed already, and only waiting to go.</summary>
        public const int MarkedForDelete = 1072;

        /// <summary>
        /// How long a stopped service marked for deletion is given to go. It goes when the last
        /// handle to it is closed, which is at once unless a program such as services.msc has it open.
        /// </summary>
        private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(5);

        private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(250);

        public static ServicePresence Read(string serviceName)
        {
            IntPtr manager = NativeMethods.OpenServiceManager();
            try
            {
                if (NativeMethods.TryQueryServiceStatus(manager, serviceName, out var status))
                {
                    return status.CurrentState == (int)ServiceControllerStatus.Stopped ? ServicePresence.Stopped : ServicePresence.Active;
                }

                // Only the one answer means that it is gone. A refused question does not.
                return NativeMethods.IsServiceMissing(manager, serviceName) ? ServicePresence.Gone : ServicePresence.Active;
            }
            finally
            {
                if (manager != IntPtr.Zero)
                {
                    NativeMethods.CloseServiceHandle(manager);
                }
            }
        }

        /// <summary>Stops the service and waits for it. Dependents still running are refused with 1051, as the wrapper does.</summary>
        public static async Task<CommandResult> StopAsync(string serviceName, TimeSpan timeout)
        {
            var result = await WinSwCli.StopByNameAsync(serviceName).ConfigureAwait(false);
            if (result.ExitCode == NotActive)
            {
                return CommandResult.Ok();
            }

            if (!result.Succeeded)
            {
                return result;
            }

            return await WaitAsync(serviceName, timeout, TimeSpan.Zero).ConfigureAwait(false) == ServicePresence.Active
                ? new CommandResult(-1, false, true, Localizer.Format("M.Cli.TimedOut", "stop", (int)timeout.TotalSeconds))
                : CommandResult.Ok();
        }

        /// <summary>Ends the service's wrapper and everything under it.</summary>
        public static async Task<CommandResult> KillAsync(string serviceName, string wrapperPath)
        {
            // Asked now rather than taken from the row, which has no process ID for a service that
            // is stopping, and that is when it is ended.
            int processId = await Task.Run(() => ProcessIdOf(serviceName)).ConfigureAwait(false);

            return processId > 0
                ? await WinSwCli.KillProcessElevatedAsync(processId, Path.GetFileName(wrapperPath)).ConfigureAwait(false)
                : CommandResult.Failed(Localizer.Get("M.Cli.NotRunning"));
        }

        /// <summary>
        /// Stops the service if it is running, removes it, and waits for it to go. A service that
        /// refuses to stop is not removed. Not gone by the end, the second value says what it is
        /// waiting for: to stop, or for another program to let go of it.
        /// </summary>
        public static async Task<(CommandResult Result, ServicePresence Presence)> UninstallAsync(string serviceName, TimeSpan stopTimeout)
        {
            var presence = await Task.Run(() => Read(serviceName)).ConfigureAwait(false);
            if (presence == ServicePresence.Gone)
            {
                return (CommandResult.Ok(), presence);
            }

            var result = await WinSwCli.UninstallAsync(serviceName, stopFirst: presence == ServicePresence.Active).ConfigureAwait(false);
            if (result.ExitCode == NotActive)
            {
                // It stopped by itself in between, as one failing again and again does.
                result = await WinSwCli.UninstallAsync(serviceName, stopFirst: false).ConfigureAwait(false);
            }

            if (result.ExitCode is DoesNotExist or MarkedForDelete)
            {
                result = CommandResult.Ok();
            }

            return result.Succeeded
                ? (result, await WaitAsync(serviceName, stopTimeout, CloseWait).ConfigureAwait(false))
                : (result, presence);
        }

        private static Task<ServicePresence> WaitAsync(string serviceName, TimeSpan stopTimeout, TimeSpan closeTimeout) =>
            WaitAsync(() => Read(serviceName), Task.Delay, stopTimeout, closeTimeout);

        /// <summary>
        /// Waits for the service to go: up to <paramref name="stopTimeout"/> for it to stop, and then
        /// up to <paramref name="closeTimeout"/> for it to disappear. Returns the state it is left in.
        /// </summary>
        internal static async Task<ServicePresence> WaitAsync(
            Func<ServicePresence> read, Func<TimeSpan, Task> delay, TimeSpan stopTimeout, TimeSpan closeTimeout)
        {
            var active = TimeSpan.Zero;
            var stopped = TimeSpan.Zero;

            while (true)
            {
                var presence = await Task.Run(read).ConfigureAwait(false);
                if (presence == ServicePresence.Gone
                    || (presence == ServicePresence.Stopped && stopped >= closeTimeout)
                    || (presence == ServicePresence.Active && active >= stopTimeout))
                {
                    return presence;
                }

                await delay(Step).ConfigureAwait(false);
                if (presence == ServicePresence.Stopped)
                {
                    stopped += Step;
                }
                else
                {
                    active += Step;
                }
            }
        }

        private static int ProcessIdOf(string serviceName)
        {
            IntPtr manager = NativeMethods.OpenServiceManager();
            try
            {
                return NativeMethods.TryQueryServiceStatus(manager, serviceName, out var status) ? status.ProcessId : 0;
            }
            finally
            {
                if (manager != IntPtr.Zero)
                {
                    NativeMethods.CloseServiceHandle(manager);
                }
            }
        }

        /// <summary>
        /// The service name the wrapper would take from a configuration file, or null when it cannot
        /// be told: no file, one that cannot be read, or an ID with a variable in it, which the
        /// wrapper expands in an environment that is not this one.
        /// </summary>
        internal static string? DeclaredIdOf(ServiceConfigModel? model) =>
            model is null || string.IsNullOrWhiteSpace(model.Id) || model.Id.Contains('%') ? null : model.Id;

        /// <summary>Two service names the service control manager holds to be different ones.</summary>
        internal static bool Differ(string? declaredId, string serviceName) =>
            declaredId != null && !string.Equals(declaredId, serviceName, StringComparison.OrdinalIgnoreCase);
    }
}
