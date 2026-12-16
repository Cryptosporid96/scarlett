using Scarlett.Models;
using Scarlett.Services.FrameLimiter;
using System;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    public class AntiCheatCheckTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scarlett-anticheat-" + Guid.NewGuid().ToString("N"));

        public AntiCheatCheckTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }

        /// <summary>Makes a file (or, ending in '/', a folder) below the test's game folder.</summary>
        private void Make(params string[] paths)
        {
            foreach (var path in paths)
            {
                string full = Path.Combine(_root, path.TrimEnd('/'));
                if (path.EndsWith('/')) Directory.CreateDirectory(full);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    File.WriteAllText(full, "");
                }
            }
        }

        private AntiCheatFacts Clean(Func<AntiCheatFacts, AntiCheatFacts>? change = null)
        {
            var f = new AntiCheatFacts
            {
                Source = GameSource.Steam, SourceId = "1145360", Program = "Hades.exe", Folder = _root,
                Files = new FolderScan(FolderOutcome.Clean), Processes = new[] { "explorer", "steam" },
            };
            return change != null ? change(f) : f;
        }

        // ── The file rule ─────────────────────────────────────────

        [Theory]
        [InlineData("EasyAntiCheat/", "Easy Anti-Cheat")]
        [InlineData("EasyAntiCheat_EOS/", "Easy Anti-Cheat")]
        [InlineData("start_protected_game.exe", "Easy Anti-Cheat")]
        [InlineData("BattlEye/", "BattlEye")]
        [InlineData("Binaries/Win64/BEService_x64.exe", "BattlEye")]
        [InlineData("Binaries/Win64/BEClient_x64.dll", "BattlEye")]
        [InlineData("EAAntiCheat.Installer.exe", "EA anti-cheat")]
        [InlineData("Randgrid.sys", "Ricochet")]
        [InlineData("mhyprot3.sys", "HoYoverse anti-cheat")]
        [InlineData("HoYoKProtect.sys", "HoYoverse anti-cheat")]
        [InlineData("GameGuard/", "GameGuard")]
        [InlineData("GameMon64.des", "GameGuard")]
        [InlineData("XIGNCODE/", "XIGNCODE3")]
        [InlineData("x3.xem", "XIGNCODE3")]
        [InlineData("AntiCheatExpert/", "Anti-Cheat Expert")]
        [InlineData("ACE-Base64.dll", "Anti-Cheat Expert")]
        [InlineData("pb/pbcl.dll", "PunkBuster")]
        [InlineData("pb/pbsvc.exe", "PunkBuster")]
        public void EachFamilyOfNamesIsFound(string entry, string anticheat)
        {
            Make(entry);
            var scan = AntiCheatCheck.ScanUncached(_root);
            Assert.Equal(FolderOutcome.Found, scan.Outcome);
            Assert.Equal(anticheat, scan.Name);
            var verdict = AntiCheatCheck.Decide(Clean(f => f with { Files = scan }));
            Assert.True(verdict.Refuse);
            Assert.Equal(AntiCheatFact.Files, verdict.Fact);
        }

        [Theory]
        [InlineData("pb/")]                       // a folder called pb is not PunkBuster by itself
        [InlineData("pb/textures.pak")]           // nor what else it holds
        [InlineData("pbr_shaders/pbcl_notes.txt")] // pbcl outside a "pb" folder
        [InlineData("pbcl.dll")]                  // pbcl loose in the game's folder
        [InlineData("Content/pb/readme.txt")]
        public void PunkBusterNeedsItsOwnFilesInAPbFolder(string entry)
        {
            Make(entry);
            Assert.Equal(FolderOutcome.Clean, AntiCheatCheck.ScanUncached(_root).Outcome);
        }

        [Fact]
        public void ACleanFolderIsAllowed()
        {
            Make("Hades.exe", "Content/Audio/", "Content/Subtitles/en/Main.csv", "x64/Engine.dll", "Battle/", "pbr/");
            var scan = AntiCheatCheck.ScanUncached(_root);
            Assert.Equal(FolderOutcome.Clean, scan.Outcome);
            Assert.Equal(AntiCheatVerdict.Allow, AntiCheatCheck.Decide(Clean(f => f with { Files = scan })));
        }

        [Fact]
        public void ThreeFoldersDeepAndNoDeeper()
        {
            Make("a/b/EasyAntiCheat/");
            Assert.Equal(FolderOutcome.Found, AntiCheatCheck.ScanUncached(_root).Outcome);
            Directory.Delete(Path.Combine(_root, "a"), recursive: true);
            Make("a/b/c/EasyAntiCheat/");
            Assert.Equal(FolderOutcome.Clean, AntiCheatCheck.ScanUncached(_root).Outcome);
        }

        [Fact]
        public void AnUnknownOrMissingFolderIsRefused()
        {
            Assert.Equal(FolderOutcome.Unknown, AntiCheatCheck.ScanFolder(null).Outcome);
            Assert.Equal(FolderOutcome.Unknown, AntiCheatCheck.ScanUncached(Path.Combine(_root, "not-there")).Outcome);
            var verdict = AntiCheatCheck.Decide(Clean(f => f with { Folder = null, Files = FolderScan.Unknown }));
            Assert.True(verdict.Refuse);
            Assert.Equal(AntiCheatFact.FolderUnknown, verdict.Fact);
        }

        [Fact]
        public void AnUnreadableFolderIsRefused()
        {
            var verdict = AntiCheatCheck.Decide(Clean(f => f with { Files = new FolderScan(FolderOutcome.Unreadable) }));
            Assert.True(verdict.Refuse);
            Assert.Equal(AntiCheatFact.FolderUnreadable, verdict.Fact);
        }

        // ── Processes ─────────────────────────────────────────────

        [Theory]
        [InlineData("PnkBstrA")]
        [InlineData("PnkBstrB")]
        public void PunkBustersBootServicesAloneDontRefuse(string process) =>
            Assert.False(AntiCheatCheck.Decide(Clean(f => f with { Processes = new[] { "explorer", process } })).Refuse);

        [Theory]
        [InlineData("EasyAntiCheat_EOS", "Easy Anti-Cheat")]
        [InlineData("BEService_x64.exe", "BattlEye")]
        [InlineData("EAAntiCheat.GameServiceLauncher", "EA anti-cheat")]
        [InlineData("GameMon64", "GameGuard")]
        [InlineData("Randgrid", "Ricochet")]
        public void ARunningAntiCheatProgramRefuses(string process, string anticheat)
        {
            var verdict = AntiCheatCheck.Decide(Clean(f => f with { Processes = new[] { "explorer", process } }));
            Assert.True(verdict.Refuse);
            Assert.Equal(AntiCheatFact.Process, verdict.Fact);
            Assert.Equal(anticheat, verdict.Name);
        }

        [Fact]
        public void VanguardCountsOnlyForRiotGames()
        {
            // Its service runs from boot on any machine with a Riot game installed.
            Assert.False(AntiCheatCheck.Decide(Clean(f => f with { Processes = new[] { "vgc", "vgtray" } })).Refuse);
            var riot = AntiCheatCheck.Decide(Clean(f => f with
            {
                Source = GameSource.Manual, SourceId = "", Program = "SomeRiotGame.exe",
                Folder = @"C:\Riot Games\Some Riot Game", Processes = new[] { "vgc" },
            }));
            Assert.True(riot.Refuse);
            Assert.Equal(AntiCheatFact.Process, riot.Fact);
            Assert.Equal("Vanguard", riot.Name);
        }

        // ── The bundled list ──────────────────────────────────────

        [Theory]
        [InlineData(GameSource.Steam, "730", "whatever.exe", "Counter-Strike 2")]
        [InlineData(GameSource.Steam, "570", null, "Dota 2")]
        [InlineData(GameSource.Steam, "1551360", null, "Forza Horizon 5")]
        [InlineData(GameSource.Xbox, "Microsoft.SunriseBaseGame_8wekyb3d8bbwe", "ForzaHorizon5.exe", "Forza Horizon 5")]
        [InlineData(GameSource.Epic, "Fortnite", "FortniteClient-Win64-Shipping.exe", "Fortnite")]
        [InlineData(GameSource.Manual, "", "RobloxPlayerBeta.exe", "Roblox")]
        [InlineData(GameSource.Manual, "", "valorant-win64-shipping.exe", "VALORANT")]
        [InlineData(GameSource.Manual, "", "StarRail.exe", "Honkai: Star Rail")]
        public void ProtectedGamesAreRefusedByIdOrProgram(GameSource source, string id, string? program, string listed)
        {
            var verdict = AntiCheatCheck.Decide(Clean(f => f with { Source = source, SourceId = id, Program = program }));
            Assert.True(verdict.Refuse);
            Assert.Equal(AntiCheatFact.BundledList, verdict.Fact);
            Assert.Equal(listed, verdict.Name);
        }

        [Fact]
        public void ASteamIdOnlyCountsForSteamGames()
        {
            // "730" is Counter-Strike 2 on Steam only; elsewhere it is just a number.
            Assert.False(AntiCheatCheck.Decide(Clean(f => f with { Source = GameSource.Gog, SourceId = "730" })).Refuse);
        }

        [Fact]
        public void ThePlayersMarkRefuses()
        {
            var verdict = AntiCheatCheck.Decide(Clean(f => f with { PlayerMark = true }));
            Assert.True(verdict.Refuse);
            Assert.Equal(AntiCheatFact.PlayerMark, verdict.Fact);
        }

        // ── Loaded libraries ──────────────────────────────────────

        [Theory]
        [InlineData("EasyAntiCheat_EOS.dll", "Easy Anti-Cheat")]
        [InlineData("BEClient_x64.dll", "BattlEye")]
        [InlineData("npggNT64.des", "GameGuard")]
        [InlineData("pbcl.dll", "PunkBuster")]
        public void AnAntiCheatLibraryInTheGameRefuses(string module, string anticheat)
        {
            var verdict = AntiCheatCheck.Decide(Clean(f => f with { Modules = new[] { "ntdll.dll", "dxgi.dll", module } }));
            Assert.True(verdict.Refuse);
            Assert.Equal(AntiCheatFact.Modules, verdict.Fact);
            Assert.Equal(anticheat, verdict.Name);
        }

        [Fact]
        public void OrdinaryLibrariesAreAllowed()
        {
            Assert.False(AntiCheatCheck.Decide(Clean(f => f with
            {
                Modules = new[] { "ntdll.dll", "KERNEL32.DLL", "dxgi.dll", "d3d12.dll", "GameOverlayRenderer64.dll", "steam_api64.dll", "amdxx64.dll" },
            })).Refuse);
        }
    }
}
