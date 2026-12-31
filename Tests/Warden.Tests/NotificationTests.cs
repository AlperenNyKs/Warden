using System.Text.Json;

namespace Warden.Tests
{
    public class NotificationTests
    {
        private static readonly DateTime T0 = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void EveryKind_IsOnByDefault()
        {
            var cfg = new AppConfig();
            Assert.All(Enum.GetValues<NotifyKind>(), k => Assert.True(cfg.IsNotifyOn(k)));
        }

        [Fact]
        public void OldConfig_KeepsSummaryAndAlarmChoice()
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>("""{"SessionSummaryEnabled":false,"TempAlarmEnabled":false}""")!;
            cfg.Normalize();
            Assert.False(cfg.IsNotifyOn(NotifyKind.SessionSummary));
            Assert.False(cfg.IsNotifyOn(NotifyKind.TempAlarm));
            cfg.SetNotification(NotifyKind.TempAlarm, true, NotifyLevel.Normal);
            Assert.True(cfg.TempAlarmEnabled);
        }

        [Fact]
        public void Normalize_DropsUnknownEntries()
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>("""
                {"NotifyInGame":9,"NotifyCorner":-1,"Notifications":{"Nope":{"Enabled":false},"Update":null,"GameScan":{"Enabled":false,"Level":0}}}
                """)!;
            cfg.Normalize();
            Assert.Equal(NotifyInGame.Hold, cfg.NotifyInGame);
            Assert.Equal(NotifyCorner.BottomRight, cfg.NotifyCorner);
            Assert.Equal(new[] { "GameScan" }, cfg.Notifications.Keys);
            Assert.False(cfg.IsNotifyOn(NotifyKind.GameScan));
        }

        [Fact]
        public void Disabled_IsNeverShownOrHeld()
        {
            var cfg = new AppConfig();
            cfg.SetNotification(NotifyKind.Update, false, NotifyLevel.Important);
            var r = new NotificationRouter();
            Assert.False(r.Route(NotifyKind.Update, "u", cfg, inGame: false, T0));
            Assert.False(r.Route(NotifyKind.Update, "u", cfg, inGame: true, T0));
            Assert.Empty(r.TakeHeld());
        }

        [Fact]
        public void Hold_KeepsLastTextPerKindUntilGameEnds()
        {
            var cfg = new AppConfig();
            var r = new NotificationRouter();
            Assert.False(r.Route(NotifyKind.PingSpike, "ping 1", cfg, true, T0));
            Assert.False(r.Route(NotifyKind.PingSpike, "ping 2", cfg, true, T0));
            Assert.False(r.Route(NotifyKind.Battery, "battery", cfg, true, T0));
            Assert.False(r.Route(NotifyKind.PresetSwitched, "preset", cfg, true, T0));   // anlık: saklanmaz
            Assert.Equal(new[] { "battery", "ping 2 (×2)" }, r.TakeHeld());
            Assert.Empty(r.TakeHeld());
        }

        [Fact]
        public void InGame_ImportantAlwaysShown_OthersDependOnMode()
        {
            var r = new NotificationRouter();
            var cfg = new AppConfig { NotifyInGame = NotifyInGame.ImportantOnly };
            Assert.True(r.Route(NotifyKind.TempAlarm, "t", cfg, true, T0));
            Assert.False(r.Route(NotifyKind.Battery, "b", cfg, true, T0));
            Assert.Empty(r.TakeHeld());

            cfg.NotifyInGame = NotifyInGame.All;
            Assert.True(r.Route(NotifyKind.Battery, "b", cfg, true, T0));
        }

        [Fact]
        public void TempAlarm_ShownForGameLimitEvenWhenGlobalAlarmIsOff()
            => Assert.True(new NotificationRouter().Route(NotifyKind.TempAlarm, "t", new AppConfig { TempAlarmEnabled = false }, true, T0));

        [Fact]
        public void PingSpikes_AreRateLimited()
        {
            var cfg = new AppConfig();
            var r = new NotificationRouter();
            Assert.True(r.Route(NotifyKind.PingSpike, "p", cfg, false, T0));
            Assert.False(r.Route(NotifyKind.PingSpike, "p", cfg, false, T0.AddMinutes(9)));
            Assert.True(r.Route(NotifyKind.PingSpike, "p", cfg, false, T0.AddMinutes(10)));
        }

        [Fact]
        public void BatteryAlert_OncePerLevelUntilCharged()
        {
            var a = new BatteryAlert();
            bool N(int? p, bool charging = false) => a.ShouldNotify(p, charging, 40, 20);
            Assert.False(N(80));
            Assert.True(N(40));
            Assert.False(N(41));
            Assert.False(N(40));     // eşikte gidip gelme
            Assert.False(N(null));   // uykuda
            Assert.True(N(20));
            Assert.False(N(30));
            Assert.False(N(19));
            Assert.False(N(19, charging: true));
            Assert.True(N(19));
        }
    }
}
