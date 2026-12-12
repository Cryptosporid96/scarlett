using Scarlett.Models;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class EmulationTests
    {
        // ── Platforms ───────────────────────────────────────────────────

        [Theory]
        [InlineData("psx", "psx")]
        [InlineData("PS2", "ps2")]
        [InlineData("megadrive", "genesis")]
        [InlineData("gamecube", "gc")]
        [InlineData("gc", "gc")]
        [InlineData("n3ds", "n3ds")]
        [InlineData("3ds", "n3ds")]
        [InlineData("tg16", "pcengine")]
        [InlineData("mame", "arcade")]
        public void RomFoldersMapToPlatforms(string folder, string platform) =>
            Assert.Equal(platform, EmuPlatforms.FromFolder(folder)?.Id);

        [Theory]
        [InlineData("bios")]
        [InlineData("model2")]
        [InlineData("")]
        public void UnknownRomFoldersAreSkipped(string folder) => Assert.Null(EmuPlatforms.FromFolder(folder));

        [Theory]
        [InlineData("Sony - PlayStation 2", "ps2")]
        [InlineData("Nintendo - Game Boy Advance.lpl", "gba")]
        [InlineData("Nintendo - Game Boy Color", "gbc")]
        [InlineData("MAME 2003-Plus", "arcade")]
        [InlineData("FBNeo - Arcade Games", "arcade")]
        [InlineData("Sega - Mega Drive - Genesis", "genesis")]
        public void RetroArchPlaylistNamesMapToPlatforms(string name, string platform) =>
            Assert.Equal(platform, EmuPlatforms.FromLibretro(name)?.Id);

        [Fact]
        public void AnUnknownPlatformIsAGenericCartridge()
        {
            Assert.Null(EmuPlatforms.FromLibretro("Some - Future Console"));
            Assert.Same(EmuPlatforms.Other, EmuPlatforms.Get(null));
            Assert.Same(EmuPlatforms.Other, EmuPlatforms.Get("nope"));
        }

        [Fact]
        public void ThePlatformTableIsConsistent()
        {
            var names = EmuPlatforms.All.SelectMany(p => p.Folders.Prepend(p.Id)).Select(n => n.ToLowerInvariant()).ToList();
            Assert.Equal(names.Count, names.Distinct().Count());
            foreach (var p in EmuPlatforms.All)
            {
                Assert.True(p.Emulators.Length + p.Cores.Length > 0, p.Id + " has nothing to run it");
                Assert.All(p.Emulators, id => Assert.NotNull(Emulators.Get(id)));
                Assert.All(p.Extensions, e => Assert.Equal(e.ToLowerInvariant(), e));
                Assert.All(p.Extensions, e => Assert.StartsWith(".", e));
                Assert.Contains(CartridgeTemplates.All, t => t.Id == p.Template);
            }
        }

        [Fact]
        public void EveryCartridgeDrawingHoldsItsArtAndHasAFile()
        {
            Assert.Equal(CartridgeTemplates.All.Count, CartridgeTemplates.All.Select(t => t.Id).Distinct().Count());
            Assert.Equal("cart", CartridgeTemplates.Get("no such drawing").Id);
            string drawings = Path.Combine(RepoRoot(), "Scarlett", "Assets", "Cartridges");
            foreach (var t in CartridgeTemplates.All)
            {
                Assert.True(File.Exists(Path.Combine(drawings, t.Id + ".png")), t.Id + ".png is missing");
                // The art sits inside the outline, and the outline inside the drawing with room for the ring.
                Assert.True(t.Art.X >= t.Outline.X && t.Art.Y >= t.Outline.Y, t.Id);
                Assert.True(t.Art.X + t.Art.Width <= t.Outline.X + t.Outline.Width && t.Art.Y + t.Art.Height <= t.Outline.Y + t.Outline.Height, t.Id);
                Assert.True(t.Outline.X > 20 && t.Outline.X + t.Outline.Width < t.Width - 20, t.Id);
                Assert.StartsWith("M", t.Ring);
            }
        }

        [Fact]
        public void ACartridgeFitsABoxByItsOutline()
        {
            var wide = CartridgeTemplates.Get("snes");
            var (w, h) = wide.Fit(300, 300);
            Assert.Equal(300, w, 3);
            Assert.Equal(300 / wide.Outline.Aspect, h, 3);
            var tall = CartridgeTemplates.Get("case-black");
            (w, h) = tall.Fit(300, 300);
            Assert.Equal(300, h, 3);
            Assert.True(w < 300);
            // The drawing's margin scales with it.
            Assert.Equal(tall.Outline.X * w / tall.Outline.Width, tall.Overhang(w), 6);
        }

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Scarlett.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
        }

        // ── Names ───────────────────────────────────────────────────────

        [Theory]
        [InlineData("Legend of Zelda, The - Ocarina of Time (USA) (Rev 2).z64", "The Legend of Zelda: Ocarina of Time")]
        [InlineData("Super Mario World (USA).sfc", "Super Mario World")]
        [InlineData("Final Fantasy VII (USA) (Disc 2).chd", "Final Fantasy VII (Disc 2)")]
        [InlineData("Metal Gear Solid [SLUS-00594] (Disc 1 of 2).cue", "Metal Gear Solid (Disc 1)")]
        [InlineData("Metroid Prime [GM8E01].nkit.iso", "Metroid Prime")]
        [InlineData("Pokemon_Emerald_(U).gba", "Pokemon Emerald")]
        [InlineData("Simpsons, The - Hit & Run (USA).iso", "The Simpsons: Hit & Run")]
        [InlineData("God of War II.iso", "God of War II")]
        [InlineData("(USA).iso", "(USA)")]
        public void RomFileNamesBecomeGameNames(string file, string name) => Assert.Equal(name, RomNames.Clean(file));

        [Fact]
        public void ThumbnailNamesReplaceTheCharactersFileNamesCannotHold() =>
            Assert.Equal("Ratchet _ Clank_ Up Your Arsenal (USA)", RomNames.ThumbnailName("Ratchet & Clank: Up Your Arsenal (USA)"));

        [Fact]
        public void DiscTracksAndPlaylistDiscsAreNotListedAsGames()
        {
            var psx = EmuPlatforms.Get("psx");
            var files = new[]
            {
                @"C:\roms\psx\Crash (USA).cue", @"C:\roms\psx\Crash (USA).bin",
                @"C:\roms\psx\Gran Turismo (USA).cue", @"C:\roms\psx\Gran Turismo (USA) (Track 1).bin", @"C:\roms\psx\Gran Turismo (USA) (Track 2).bin",
                @"C:\roms\psx\FF7.m3u", @"C:\roms\psx\FF7 (Disc 1).chd", @"C:\roms\psx\FF7 (Disc 2).chd",
                @"C:\roms\psx\Spyro.chd", @"C:\roms\psx\Tekken 3.ccd", @"C:\roms\psx\Tekken 3.img", @"C:\roms\psx\Tekken 3.sub",
                @"C:\roms\psx\metadata.txt", @"C:\roms\psx\systeminfo.txt",
            };
            var text = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                [@"C:\roms\psx\Crash (USA).cue"] = new[] { "FILE \"Crash (USA).bin\" BINARY", "  TRACK 01 MODE2/2352" },
                [@"C:\roms\psx\Gran Turismo (USA).cue"] = new[] { "FILE \"Gran Turismo (USA) (Track 1).bin\" BINARY", "FILE \"Gran Turismo (USA) (Track 2).bin\" BINARY" },
                [@"C:\roms\psx\FF7.m3u"] = new[] { "# discs", "FF7 (Disc 1).chd", "FF7 (Disc 2).chd" },
            };

            var games = RomNames.Launchable(files, psx, f => text.TryGetValue(f, out var lines) ? lines : throw new IOException());

            Assert.Equal(new[] { "Crash (USA).cue", "FF7.m3u", "Gran Turismo (USA).cue", "Spyro.chd", "Tekken 3.ccd" }, games.Select(Path.GetFileName));
        }

        [Fact]
        public void DreamcastTracksAreCoveredByTheirIndex()
        {
            var files = new[] { @"C:\dc\Sonic\Sonic.gdi", @"C:\dc\Sonic\track01.bin", @"C:\dc\Sonic\track03.bin", @"C:\dc\Ikaruga.chd" };
            var games = RomNames.Launchable(files, EmuPlatforms.Get("dreamcast"),
                _ => new[] { "3", "1 0 4 2352 track01.bin 0", "3 45000 4 2352 \"track03.bin\" 0" });
            Assert.Equal(new[] { @"C:\dc\Ikaruga.chd", @"C:\dc\Sonic\Sonic.gdi" }, games);
        }

        // ── Emulator settings ───────────────────────────────────────────

        [Fact]
        public void ReadsDolphinGameFolders()
        {
            var folders = EmulatorConfigs.DolphinGameFolders("[Interface]\nThemeName = Clean\n[General]\nISOPaths = 2\nRecursiveISOPaths = True\nISOPath0 = D:/Games/GameCube\nISOPath1 = E:\\Wii\n");
            Assert.Equal(new[] { new GameFolder(@"D:\Games\GameCube", true), new GameFolder(@"E:\Wii", true) }, folders);
            Assert.Empty(EmulatorConfigs.DolphinGameFolders("[Core]\nISOPath0 = C:\\wrong-section"));
        }

        [Fact]
        public void ReadsGameListFoldersFromPcsx2AndDuckStation()
        {
            var folders = EmulatorConfigs.GameListFolders("[UI]\nTheme = dark\n[GameList]\nRecursivePaths = D:\\PS2\nRecursivePaths = E:/More PS2\nPaths = C:\\Flat\n[Folders]\nBios = bios\n");
            Assert.Equal(new[] { new GameFolder(@"D:\PS2", true), new GameFolder(@"E:\More PS2", true), new GameFolder(@"C:\Flat", false) }, folders);
        }

        [Fact]
        public void ReadsPpssppFolders()
        {
            const string ini = "[General]\nCurrentDirectory = D:/PSP\n[Recent]\nFileName0 = D:/PSP/Lumines.iso\nFileName1 = \n";
            Assert.Equal(new[] { new GameFolder(@"D:\PSP", false) }, EmulatorConfigs.PpssppGameFolders(ini));
            Assert.Equal(new[] { @"D:\PSP\Lumines.iso" }, EmulatorConfigs.PpssppRecent(ini));
        }

        [Fact]
        public void ReadsARetroArchPlaylist()
        {
            const string json = """
                {
                  "version": "1.5",
                  "default_core_path": "C:\\RetroArch\\cores\\mgba_libretro.dll",
                  "default_core_name": "Nintendo - Game Boy Advance (mGBA)",
                  "items": [
                    { "path": "D:/roms/gba/Advance Wars (USA).zip#Advance Wars (USA).gba", "label": "Advance Wars (USA)",
                      "core_path": "DETECT", "core_name": "DETECT", "crc32": "00000000|crc", "db_name": "Nintendo - Game Boy Advance.lpl" },
                    { "path": "D:\\roms\\gba\\Metroid Fusion.gba", "label": "Metroid Fusion", "core_path": "C:\\RetroArch\\cores\\vba_next_libretro.dll" },
                    { "label": "no path" }
                  ]
                }
                """;
            var items = EmulatorConfigs.RetroArchPlaylist(json, out var core);
            Assert.Equal(@"C:\RetroArch\cores\mgba_libretro.dll", core);
            Assert.Equal(2, items.Count);
            Assert.Equal(new PlaylistItem(@"D:\roms\gba\Advance Wars (USA).zip#Advance Wars (USA).gba", "Advance Wars (USA)", null, "Nintendo - Game Boy Advance.lpl"), items[0]);
            Assert.Equal(@"C:\RetroArch\cores\vba_next_libretro.dll", items[1].CorePath);
        }

        [Fact]
        public void ReadsAnOldStyleRetroArchPlaylist()
        {
            var items = EmulatorConfigs.RetroArchPlaylist(
                "D:\\roms\\snes\\Chrono Trigger.sfc\nChrono Trigger\nC:\\RetroArch\\cores\\snes9x_libretro.dll\nSnes9x\nDETECT\nNintendo - Super Nintendo Entertainment System.lpl\n", out var core);
            Assert.Null(core);
            Assert.Equal(new PlaylistItem(@"D:\roms\snes\Chrono Trigger.sfc", "Chrono Trigger", @"C:\RetroArch\cores\snes9x_libretro.dll",
                "Nintendo - Super Nintendo Entertainment System.lpl"), Assert.Single(items));
            Assert.Empty(EmulatorConfigs.RetroArchPlaylist("{ not json", out _));
        }

        [Fact]
        public void ReadsRetroArchFolderSettings()
        {
            const string cfg = "playlist_directory = \":\\playlists\"\nlibretro_directory = \"D:/cores\"\nthumbnails_directory = \"default\"\n";
            Assert.Equal(@"C:\RetroArch\playlists", EmulatorConfigs.RetroArchFolder(cfg, "playlist_directory", @"C:\RetroArch"));
            Assert.Equal(@"D:\cores", EmulatorConfigs.RetroArchFolder(cfg, "libretro_directory", @"C:\RetroArch"));
            Assert.Null(EmulatorConfigs.RetroArchFolder(cfg, "thumbnails_directory", @"C:\RetroArch"));
            Assert.Null(EmulatorConfigs.RetroArchFolder(cfg, "system_directory", @"C:\RetroArch"));
        }

        [Fact]
        public void ReadsEmuDeckSettings()
        {
            var settings = EmulatorConfigs.EmuDeckSettings("$emulationPath=\"D:\\Emulation\"\r\n$romsPath = 'D:\\Emulation\\roms'\r\n$doInstallRA=\"true\"\r\n# $ignored\r\n");
            Assert.Equal(@"D:\Emulation", settings["EmulationPath"]);
            Assert.Equal(@"D:\Emulation\roms", settings["romsPath"]);
        }

        [Fact]
        public void ReadsCemuRpcs3RyujinxAndXemuFolders()
        {
            Assert.Equal(new[] { new GameFolder(@"D:\WiiU", true), new GameFolder(@"E:\More", true) },
                EmulatorConfigs.CemuGameFolders("<content><GamePaths><Entry>D:/WiiU</Entry><Entry>E:\\More</Entry><Entry> </Entry></GamePaths></content>"));
            Assert.Empty(EmulatorConfigs.CemuGameFolders("<content"));
            Assert.Equal("Mario Kart 8", EmulatorConfigs.WiiUTitle("<menu><longname_en type=\"string\">Mario Kart\n8</longname_en></menu>"));
            Assert.Equal(new[] { @"D:\PS3\Demon's Souls", @"C:\rpcs3\dev_hdd0\game\NPUB30704" },
                EmulatorConfigs.Rpcs3GameFolders("BLUS30443: D:/PS3/Demon's Souls/\nNPUB30704: C:/rpcs3/dev_hdd0/game/NPUB30704/\n"));
            Assert.Equal(new[] { new GameFolder(@"D:\Switch", true) }, EmulatorConfigs.RyujinxGameFolders("{ \"version\": 51, \"game_dirs\": [ \"D:/Switch\" ] }"));
            Assert.Equal(new[] { new GameFolder(@"D:\Xbox", false) }, EmulatorConfigs.XemuGameFolders("[sys.files]\ndvd_path = 'D:\\Xbox\\Halo.iso'\n"));
        }

        [Fact]
        public void ReadsAPlayStationTitle()
        {
            // Two entries: CATEGORY ("DG"), then TITLE.
            var keys = Encoding.ASCII.GetBytes("CATEGORY\0TITLE\0\0");
            var data = new byte[4 + 16];
            Encoding.ASCII.GetBytes("DG\0").CopyTo(data, 0);
            Encoding.UTF8.GetBytes("Demon's Souls\0").CopyTo(data, 4);
            var sfo = new List<byte> { 0, (byte)'P', (byte)'S', (byte)'F', 1, 1, 0, 0 };
            int keyTable = 20 + 2 * 16;
            sfo.AddRange(BitConverter.GetBytes(keyTable));
            sfo.AddRange(BitConverter.GetBytes(keyTable + keys.Length));
            sfo.AddRange(BitConverter.GetBytes(2));
            void Entry(ushort key, int length, int max, int offset)
            {
                sfo.AddRange(BitConverter.GetBytes(key));
                sfo.AddRange(BitConverter.GetBytes((ushort)0x0204));
                sfo.AddRange(BitConverter.GetBytes(length));
                sfo.AddRange(BitConverter.GetBytes(max));
                sfo.AddRange(BitConverter.GetBytes(offset));
            }
            Entry(0, 3, 4, 0);
            Entry(9, 14, 16, 4);
            sfo.AddRange(keys);
            sfo.AddRange(data);

            Assert.Equal("Demon's Souls", EmulatorConfigs.SfoTitle(sfo.ToArray()));
            Assert.Null(EmulatorConfigs.SfoTitle(new byte[] { 1, 2, 3 }));
        }

        [Fact]
        public void TellsGameCubeDiscsFromWiiDiscs()
        {
            var wii = new byte[0x60];
            new byte[] { 0x5D, 0x1C, 0x9E, 0xA3 }.CopyTo(wii, 0x18);
            var gc = new byte[0x60];
            new byte[] { 0xC2, 0x33, 0x9F, 0x3D }.CopyTo(gc, 0x1C);
            var rvz = new byte[0x60];
            rvz[0x4B] = 2;
            var gcz = new byte[0x60];
            BitConverter.GetBytes(0xB10BC001).CopyTo(gcz, 0);

            Assert.Equal("wii", EmulatorConfigs.DolphinPlatform(".iso", wii, 4_699_979_776));
            Assert.Equal("gc", EmulatorConfigs.DolphinPlatform(".iso", gc, 1_459_978_240));
            Assert.Equal("wii", EmulatorConfigs.DolphinPlatform(".rvz", rvz, 100));
            Assert.Equal("gc", EmulatorConfigs.DolphinPlatform(".gcz", gcz, 100));
            Assert.Equal("wii", EmulatorConfigs.DolphinPlatform(".WBFS", Array.Empty<byte>(), 0));
            Assert.Equal("gc", EmulatorConfigs.DolphinPlatform(".iso", new byte[0x60], 1_000_000_000)); // no magic: by size
            Assert.Null(EmulatorConfigs.DolphinPlatform(".rvz", new byte[8], 100));
            Assert.Null(EmulatorConfigs.DolphinPlatform(".txt", wii, 100));
        }

        // ── Command lines ───────────────────────────────────────────────

        [Theory]
        [InlineData("dolphin", "-b -e \"D:\\roms\\gc\\Game (USA).rvz\" -C Dolphin.Display.Fullscreen=True")]
        [InlineData("pcsx2", "-batch -fullscreen -- \"D:\\roms\\gc\\Game (USA).rvz\"")]
        [InlineData("duckstation", "-batch -fullscreen -- \"D:\\roms\\gc\\Game (USA).rvz\"")]
        [InlineData("rpcs3", "--no-gui --fullscreen \"D:\\roms\\gc\\Game (USA).rvz\"")]
        [InlineData("cemu", "-f -g \"D:\\roms\\gc\\Game (USA).rvz\"")]
        [InlineData("ppsspp", "--fullscreen \"D:\\roms\\gc\\Game (USA).rvz\"")]
        [InlineData("xemu", "-full-screen -dvd_path \"D:\\roms\\gc\\Game (USA).rvz\"")]
        public void BuildsEachEmulatorsCommandLine(string emulator, string arguments)
        {
            var installed = new InstalledEmulator(Emulators.Get(emulator)!, @"C:\Emu\emu.exe");
            var command = Emulators.Command(installed, @"D:\roms\gc\Game (USA).rvz");
            Assert.Equal(@"C:\Emu\emu.exe", command.Exe);
            Assert.Equal(arguments, command.Arguments);
        }

        [Fact]
        public void BuildsARetroArchCommandLineWithItsCore()
        {
            var retroArch = new InstalledEmulator(Emulators.Get("retroarch")!, @"C:\RetroArch\retroarch.exe");
            var command = Emulators.Command(retroArch, @"D:\roms\snes\Game.zip#Game.sfc", @"C:\RetroArch\cores\snes9x_libretro.dll");
            Assert.Equal("-L \"C:\\RetroArch\\cores\\snes9x_libretro.dll\" \"D:\\roms\\snes\\Game.zip#Game.sfc\" -f", command.Arguments);
            Assert.Equal("snes9x", Emulators.CoreName(@"C:\RetroArch\cores\snes9x_libretro.dll"));
            Assert.Equal("snes9x", Emulators.CoreOf("retroarch:snes9x"));
            Assert.Null(Emulators.CoreOf("dolphin"));
            Assert.Equal("retroarch", Emulators.BaseId("retroarch:snes9x"));
        }

        [Fact]
        public void ArgumentsCannotBreakOutOfTheirQuotes()
        {
            Assert.Equal("\"C:\\Games\\Folder\"", Emulators.Quote("C:\\Games\\Folder\\"));
            Assert.Equal("\"a b\"", Emulators.Quote("a\" b"));
        }

        [Fact]
        public void OnlyTheLastStartedGameOfAnEmulatorIsRunning()
        {
            Game Emu(string name, string exe, long played) => new() { Key = name, Name = name, Source = GameSource.Emulated, LaunchTarget = exe, LastPlayed = played };
            var steam = new Game { Key = "steam:1", Name = "PC game", Source = GameSource.Steam };
            var older = Emu("older", @"C:\Emu\Dolphin.exe", 10);
            var newer = Emu("newer", @"c:\emu\dolphin.exe", 20);
            var other = Emu("other", @"C:\Emu\pcsx2-qt.exe", 5);

            Assert.Equal(new[] { steam, newer, other }, Emulators.RunningOnly(new[] { steam, older, newer, other }));
        }

        [Theory]
        [InlineData(1000L, 1000L, true)]   // started with the launch
        [InlineData(1005L, 1000L, true)]   // or after it
        [InlineData(999L, 1000L, true)]    // within the second LastPlayed was cut to
        [InlineData(900L, 1000L, false)]   // opened on its own before the game's launch
        [InlineData(null, 1000L, true)]    // start unknown: as before
        [InlineData(1000L, 0L, false)]     // a game never launched is not what any emulator runs
        [InlineData(null, 0L, false)]
        public void AnEmulatorRunsTheGameOnlyWhenStartedForIt(long? processStart, long lastPlayed, bool expected) =>
            Assert.Equal(expected, Emulators.StartedForGame(processStart, lastPlayed));

        // ── The whole scan, over a made-up EmuDeck install ──────────────

        [Fact]
        public void ScansAnEmuDeckInstall()
        {
            using var temp = new TempFolder();
            string emus = temp.Dir("AppData", "EmuDeck", "Emulators");
            string emulation = temp.Dir("Emulation");
            temp.File(Path.Combine("AppData", "EmuDeck", "settings.ps1"), $"$emulationPath=\"{emulation}\"\r\n$romsPath=\"{emulation}\\roms\"\r\n");

            string retroArch = temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "RetroArch", "retroarch.exe"));
            string snes9x = temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "RetroArch", "cores", "snes9x_libretro.dll"));
            string mgba = temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "RetroArch", "cores", "mgba_libretro.dll"));
            string dolphin = temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "Dolphin-x64", "Dolphin.exe"));
            string pcsx2 = temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "PCSX2-Qt", "pcsx2-qtx64.exe"));
            string rpcs3 = temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "RPCS3", "rpcs3.exe"));

            // ROM folders, as EmuDeck lays them out.
            string zelda = temp.File(Path.Combine("Emulation", "roms", "snes", "Legend of Zelda, The - A Link to the Past (USA).sfc"));
            temp.File(Path.Combine("Emulation", "roms", "snes", "systeminfo.txt"), "not a game");
            string crash = temp.File(Path.Combine("Emulation", "roms", "psx", "Crash Bandicoot (USA).cue"), "FILE \"Crash Bandicoot (USA).bin\" BINARY\r\n");
            temp.File(Path.Combine("Emulation", "roms", "psx", "Crash Bandicoot (USA).bin"));
            string gow = temp.File(Path.Combine("Emulation", "roms", "ps2", "God of War (USA).iso"));
            string prime = temp.File(Path.Combine("Emulation", "roms", "gamecube", "Metroid Prime (USA).rvz"));
            string souls = temp.File(Path.Combine("Emulation", "roms", "ps3", "Demons Souls.ps3", "PS3_GAME", "USRDIR", "EBOOT.BIN"));
            temp.File(Path.Combine("Emulation", "roms", "bios", "scph1001.bin"));
            string cover = temp.File(Path.Combine("Emulation", "storage", "downloaded_media", "ps2", "covers", "God of War (USA).png"));

            // A Dolphin game folder outside EmuDeck, holding one Wii and one GameCube disc.
            var wiiDisc = new byte[0x60];
            new byte[] { 0x5D, 0x1C, 0x9E, 0xA3 }.CopyTo(wiiDisc, 0x18);
            var gcDisc = new byte[0x60];
            new byte[] { 0xC2, 0x33, 0x9F, 0x3D }.CopyTo(gcDisc, 0x1C);
            string galaxy = temp.Bytes(Path.Combine("Games", "Super Mario Galaxy.iso"), wiiDisc);
            string melee = temp.Bytes(Path.Combine("Games", "Super Smash Bros. Melee.iso"), gcDisc);
            temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "Dolphin-x64", "User", "Config", "Dolphin.ini"),
                $"[General]\nISOPaths = 1\nISOPath0 = {temp.Path("Games").Replace('\\', '/')}\n");

            // A RetroArch playlist with a game outside the ROM folders, and one that's already been found.
            string fusion = temp.File(Path.Combine("Other", "Metroid Fusion (USA).gba"));
            string thumb = temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "RetroArch", "thumbnails", "Nintendo - Game Boy Advance", "Named_Boxarts", "Metroid Fusion (USA).png"));
            temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "RetroArch", "playlists", "Nintendo - Game Boy Advance.lpl"),
                "{ \"items\": [ { \"path\": " + Json(fusion) + ", \"label\": \"Metroid Fusion (USA)\", \"core_path\": \"DETECT\", \"db_name\": \"Nintendo - Game Boy Advance.lpl\" }, " +
                "{ \"path\": " + Json(zelda) + ", \"label\": \"Zelda\", \"core_path\": " + Json(snes9x) + " }, " +
                "{ \"path\": \"Z:\\\\gone\\\\Missing.gba\", \"label\": \"Missing\" } ] }");
            temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "RetroArch", "playlists", "content_history.lpl"),
                "{ \"items\": [ { \"path\": " + Json(temp.File(Path.Combine("Other", "History Only.gba"))) + ", \"label\": \"History Only\" } ] }");

            var places = new EmulationPlaces { AppData = temp.Path("AppData"), Documents = temp.Path("Documents") };
            places.EmuDeckSettings.Add(temp.Path("AppData", "EmuDeck", "settings.ps1"));
            places.EmulatorParents.Add(emus);

            var result = EmulationScan.Run(places);

            Assert.Equal(new[] { "retroarch", "dolphin", "pcsx2", "rpcs3" }, result.Emulators.Select(e => e.Def.Id));
            var games = result.Games.ToDictionary(g => g.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(new[] { crash, gow, souls, galaxy, melee, prime, fusion, zelda }.OrderBy(p => p), games.Keys.OrderBy(p => p));

            Assert.Equal("The Legend of Zelda: A Link to the Past", games[zelda].Name);
            Assert.Equal("EmuDeck", games[zelda].Origin);
            Assert.Equal("retroarch:snes9x", games[zelda].Emulator);
            Assert.Equal(new EmulatorCommand(retroArch, $"-L \"{snes9x}\" \"{zelda}\" -f"), games[zelda].Command);

            Assert.Equal("ps2", games[gow].Platform.Id);
            Assert.Equal(new EmulatorCommand(pcsx2, $"-batch -fullscreen -- \"{gow}\""), games[gow].Command);
            Assert.Equal(cover, games[gow].LocalCover);

            Assert.Equal("gc", games[prime].Platform.Id);
            Assert.Equal(new EmulatorCommand(dolphin, $"-b -e \"{prime}\" -C Dolphin.Display.Fullscreen=True"), games[prime].Command);
            Assert.Equal(("wii", "Dolphin"), (games[galaxy].Platform.Id, games[galaxy].Origin));
            Assert.Equal("gc", games[melee].Platform.Id);
            Assert.Equal("Super Smash Bros. Melee", games[melee].Name);

            Assert.Equal("Demons Souls", games[souls].Name);
            Assert.Equal(new EmulatorCommand(rpcs3, $"--no-gui --fullscreen \"{souls}\""), games[souls].Command);

            // No PlayStation emulator and no PlayStation core: listed, but it can't be added.
            Assert.False(games[crash].Playable);
            Assert.Null(games[crash].Emulator);

            Assert.Equal(("gba", "RetroArch", "Metroid Fusion"), (games[fusion].Platform.Id, games[fusion].Origin, games[fusion].Name));
            Assert.Equal(new EmulatorCommand(retroArch, $"-L \"{mgba}\" \"{fusion}\" -f"), games[fusion].Command);
            Assert.Equal(thumb, games[fusion].LocalCover);

            var game = EmulationScan.ToGame(games[gow], added: 123);
            Assert.Equal(EmulationScan.KeyFor(gow.ToUpperInvariant()), game.Key);
            Assert.StartsWith("emu:", game.Key);
            Assert.Equal((GameSource.Emulated, "ps2", "pcsx2", LaunchKind.Exe, pcsx2, gow), (game.Source, game.Platform, game.Emulator, game.LaunchKind, game.LaunchTarget, game.SourceId));
            Assert.Equal(Path.GetDirectoryName(pcsx2), game.WorkingDir);
            Assert.False(EmulationScan.Update(game, games[gow]));

            game.LaunchTarget = @"C:\old\pcsx2.exe";
            Assert.True(EmulationScan.Update(game, games[gow]));
            Assert.Equal(pcsx2, game.LaunchTarget);
        }

        [Fact]
        public void ReadsThePlaylistsOfEveryRetroArch()
        {
            using var temp = new TempFolder();
            // EmuDeck's RetroArch, found first, and one installed by hand that has the only NES core and the playlist.
            string emuDeck = temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "RetroArch", "retroarch.exe"));
            string snes9x = temp.File(Path.Combine("AppData", "EmuDeck", "Emulators", "RetroArch", "cores", "snes9x_libretro.dll"));
            string own = temp.File(Path.Combine("Programs", "RetroArch", "retroarch.exe"));
            string fceumm = temp.File(Path.Combine("Programs", "RetroArch", "cores", "fceumm_libretro.dll"));
            string ownSnes9x = temp.File(Path.Combine("Programs", "RetroArch", "cores", "snes9x_libretro.dll"));
            temp.File(Path.Combine("Programs", "RetroArch", "retroarch.cfg"), "playlist_directory = \":\\playlists\"\nlibretro_directory = \":\\cores\"\n");

            string mario = temp.File(Path.Combine("Games", "NES", "Super Mario Bros. (World).nes"));
            string metroid = temp.File(Path.Combine("Games", "SNES", "Super Metroid (USA).sfc"));
            string zelda = temp.File(Path.Combine("Games", "NES", "Legend of Zelda, The (USA).nes"));
            temp.File(Path.Combine("Programs", "RetroArch", "playlists", "Nintendo - Nintendo Entertainment System.lpl"),
                "{ \"items\": [ { \"path\": " + Json(mario) + ", \"label\": \"Super Mario Bros. (World)\", \"core_path\": " + Json(fceumm) + ", \"db_name\": \"Nintendo - Nintendo Entertainment System.lpl\" }, " +
                "{ \"path\": " + Json(zelda) + ", \"label\": \"Legend of Zelda, The (USA)\", \"core_path\": \"DETECT\" } ] }");
            temp.File(Path.Combine("Programs", "RetroArch", "playlists", "Nintendo - Super Nintendo Entertainment System.lpl"),
                "{ \"items\": [ { \"path\": " + Json(metroid) + ", \"label\": \"Super Metroid (USA)\", \"core_path\": \"DETECT\" } ] }");

            var places = new EmulationPlaces { AppData = temp.Path("AppData"), Documents = temp.Path("Documents") };
            places.EmulatorParents.Add(temp.Path("AppData", "EmuDeck", "Emulators"));
            places.EmulatorParents.Add(temp.Path("Programs"));

            var result = EmulationScan.Run(places);

            // Listed once, as the copy found first.
            Assert.Equal(emuDeck, Assert.Single(result.Emulators).Exe);
            var games = result.Games.ToDictionary(g => g.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(3, games.Count);
            Assert.Equal(("Super Mario Bros.", "nes", "RetroArch", "retroarch:fceumm"),
                (games[mario].Name, games[mario].Platform.Id, games[mario].Origin, games[mario].Emulator));
            // Each starts with the RetroArch whose playlist it is in, and that copy's cores.
            Assert.Equal(new EmulatorCommand(own, $"-L \"{fceumm}\" \"{mario}\" -f"), games[mario].Command);
            Assert.Equal(new EmulatorCommand(own, $"-L \"{fceumm}\" \"{zelda}\" -f"), games[zelda].Command);
            Assert.Equal(new EmulatorCommand(own, $"-L \"{ownSnes9x}\" \"{metroid}\" -f"), games[metroid].Command);
            Assert.NotEqual(snes9x, ownSnes9x);
        }

        // ── Games and emulators added by hand ───────────────────────────

        [Theory]
        [InlineData(null, "{rom}")]
        [InlineData("   ", "{rom}")]
        [InlineData("-f \"{rom}\"", "-f {rom}")]
        [InlineData(" --fullscreen {rom} ", "--fullscreen {rom}")]
        public void LaunchOptionsDefaultToTheGameFile(string? typed, string kept) => Assert.Equal(kept, HandAdded.Arguments(typed));

        [Fact]
        public void AnEmulatorAddedByHandStartsAGameWithItsLaunchOptions()
        {
            Assert.Equal("custom-mesen", HandAdded.NewId(@"C:\Emu\Mesen.exe", Array.Empty<string>()));
            Assert.Equal("custom-mesen-2", HandAdded.NewId(@"D:\Other\Mesen.exe", new[] { "custom-mesen" }));
            Assert.True(HandAdded.IsCustom("custom-mesen"));
            Assert.False(HandAdded.IsCustom("retroarch:mesen"));

            var mesen = HandAdded.Emulator("custom-mesen", "Mesen", @"C:\Emu\Mesen.exe", "--fullscreen \"{rom}\"");
            var command = Emulators.Command(mesen, @"D:\Games\Super Mario Bros. (World).nes");
            Assert.Equal(new EmulatorCommand(@"C:\Emu\Mesen.exe", "--fullscreen \"D:\\Games\\Super Mario Bros. (World).nes\""), command);

            var game = HandAdded.ToGame("Super Mario Bros.", EmuPlatforms.Get("nes"), @"D:\Games\Super Mario Bros. (World).nes", "custom-mesen", command, added: 5);
            Assert.True(game.ByHand);
            Assert.Equal((GameSource.Emulated, "nes", "custom-mesen", @"C:\Emu\Mesen.exe", command.Arguments, @"C:\Emu"),
                (game.Source, game.Platform, game.Emulator, game.LaunchTarget, game.LaunchArgs, game.WorkingDir));
            Assert.Equal(EmulationScan.KeyFor(@"D:\Games\Super Mario Bros. (World).nes"), game.Key);
        }

        [Theory]
        [InlineData(@"D:\Games\Mario.nes", null, "nes")]              // a file type only one system has
        [InlineData(@"D:\Games\Tetris.gb", null, "gb")]               // Game Boy and Game Boy Color share it: the first
        [InlineData(@"D:\Games\Game.iso", null, "other")]             // shared by many systems
        [InlineData(@"D:\roms\ps2\Game.iso", null, "ps2")]           // the folder says
        [InlineData(@"D:\Games\Game.iso", "pcsx2", "ps2")]            // the emulator says
        [InlineData(@"D:\Games\Game.wbfs", "dolphin", "wii")]         // of the systems the emulator runs, the one with this file type
        [InlineData(@"D:\Games\Game.zip", "retroarch:snes9x", "snes")]
        [InlineData(@"D:\Games\Mario.nes", "custom-mesen", "nes")]    // an emulator Scarlett doesn't know: the file type
        public void GuessesAGameFilesSystem(string file, string? emulator, string platform) =>
            Assert.Equal(platform, HandAdded.GuessPlatform(file, emulator).Id);

        [Fact]
        public void OffersACoreThatRunsTheGame()
        {
            var installed = new[] { "snes9x", "fceumm", "mgba" };
            Assert.Equal("fceumm", HandAdded.GuessCore(@"D:\Games\Mario.nes", installed));
            Assert.Equal("mgba", HandAdded.GuessCore(@"D:\Games\Tetris.gb", installed));
            Assert.Equal("fceumm", HandAdded.GuessCore(@"D:\Games\Unknown.xyz", installed)); // nothing says: the first by name
            Assert.Null(HandAdded.GuessCore(@"D:\Games\Mario.nes", Array.Empty<string>()));
        }

        [Fact]
        public void FindsStandaloneEmulatorsAndTheirOwnGameFolders()
        {
            using var temp = new TempFolder();
            string duck = temp.File(Path.Combine("Program Files", "DuckStation", "duckstation-qt-x64-ReleaseLTCG.exe"));
            temp.File(Path.Combine("Program Files", "Paint", "paint.exe"));
            string spyro = temp.File(Path.Combine("PS1", "Platformers", "Spyro the Dragon (USA).chd"));
            temp.File(Path.Combine("Documents", "DuckStation", "settings.ini"), $"[GameList]\nRecursivePaths = {temp.Path("PS1")}\n");
            string cemu = temp.File(Path.Combine("Tools", "cemu_2.0", "Cemu.exe"));
            string kart = temp.File(Path.Combine("WiiU", "Mario Kart 8 [AMKE01]", "code", "Turbo.rpx"));
            temp.File(Path.Combine("WiiU", "Mario Kart 8 [AMKE01]", "meta", "meta.xml"), "<menu><longname_en>MARIO KART 8</longname_en></menu>");
            temp.File(Path.Combine("Tools", "cemu_2.0", "settings.xml"), $"<content><GamePaths><Entry>{temp.Path("WiiU")}</Entry></GamePaths></content>");

            var places = new EmulationPlaces { AppData = temp.Path("AppData"), Documents = temp.Path("Documents") };
            places.EmulatorParents.Add(temp.Path("Program Files"));
            places.EmulatorDirs.Add(temp.Path("Tools", "cemu_2.0"));

            var result = EmulationScan.Run(places);

            Assert.Equal(new[] { "duckstation", "cemu" }, result.Emulators.Select(e => e.Def.Id));
            var games = result.Games.ToDictionary(g => g.Path, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(2, games.Count);
            Assert.Equal(("Spyro the Dragon", "psx", "DuckStation"), (games[spyro].Name, games[spyro].Platform.Id, games[spyro].Origin));
            Assert.Equal(new EmulatorCommand(duck, $"-batch -fullscreen -- \"{spyro}\""), games[spyro].Command);
            Assert.Equal(("MARIO KART 8", "wiiu"), (games[kart].Name, games[kart].Platform.Id));
            Assert.Equal(new EmulatorCommand(cemu, $"-f -g \"{kart}\""), games[kart].Command);
        }

        [Fact]
        public void NothingInstalledFindsNothing()
        {
            using var temp = new TempFolder();
            var places = new EmulationPlaces { AppData = temp.Path("AppData"), Documents = temp.Path("Documents") };
            places.EmuDeckSettings.Add(temp.Path("missing", "settings.ps1"));
            places.EmulatorParents.Add(temp.Path("missing"));
            places.RomRoots.Add(temp.Path("missing", "roms"));

            var result = EmulationScan.Run(places);

            Assert.Empty(result.Emulators);
            Assert.Empty(result.Games);
        }

        // ── Library ─────────────────────────────────────────────────────

        [Fact]
        public void AnEmulatedGameIsNotMergedWithTheSameTitleFromAStore()
        {
            var steam = new Game { Key = "steam:1", Name = "Resident Evil 4", Source = GameSource.Steam, SourceId = "1" };
            var gc = new Game { Key = "emu:aaa", Name = "Resident Evil 4", Source = GameSource.Emulated, Platform = "gc", SourceId = @"D:\re4.rvz" };
            var wii = new Game { Key = "emu:bbb", Name = "Resident Evil 4", Source = GameSource.Emulated, Platform = "wii", SourceId = @"D:\re4.wbfs" };
            var owned = new Dictionary<GameSource, List<StoreItem>>
            {
                [GameSource.Epic] = new() { new StoreItem { Id = "re4", Title = "Resident Evil 4", Source = GameSource.Epic } },
            };

            var entries = LibraryCatalog.Build(new[] { steam, gc, wii }, Array.Empty<Game>(), owned);

            Assert.Equal(3, entries.Count);
            Assert.Same(gc, Assert.Single(entries.Single(e => e.Key == "emu:aaa").Games));
            Assert.Empty(entries.Single(e => e.Key == "emu:aaa").Owned);
            Assert.Single(entries.Single(e => e.Games.Contains(steam)).Owned);
            Assert.Same(steam, LibraryCatalog.FindByTitle(entries, "Resident Evil 4")!.Primary);
            Assert.Equal("emu:bbb", LibraryCatalog.FindOrCreate(entries.Where(e => e.Key != "emu:bbb"), wii).Key);
            Assert.Equal("Resident Evil 4", gc.MatchName);
        }

        private static string Json(string value) => "\"" + value.Replace("\\", "\\\\") + "\"";

        private sealed class TempFolder : IDisposable
        {
            private readonly string _root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "scarlett-emu-" + Guid.NewGuid().ToString("N")[..8]);

            public TempFolder() => Directory.CreateDirectory(_root);

            public string Path(params string[] parts) => System.IO.Path.Combine(parts.Prepend(_root).ToArray());

            public string Dir(params string[] parts) => Directory.CreateDirectory(Path(parts)).FullName;

            public string File(string relative, string content = "") => Bytes(relative, Encoding.UTF8.GetBytes(content));

            public string Bytes(string relative, byte[] content)
            {
                var path = Path(relative);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                System.IO.File.WriteAllBytes(path, content);
                return path;
            }

            public void Dispose()
            {
                try { Directory.Delete(_root, recursive: true); }
                catch (IOException) { }
            }
        }
    }
}
