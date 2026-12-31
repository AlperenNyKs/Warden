using System.Text.Json;

namespace Warden.Tests
{
    public class GameProfileTests
    {
        [Fact]
        public void Normalize_CleansProfilesAndKeepsKeysCaseInsensitive()
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>("""
                {"GameProfiles":{"Aces.exe":{"GpuProfile":2,"CpuTempLimit":500},
                                 "bad.exe":{"GpuProfile":9},"none.exe":null," ":{"GpuProfile":1}}}
                """)!;
            cfg.Normalize();

            Assert.Equal(new[] { "Aces.exe" }, cfg.GameProfiles.Keys);
            Assert.Equal(2, cfg.ProfileOf("aces.EXE")!.GpuProfile);
            Assert.Equal(AppConfig.MaxTempLimit, cfg.ProfileOf("aces.exe")!.CpuTempLimit);
        }

        [Fact]
        public void Normalize_NullProfilesBecomeEmpty()
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>("""{"GameProfiles":null}""")!;
            cfg.Normalize();
            Assert.Empty(cfg.GameProfiles);
        }

        [Fact]
        public void Profile_SurvivesSaveAndLoad()
        {
            var cfg = new AppConfig();
            cfg.SetProfile("a.exe", new GameProfile { GpuProfile = 3, GpuTempLimit = 80 });
            var back = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(cfg))!;
            back.Normalize();

            var p = back.ProfileOf("a.exe")!;
            Assert.Equal(3, p.GpuProfile);
            Assert.Null(p.CpuTempLimit);
            Assert.Equal(80, p.GpuTempLimit);
        }

        [Fact]
        public void SetProfile_EmptyRemovesEntry()
        {
            var cfg = new AppConfig();
            cfg.SetProfile("a.exe", new GameProfile { GpuProfile = 3 });
            cfg.SetProfile("A.exe", new GameProfile());
            Assert.Empty(cfg.GameProfiles);
        }

        [Fact]
        public void TempLimits_GameOverridesGlobalFieldByField()
        {
            var cfg = new AppConfig { CpuTempLimit = 90, GpuTempLimit = 85 };
            cfg.SetProfile("a.exe", new GameProfile { CpuTempLimit = 95 });

            Assert.Equal((95, 85), cfg.TempLimitsFor("a.exe"));
            Assert.Equal((90, 85), cfg.TempLimitsFor("b.exe"));
            Assert.Equal((90, 85), cfg.TempLimitsFor(null));
        }

        [Fact]
        public void TempLimits_GlobalAlarmOff_OnlyGameLimitsRemain()
        {
            var cfg = new AppConfig { TempAlarmEnabled = false };
            cfg.SetProfile("a.exe", new GameProfile { CpuTempLimit = 95 });

            Assert.Equal((95, null), cfg.TempLimitsFor("a.exe"));
            Assert.Equal((null, null), cfg.TempLimitsFor(null));
        }

        [Fact]
        public void WatchedGames_AddsProfileOnlyGamesWithDefaultPreset()
        {
            var cfg = new AppConfig { DefaultPresetId = "def" };
            cfg.Rules["a.exe"] = "p1";
            cfg.Rules["c.exe"] = "";          // Sonar profili "Varsayılan"
            cfg.SetProfile("A.exe", new GameProfile { GpuProfile = 1 });
            cfg.SetProfile("b.exe", new GameProfile { GpuProfile = 2 });

            var games = cfg.WatchedGames();
            Assert.Equal(3, games.Count);
            Assert.Equal("def", games["c.exe"]);
            Assert.Equal("p1", games["a.exe"]);
            Assert.Equal("def", games["b.exe"]);
            Assert.Equal("", cfg.Rules["c.exe"]);
        }

        [Fact]
        public void Prune_RemovesProfileOfUninstalledGame()
        {
            var cfg = new AppConfig { ScannedGames = new() { "a.exe", "b.exe" }, DiscoveredGames = new() { "a.exe", "b.exe" } };
            cfg.SetProfile("a.exe", new GameProfile { GpuProfile = 1 });
            cfg.SetProfile("manual.exe", new GameProfile { GpuProfile = 2 });
            cfg.PruneUninstalledGames(new[] { "b.exe" });
            Assert.Equal(new[] { "manual.exe" }, cfg.GameProfiles.Keys);
        }

        [Fact]
        public void GpuState_AppliesOnStartAndRestoresDefaultOnExit()
        {
            var s = new GameGpuProfileState();
            Assert.Null(s.Next(null, 1));        // özel profili olmayan oyun / masaüstü: dokunma
            Assert.Equal(3, s.Next(3, 1));
            s.Applied(3);
            Assert.Null(s.Next(3, 1));           // aynı profil ikinci kez uygulanmaz
            Assert.Equal(4, s.Next(4, 1));       // oyundan oyuna geçiş
            s.Applied(4);
            Assert.Equal(1, s.Next(null, 1));
            s.Applied(null);
            Assert.Null(s.Next(null, 1));
        }

        [Fact]
        public void GpuState_FailedApplyIsRetried()
        {
            var s = new GameGpuProfileState();
            Assert.Equal(3, s.Next(3, 1));       // Applied çağrılmadı
            Assert.Equal(3, s.Next(3, 1));
        }
    }
}
