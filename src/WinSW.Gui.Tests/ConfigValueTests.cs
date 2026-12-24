using System;
using System.IO;
using System.Linq;
using WinSW.Gui.Model;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>
    /// Values the wrapper stops at. One that names nothing is a problem before the save rather
    /// than an error at install or start; one that is plainly a known value written another way is
    /// read as that value, with a note that the file still has to be saved.
    /// </summary>
    public class ConfigValueTests : IDisposable
    {
        private readonly string directory = Path.Combine(Path.GetTempPath(), "WinSW.Gui.Tests", Guid.NewGuid().ToString("N"));

        public ConfigValueTests() => Directory.CreateDirectory(this.directory);

        public void Dispose() => Directory.Delete(this.directory, recursive: true);

        [Theory]
        [InlineData(@"<log mode=""daily"" />", nameof(ServiceConfigModel.LogMode))]
        [InlineData("<logmode>daily</logmode>", nameof(ServiceConfigModel.LogMode))]
        [InlineData(@"<onfailure action=""retry"" />", nameof(ServiceConfigModel.FailureActions))]
        [InlineData("<priority>Fast</priority>", nameof(ServiceConfigModel.Priority))]
        [InlineData("<startmode>Auto</startmode>", nameof(ServiceConfigModel.StartMode))]
        [InlineData(@"<download from=""https://a/b"" to=""b"" auth=""ntlm"" />", nameof(ServiceConfigModel.Downloads))]
        public void AValueTheWrapperDoesNotKnowIsAProblem(string element, string field)
        {
            var model = Read(element);

            Assert.Single(model.Validate());
            Assert.NotNull(model.FieldErrors[field]);
        }

        /// <summary>
        /// The wrapper takes these in any case, by number, and with a variable in them it expands
        /// first; a driver's start mode has a warning of its own.
        /// </summary>
        [Theory]
        [InlineData("<priority>belownormal</priority>")]
        [InlineData("<priority>32</priority>")]
        [InlineData("<priority>%APP_PRIORITY%</priority>")]
        [InlineData("<startmode>MANUAL</startmode>")]
        [InlineData("<startmode>Boot</startmode>")]
        [InlineData("<startmode>%APP_START%</startmode>")]
        [InlineData("<hidewindow> TRUE </hidewindow>")]
        [InlineData(@"<download from=""https://a/b"" to=""b"" auth=""Basic"" failOnError=""True"" />")]
        [InlineData(@"<download from=""https://a/b"" to=""b"" failOnError=""%STRICT%"" />")]
        [InlineData("<interactive>yes</interactive>")]
        [InlineData(@"<onfailure action=""none"" /><log mode=""none"" />")]
        public void AValueTheWrapperTakesIsLeftAlone(string element)
        {
            var model = Read(element);

            Assert.Empty(model.Validate());
            Assert.False(model.HasRepairs);
        }

        [Theory]
        [InlineData("yes", true)]
        [InlineData("1", true)]
        [InlineData("On", true)]
        [InlineData("no", false)]
        [InlineData("0", false)]
        [InlineData("", false)]
        [InlineData("maybe", false)]
        public void ASwitchWrittenAnotherWayIsReadAsWhatItMeans(string written, bool expected)
        {
            var model = Read($"<hidewindow>{written}</hidewindow>");

            Assert.Equal(expected, model.HideWindow);
            Assert.True(model.HasRepairs);
            Assert.Equal(new[] { "<hidewindow>", written, expected ? "true" : "false" }, Note(model));
            Assert.Equal(expected, model.ToXmlString().Contains("<hidewindow>true</hidewindow>", StringComparison.Ordinal));
        }

        /// <summary>On unless turned off, so "no" has to be written rather than left out.</summary>
        [Fact]
        public void ASwitchThatIsOnByDefaultKeepsItsNo()
        {
            var model = Read("<autoRefresh>no</autoRefresh>");

            Assert.False(model.AutoRefresh);
            Assert.Contains("<autoRefresh>false</autoRefresh>", model.ToXmlString(), StringComparison.Ordinal);
        }

        [Fact]
        public void ASwitchInAnAttributeIsReadTheSameWay()
        {
            var model = Read(
                @"<download from=""https://a/b"" to=""b"" failOnError=""yes"" />" +
                @"<proxy java=""1"">http://proxy.example.com:8080</proxy>");

            Assert.True(model.Downloads.Single().FailOnError);
            Assert.True(model.ProxyJava);

            string xml = model.ToXmlString();
            Assert.Contains(@"failOnError=""true""", xml, StringComparison.Ordinal);
            Assert.Contains(@"java=""true""", xml, StringComparison.Ordinal);
        }

        /// <summary>The wrapper matches these two letter for letter, so the file has to change.</summary>
        [Theory]
        [InlineData(@"<log mode=""Roll"" />", "<log mode>", "Roll", "roll", @"<log mode=""roll"" />")]
        [InlineData("<log />", "<log mode>", "", "append", @"<log mode=""append"" />")]
        [InlineData("<logmode> roll </logmode>", "<logmode>", " roll ", "roll", @"<log mode=""roll"" />")]
        [InlineData(@"<onfailure action=""Restart"" />", "<onfailure action>", "Restart", "restart", @"<onfailure action=""restart"" />")]
        public void ALogModeOrFailureActionInOtherLettersIsPutRight(string element, string place, string written, string read, string saved)
        {
            var model = Read(element);

            Assert.Empty(model.Validate());
            Assert.Equal(new[] { place, written, read }, Note(model));
            Assert.Contains(saved, model.ToXmlString(), StringComparison.Ordinal);
        }

        /// <summary>The note says what a save would write, not what the file was first taken for.</summary>
        [Fact]
        public void TheNoteFollowsTheFormAndGoesWithTheRow()
        {
            var model = Read(@"<hidewindow>yes</hidewindow>");
            model.HideWindow = false;
            Assert.Equal("false", Note(model)![2]);

            model = Read(@"<onfailure action=""Restart"" />");
            model.FailureActions.Clear();
            Assert.False(model.HasRepairs);
            Assert.Null(Note(model));
        }

        /// <summary>Copied into a file, the preview has to be a file that loads.</summary>
        [Fact]
        public void ThePreviewSavedAsTextLoads()
        {
            var model = Read("<description>接口服务</description>");
            string xml = model.ToXmlString();
            Assert.StartsWith(@"<?xml version=""1.0"" encoding=""utf-8""?>", xml, StringComparison.Ordinal);

            string path = Path.Combine(this.directory, "pasted.xml");
            File.WriteAllText(path, xml);
            Assert.Equal("接口服务", ServiceConfigModel.Load(path).Description);
        }

        /// <summary>It is headed "what will be written", to the byte.</summary>
        [Fact]
        public void ThePreviewIsWhatIsWritten()
        {
            var model = ServiceConfigModel.CreateNew();
            model.Id = "x";
            model.Executable = "x.exe";
            string preview = model.ToXmlString();

            string path = Path.Combine(this.directory, "x.xml");
            model.Save(path);
            Assert.Equal(File.ReadAllText(path), preview);
        }

        private static ServiceConfigModel Read(string element) =>
            ServiceConfigModel.FromXml($"<service><id>x</id><executable>x.exe</executable>{element}</service>", null);

        private static string[]? Note(ServiceConfigModel model) =>
            model.CheckEnvironment().Findings.SingleOrDefault(finding => finding.Key == "M.Warn.ValueRepaired")?.Values.ToArray();
    }
}
