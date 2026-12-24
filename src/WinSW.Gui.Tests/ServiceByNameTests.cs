using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading.Tasks;
using WinSW.Gui.Model;
using WinSW.Gui.Services;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>
    /// Removing a service that is running, and one whose configuration no longer names it. Both used
    /// to be reported as done with the service still on the list and still running.
    /// </summary>
    public class ServiceByNameTests
    {
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);

        // The commands ---------------------------------------------------------

        /// <summary>Joined so that a refused stop leaves the service installed, and is what the exit code says.</summary>
        [Fact]
        public void ARunningServiceIsStoppedBeforeItIsDeleted() =>
            Assert.Equal("sc.exe stop \"demo api\" && sc.exe delete \"demo api\"", WinSwCli.ByNameScript("demo api", "stop", "delete"));

        [Fact]
        public void AStoppedServiceIsOnlyDeleted() =>
            Assert.Equal("sc.exe delete \"demo\"", WinSwCli.ByNameScript("demo", "delete"));

        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("demo\" & calc \"")]
        [InlineData("%PATH%")]
        [InlineData("demo\r\ncalc")]
        public void ANameCmdWouldReadSomethingIntoIsRefused(string name) => Assert.Null(WinSwCli.ByNameScript(name, "delete"));

        // Waiting for it to go -------------------------------------------------

        [Fact]
        public async Task AServiceIsWaitedForUntilItIsGone()
        {
            var (presence, waits) = await Wait(ServicePresence.Active, ServicePresence.Active, ServicePresence.Stopped, ServicePresence.Gone);

            Assert.Equal(ServicePresence.Gone, presence);
            Assert.Equal(3, waits);
        }

        /// <summary>One that never stops is reported as running once its time is up, not waited for without end.</summary>
        [Fact]
        public async Task AServiceThatDoesNotStopIsGivenItsTimeout()
        {
            var (presence, waits) = await Wait(ServicePresence.Active);

            Assert.Equal(ServicePresence.Active, presence);
            Assert.Equal(8, waits);
        }

        [Fact]
        public async Task AStoppedServiceSomethingHoldsOpenIsGivenLess()
        {
            var (presence, waits) = await Wait(ServicePresence.Active, ServicePresence.Stopped);

            Assert.Equal(ServicePresence.Stopped, presence);
            Assert.Equal(1 + 4, waits);
        }

        // Which service a configuration names ----------------------------------

        [Theory]
        [InlineData("python", false)]
        [InlineData("Python", false)]
        [InlineData("python-2", true)]
        [InlineData("", false)]
        [InlineData("%NAME%", false)]
        public void AnEditedIdIsNoticed(string id, bool differs)
        {
            var entry = Entry();
            entry.DeclaredId = ServiceByName.DeclaredIdOf(new ServiceConfigModel { Id = id });

            Assert.Equal(differs, entry.IdDiffers);
            Assert.Equal(differs, entry.Attention.HasFlag(AttentionReasons.IdDiffers));
            Assert.Equal(differs, entry.IdDiffersText.Length > 0);
        }

        [Fact]
        public void AConfigurationThatCannotBeReadNamesNoOtherService()
        {
            Assert.Null(ServiceByName.DeclaredIdOf(null));
            Assert.False(Entry().IdDiffers);
        }

        /// <summary>The file is read again for each command: it may have been edited since the rescan.</summary>
        [Fact]
        public void TheIdIsReadFromTheFileAsItIsNow()
        {
            string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".xml");
            try
            {
                File.WriteAllText(path, "<service><id>renamed</id><executable>a.exe</executable></service>");
                var entry = new ServiceEntry("python", "python", "C:/bin/WinSW.exe", path) { DeclaredId = "python" };

                ServiceDiscovery.RefreshDeclaredId(entry);

                Assert.Equal("renamed", entry.DeclaredId);
                Assert.True(entry.IdDiffers);
            }
            finally
            {
                File.Delete(path);
            }
        }

        // Marked for deletion --------------------------------------------------

        [Fact]
        public void AServiceMarkedForDeletionIsOnItsWayOutAndCannotBeStarted()
        {
            var entry = Entry();
            entry.StartType = ServiceStartMode.Automatic;
            entry.Status = ServiceControllerStatus.Running;
            Assert.Equal(ServiceHealth.Running, entry.Health);

            var found = Entry();
            found.StartType = ServiceStartMode.Automatic;
            found.IsMarkedForDeletion = true;
            entry.MergeMetadataFrom(found);

            Assert.Equal(ServiceHealth.Pending, entry.Health);
            Assert.Equal(AttentionReasons.MarkedForDeletion, entry.Attention);
            Assert.False(entry.IsStartable);
            Assert.True(entry.CanStop);

            entry.Status = ServiceControllerStatus.Stopped;
            Assert.False(entry.CanStart);
        }

        // The machine's own service control manager ----------------------------

        /// <summary>
        /// A service registered, found and removed for real, by an administrator on Windows, which
        /// the build machine is; anywhere else this passes without looking.
        /// </summary>
        [Fact]
        public async Task AServiceIsRemovedFromTheMachine()
        {
            if (!OperatingSystem.IsWindows() || !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            {
                return;
            }

            string name = "winsw-gui-test-" + Guid.NewGuid().ToString("N");
            Assert.Equal(ServicePresence.Gone, ServiceByName.Read(name));
            Assert.Equal(ServiceByName.DoesNotExist, (await ServiceByName.StopAsync(name, StopTimeout)).ExitCode);

            using (var create = Process.Start("sc.exe", $"create {name} binPath= cmd.exe start= demand"))
            {
                await create.WaitForExitAsync();
                Assert.Equal(0, create.ExitCode);
            }

            Assert.Equal(ServicePresence.Stopped, ServiceByName.Read(name));

            // Not running is what a stop is for, not a failure of it.
            Assert.True((await ServiceByName.StopAsync(name, StopTimeout)).Succeeded);

            var (result, presence) = await ServiceByName.UninstallAsync(name, StopTimeout);
            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(ServicePresence.Gone, presence);
        }

        // Helpers --------------------------------------------------------------

        private static ServiceEntry Entry() => new("python", "python", "C:/bin/WinSW.exe", "C:/svc/python.xml");

        /// <summary>Waits over <paramref name="readings"/>, the last of which repeats, and counts the pauses in between.</summary>
        private static async Task<(ServicePresence Presence, int Waits)> Wait(params ServicePresence[] readings)
        {
            var left = new Queue<ServicePresence>(readings);
            int waits = 0;

            var presence = await ServiceByName.WaitAsync(
                () => left.Count > 1 ? left.Dequeue() : left.Peek(),
                _ =>
                {
                    waits++;
                    return Task.CompletedTask;
                },
                StopTimeout,
                CloseTimeout);

            return (presence, waits);
        }
    }
}
