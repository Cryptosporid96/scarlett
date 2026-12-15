using Scarlett.Services.Library;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class GogInstallsTests
    {
        private const string Dir = @"C:\GOG Games\Witcher 3";

        private static GogInstalls.Entry Entry(string id = "1495134320", string? name = "The Witcher 3", string? exe = null,
            string? command = null, string? param = null, string? path = Dir, string? dependsOn = null) =>
            new(id, name, exe, command, param, null, path, dependsOn);

        private static GogInstalls.Install? Resolve(GogInstalls.Entry entry, HashSet<string> files,
            Dictionary<string, string>? texts = null, params GogInstalls.Entry[] others)
        {
            var all = new List<GogInstalls.Entry>(others) { entry };
            return GogInstalls.Resolve(entry, all, files.Contains, path => texts != null && texts.TryGetValue(path, out var t) ? t : null, out _);
        }

        [Fact]
        public void TheExeComesFirstWithItsLaunchParam()
        {
            var exe = Dir + @"\bin\x64\witcher3.exe";
            var install = Resolve(Entry(exe: exe, param: "-skip"), new() { exe });
            Assert.NotNull(install);
            Assert.Equal(exe, install!.Exe);
            Assert.Equal("-skip", install.Args);
            Assert.Equal(Dir, install.WorkingDir);
        }

        [Fact]
        public void AQuotedLaunchCommandIsSplitIntoProgramAndArguments()
        {
            // Before: the whole quoted command was taken for a file name, so the game was left out.
            var exe = Dir + @"\game.exe";
            var install = Resolve(Entry(command: $"\"{exe}\" -windowed"), new() { exe });
            Assert.NotNull(install);
            Assert.Equal(exe, install!.Exe);
            Assert.Equal("-windowed", install.Args);
        }

        [Fact]
        public void AMissingExeFallsBackToTheLaunchCommandAndThenTheInfoFile()
        {
            var real = Dir + @"\bin\x64\witcher3.exe";
            var info = """
                { "gameId": "1495134320", "name": "The Witcher 3: Wild Hunt",
                  "playTasks": [
                    { "category": "document", "type": "URLTask", "link": "https://example.invalid" },
                    { "category": "game", "isPrimary": true, "type": "FileTask", "path": "bin\\x64\\witcher3.exe", "workingDir": "bin\\x64", "arguments": "-net" } ] }
                """;
            var texts = new Dictionary<string, string> { [Dir + @"\goggame-1495134320.info"] = info };
            var install = Resolve(Entry(exe: Dir + @"\old.exe", command: $"\"{Dir}\\old.exe\""), new() { real }, texts);
            Assert.NotNull(install);
            Assert.Equal(real, install!.Exe);
            Assert.Equal("-net", install.Args);
            Assert.Equal(Dir + @"\bin\x64", install.WorkingDir);
        }

        [Fact]
        public void TheInfoFileNamesAGameWhoseRecordHasNoName()
        {
            var exe = Dir + @"\game.exe";
            var texts = new Dictionary<string, string> { [Dir + @"\goggame-1.info"] = """{ "name": "Gwent" }""" };
            var install = Resolve(Entry(id: "1", name: null, exe: exe), new() { exe }, texts);
            Assert.Equal("Gwent", install?.Name);
        }

        [Fact]
        public void NothingOnDiskLeavesTheGameOutWithAReason()
        {
            var entry = Entry(exe: Dir + @"\gone.exe");
            var install = GogInstalls.Resolve(entry, new[] { entry }, _ => false, _ => null, out var skipped);
            Assert.Null(install);
            Assert.NotNull(skipped);
        }

        [Fact]
        public void ADlcInItsGamesFolderIsNotAGameOfItsOwn()
        {
            var exe = Dir + @"\game.exe";
            var game = Entry(exe: exe);
            var dlc = Entry(id: "1207664643", name: "Hearts of Stone", exe: exe, path: Dir + @"\", dependsOn: "1495134320");
            Assert.Null(Resolve(dlc, new() { exe }, null, game));
            // Depending on something installed elsewhere (a shared runtime) doesn't make a game a DLC.
            var runtime = Entry(id: "9", name: "Runtime", path: @"C:\GOG Games\Runtime");
            var other = Entry(id: "2", name: "Other", exe: exe, dependsOn: "9");
            Assert.NotNull(Resolve(other, new() { exe }, null, runtime));
            // And a DLC whose game isn't installed has nothing to hide behind.
            Assert.NotNull(Resolve(dlc, new() { exe }));
        }

        [Theory]
        [InlineData(@"""C:\G\x.exe"" -a b", @"C:\G\x.exe", "-a b")]
        [InlineData(@"""C:\G\x.exe""", @"C:\G\x.exe", null)]
        [InlineData(@"C:\G\x.exe -a", @"C:\G\x.exe", "-a")]
        [InlineData(@"C:\G\x.EXE", @"C:\G\x.EXE", null)]
        public void LaunchCommandsSplit(string command, string exe, string? args)
        {
            var split = GogInstalls.SplitCommand(command);
            Assert.Equal<(string, string?)?>((exe, args), split);
        }

        [Fact]
        public void AnInfoFileThatIsNotJsonIsIgnored()
        {
            Assert.Null(GogInstalls.PrimaryPlayTask("not json", Dir));
            Assert.Null(GogInstalls.SplitCommand("  "));
        }

        [Fact]
        public void HeroicsWindowsGamesAreReadAndItsDlcAndOtherPlatformsAreNot()
        {
            var json = """
                { "installed": [
                    { "appName": "1207658924", "install_path": "C:\\Games\\Heroic\\Gwent", "platform": "windows", "is_dlc": false, "executable": "" },
                    { "appName": "1207664643", "install_path": "C:\\Games\\Heroic\\Witcher", "platform": "windows", "is_dlc": true },
                    { "appName": "1", "install_path": "/home/deck/Games/X", "platform": "linux", "is_dlc": false },
                    { "install_path": "C:\\Games\\NoId" } ] }
                """;
            var entries = GogInstalls.ParseHeroic(json);
            var gwent = Assert.Single(entries);
            Assert.Equal("1207658924", gwent.Id);
            Assert.Equal(@"C:\Games\Heroic\Gwent", gwent.Path);
            Assert.Null(gwent.Exe);
            Assert.Empty(GogInstalls.ParseHeroic("not json"));
            Assert.Empty(GogInstalls.ParseHeroic("""{ "games": [] }"""));
        }

        [Fact]
        public void AHeroicInstallTakesItsNameAndProgramFromItsInfoFile()
        {
            var dir = @"C:\Games\Heroic\Gwent";
            var entry = GogInstalls.ParseHeroic($$"""{ "installed": [ { "appName": "1207658924", "install_path": "{{dir.Replace(@"\", @"\\")}}", "platform": "windows" } ] }""")[0];
            var info = """{ "name": "Gwent", "playTasks": [ { "isPrimary": true, "type": "FileTask", "path": "Gwent.exe" } ] }""";
            var texts = new Dictionary<string, string> { [dir + @"\goggame-1207658924.info"] = info };
            var install = Resolve(entry, new() { dir + @"\Gwent.exe" }, texts);
            Assert.NotNull(install);
            Assert.Equal("Gwent", install!.Name);
            Assert.Equal(dir + @"\Gwent.exe", install.Exe);
            Assert.Equal(dir, install.WorkingDir);
        }
    }
}
