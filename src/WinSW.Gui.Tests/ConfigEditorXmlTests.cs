using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WinSW.Gui.Model;
using WinSW.Gui.Services;
using WinSW.Gui.ViewModels;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>
    /// The editor's XML box holds text the form does not have. Saving used to write the form and
    /// say "Saved" over it, and opening another configuration left the box on the first one, for
    /// Apply to put into the second one's file.
    /// </summary>
    public class ConfigEditorXmlTests : IDisposable
    {
        private const string Python = "<service><id>python</id><executable>python.exe</executable><arguments>app.py --port 8000</arguments></service>";
        private const string Nginx = "<service><id>nginx</id><executable>nginx.exe</executable></service>";

        private readonly string directory = Path.Combine(Path.GetTempPath(), "WinSW.Gui.Tests", Guid.NewGuid().ToString("N"));
        private readonly SynchronizationContext? contextBefore = SynchronizationContext.Current;
        private readonly ConfigEditorViewModel editor;
        private readonly string path;

        public ConfigEditorXmlTests()
        {
            Directory.CreateDirectory(this.directory);

            // The editor hands the environment check's findings back to the thread it runs on,
            // which in the application has the dispatcher's context.
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());

            this.path = this.Write("python.xml", Python);
            this.editor = new ConfigEditorViewModel();
            Assert.True(this.editor.Load(this.path));
        }

        public void Dispose()
        {
            SynchronizationContext.SetSynchronizationContext(this.contextBefore);
            this.editor.Dispose();

            // Saving sets the earlier version aside in the user's own history.
            foreach (string file in Directory.GetFiles(this.directory, "*.xml"))
            {
                string history = ConfigHistory.FolderFor(file, ConfigHistory.Root);
                if (Directory.Exists(history))
                {
                    Directory.Delete(history, recursive: true);
                }
            }

            Directory.Delete(this.directory, recursive: true);
        }

        [Fact]
        public async Task SavingTakesTheXmlTextAlong()
        {
            this.TypeXml("8000", "9000");
            Assert.True(this.editor.IsDirty);

            Assert.True(await this.editor.TrySaveAsync());

            Assert.Contains("--port 9000", File.ReadAllText(this.path), StringComparison.Ordinal);
            Assert.Equal("app.py --port 9000", this.editor.Model.Arguments);
            Assert.False(this.editor.IsXmlEditing);
            Assert.False(this.editor.IsDirty);
        }

        /// <summary>Nothing is written, and the text stays in the box to be put right.</summary>
        [Fact]
        public async Task SavingTextThatIsNotXmlIsRefused()
        {
            string? toast = null;
            this.editor.Toast += (message, isError) => toast = isError ? message : null;
            this.TypeXml("</arguments>", string.Empty);

            Assert.False(await this.editor.TrySaveAsync());

            Assert.Equal(Python, File.ReadAllText(this.path));
            Assert.True(this.editor.IsXmlEditing);
            Assert.DoesNotContain("</arguments>", this.editor.XmlEditorText, StringComparison.Ordinal);
            Assert.NotNull(toast);
        }

        /// <summary>Applied, with the problem listed, and not written.</summary>
        [Fact]
        public async Task SavingTextWithAProblemInItIsRefused()
        {
            this.TypeXml("<id>python</id>", "<id>python</id><priority>Fast</priority>");

            Assert.False(await this.editor.TrySaveAsync());

            Assert.Equal(Python, File.ReadAllText(this.path));
            Assert.Single(this.editor.Problems);
            Assert.True(this.editor.IsDirty);
        }

        /// <summary>
        /// A masked secret with nothing to put back is said before it is written, once: asterisks
        /// saved as a password stop the service from logging on.
        /// </summary>
        [Fact]
        public async Task AMaskLeftInTheTextStopsTheFirstSaveOnly()
        {
            this.TypeXml(
                "<id>python</id>",
                $"<id>python</id><serviceaccount><username>app</username><password>{ConfigRedactor.Mask}</password></serviceaccount>");

            Assert.False(await this.editor.TrySaveAsync());
            Assert.Equal(Python, File.ReadAllText(this.path));

            Assert.True(await this.editor.TrySaveAsync());
        }

        [Fact]
        public void OpeningAnotherConfigurationClosesTheBox()
        {
            this.TypeXml("8000", "9000");

            Assert.True(this.editor.Load(this.Write("nginx.xml", Nginx)));

            Assert.False(this.editor.IsXmlEditing);
            Assert.False(this.editor.IsDirty);
            Assert.DoesNotContain("python", this.editor.XmlEditorText, StringComparison.Ordinal);
            this.editor.ApplyXmlCommand.Execute(null);
            Assert.Equal("nginx", this.editor.Model.Id);
        }

        [Fact]
        public void CancelDropsTheTextAndOnlyTheText()
        {
            this.TypeXml("8000", "9000");
            this.editor.CancelXmlEditCommand.Execute(null);
            Assert.False(this.editor.IsDirty);
            Assert.Equal("app.py --port 8000", this.editor.Model.Arguments);

            this.editor.Model.Description = "typed in the form";
            this.TypeXml("8000", "9000");
            this.editor.CancelXmlEditCommand.Execute(null);
            Assert.True(this.editor.IsDirty);
            Assert.Equal("typed in the form", this.editor.Model.Description);
        }

        [Fact]
        public void OpeningTheBoxAndApplyingItUntouchedChangesNothing()
        {
            var model = this.editor.Model;
            this.editor.EnterXmlEditCommand.Execute(null);
            Assert.False(this.editor.IsDirty);

            this.editor.ApplyXmlCommand.Execute(null);

            Assert.Same(model, this.editor.Model);
            Assert.False(this.editor.IsXmlEditing);
            Assert.False(this.editor.IsDirty);
        }

        /// <summary>With no preview to edit, the box would open on the reason there is none.</summary>
        [Fact]
        public void TheBoxStaysClosedWhileThereIsNoXmlToShow()
        {
            this.editor.Model.ExtensionsXml = "<extensions><extension";
            this.editor.EnterXmlEditCommand.Execute(null);
            Assert.False(this.editor.IsXmlEditing);
        }

        [Fact]
        public void PickingAFileOverUnsavedChangesAsksFirst()
        {
            string other = this.Write("nginx.xml", Nginx);
            string? asked = null;
            this.editor.OpenOverChangesRequested += file => asked = file;

            this.editor.Model.Description = "unsaved";
            this.editor.OpenPicked(other);

            Assert.Equal(other, asked);
            Assert.Equal("python", this.editor.Model.Id);
            Assert.Equal("unsaved", this.editor.Model.Description);
        }

        [Fact]
        public void PickingAFileWithNothingUnsavedOpensIt()
        {
            this.editor.OpenPicked(this.Write("nginx.xml", Nginx));
            Assert.Equal("nginx", this.editor.Model.Id);
        }

        [Fact]
        public void ReloadingOverUnsavedChangesAsksFirst()
        {
            this.editor.Model.Description = "unsaved";
            this.editor.ReloadCommand.Execute(null);
            Assert.True(this.editor.ConfirmVisible);
            Assert.Equal("unsaved", this.editor.Model.Description);

            this.editor.CancelConfirmCommand.Execute(null);
            Assert.Equal("unsaved", this.editor.Model.Description);

            // The same as picking the open file again.
            this.editor.OpenPicked(this.path);
            Assert.True(this.editor.ConfirmVisible);
            this.editor.ConfirmCommand.Execute(null);
            Assert.False(this.editor.ConfirmVisible);
            Assert.Null(this.editor.Model.Description);
            Assert.False(this.editor.IsDirty);
        }

        [Fact]
        public void AReloadedConfigurationStillBelongsToItsService()
        {
            var entry = Entry("python", this.path);
            this.editor.LoadFrom(entry);
            this.editor.ReloadCommand.Execute(null);
            Assert.Same(entry, this.editor.InstalledService);
        }

        /// <summary>
        /// What was open stays open, and stays its own: marked as the other service's, "Save
        /// and apply" would have gone to that one.
        /// </summary>
        [Fact]
        public void AConfigurationThatCannotBeReadTakesNothingOver()
        {
            var python = Entry("python", this.path);
            this.editor.LoadFrom(python);
            this.editor.LoadFrom(Entry("nginx", this.Write("nginx.xml", "<service><id>nginx")));

            Assert.Equal("python", this.editor.Model.Id);
            Assert.Equal(Path.GetFullPath(this.path), this.editor.FilePath);
            Assert.Same(python, this.editor.InstalledService);
        }

        /// <summary>A file with nothing edited but a value to put right is right once saved.</summary>
        [Fact]
        public async Task SavingPutsARepairedValueInTheFile()
        {
            string file = this.Write("worker.xml", "<service><id>worker</id><executable>w.exe</executable><hidewindow>yes</hidewindow></service>");
            Assert.True(this.editor.Load(file));
            Assert.False(this.editor.IsDirty);
            Assert.True(this.editor.Model.HasRepairs);

            Assert.True(await this.editor.TrySaveAsync());

            Assert.False(this.editor.Model.HasRepairs);
            Assert.Contains("<hidewindow>true</hidewindow>", File.ReadAllText(file), StringComparison.Ordinal);
        }

        private void TypeXml(string from, string to)
        {
            this.editor.EnterXmlEditCommand.Execute(null);
            Assert.True(this.editor.IsXmlEditing);
            Assert.Contains(from, this.editor.XmlEditorText, StringComparison.Ordinal);
            this.editor.XmlEditorText = this.editor.XmlEditorText.Replace(from, to, StringComparison.Ordinal);
        }

        private string Write(string name, string xml)
        {
            string file = Path.Combine(this.directory, name);
            File.WriteAllText(file, xml);
            return file;
        }

        private static ServiceEntry Entry(string name, string configPath) =>
            new(name, name, Path.Combine(Path.GetDirectoryName(configPath)!, "WinSW.exe"), configPath);
    }
}
