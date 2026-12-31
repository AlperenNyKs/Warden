using System;
using System.Collections.Generic;
using System.Linq;

namespace Warden
{
    /// <summary>Kullanıcının tek tek ayarlayabildiği bildirim türleri. Adlar config'e yazılır, değiştirilmemeli.</summary>
    public enum NotifyKind
    {
        PresetSwitched, SessionSummary, Benchmark,
        TempAlarm, GpuProfile, Battery,
        SonarConnection, PingSpike,
        GameScan, LowDiskSpace, Update
    }

    /// <summary>Silent: sessiz. Normal: sesli. Important: sesli, daha uzun kalır ve oyundayken de gösterilir.</summary>
    public enum NotifyLevel { Silent, Normal, Important }

    /// <summary>Oyundayken önemli olmayan bildirimler: Hold = oyun bitince topluca, ImportantOnly = hiç, All = hemen.</summary>
    public enum NotifyInGame { Hold, ImportantOnly, All }

    public enum NotifyStyle { Card, Windows }
    public enum NotifyCorner { BottomRight, TopRight, TopLeft, BottomLeft }

    public sealed class NotifySetting
    {
        public bool Enabled { get; set; } = true;
        public NotifyLevel Level { get; set; } = NotifyLevel.Normal;
    }

    public partial class AppConfig
    {
        public NotifyInGame NotifyInGame { get; set; } = NotifyInGame.Hold;
        public NotifyStyle NotifyStyle { get; set; } = NotifyStyle.Card;
        public NotifyCorner NotifyCorner { get; set; } = NotifyCorner.BottomRight;

        /// <summary>Yalnızca kullanıcının değiştirdiği türler (anahtar: <see cref="NotifyKind"/> adı).</summary>
        public Dictionary<string, NotifySetting> Notifications { get; set; } = new();

        public static NotifyLevel DefaultLevel(NotifyKind kind) => kind switch
        {
            // Benchmark, oyundayken basılan kısayolun tek geri bildirimidir
            NotifyKind.TempAlarm or NotifyKind.Benchmark => NotifyLevel.Important,
            NotifyKind.PresetSwitched or NotifyKind.GpuProfile or NotifyKind.SonarConnection
                or NotifyKind.GameScan or NotifyKind.Update => NotifyLevel.Silent,
            _ => NotifyLevel.Normal
        };

        public NotifyLevel LevelOf(NotifyKind kind)
            => Notifications.TryGetValue(kind.ToString(), out var s) ? s.Level : DefaultLevel(kind);

        /// <summary>Oturum özeti ve sıcaklık alarmının açık/kapalı durumu eskiden beri kendi alanındadır.</summary>
        public bool IsNotifyOn(NotifyKind kind) => kind switch
        {
            NotifyKind.SessionSummary => SessionSummaryEnabled,
            NotifyKind.TempAlarm      => TempAlarmEnabled,
            _ => !Notifications.TryGetValue(kind.ToString(), out var s) || s.Enabled
        };

        public void SetNotification(NotifyKind kind, bool enabled, NotifyLevel level)
        {
            if (kind == NotifyKind.SessionSummary) SessionSummaryEnabled = enabled;
            if (kind == NotifyKind.TempAlarm) TempAlarmEnabled = enabled;
            Notifications[kind.ToString()] = new NotifySetting { Enabled = enabled, Level = level };
        }

        private void NormalizeNotifications()
        {
            if (!Enum.IsDefined(NotifyInGame)) NotifyInGame = NotifyInGame.Hold;
            if (!Enum.IsDefined(NotifyStyle)) NotifyStyle = NotifyStyle.Card;
            if (!Enum.IsDefined(NotifyCorner)) NotifyCorner = NotifyCorner.BottomRight;
            Notifications = (Notifications ?? new())
                .Where(kv => kv.Value != null && Enum.TryParse<NotifyKind>(kv.Key, out _) && Enum.IsDefined(kv.Value.Level))
                .ToDictionary(kv => kv.Key, kv => kv.Value);
        }
    }

    /// <summary>
    /// Bir bildirimin şimdi mi gösterileceğine, oyun sonuna mı bırakılacağına, yoksa hiç gösterilmeyeceğine karar verir.
    /// Saf mantık: zaman ve oyun durumu dışarıdan verilir. Farklı thread'lerden çağrılabilir.
    /// </summary>
    public sealed class NotificationRouter
    {
        public static readonly TimeSpan PingCooldown = TimeSpan.FromMinutes(10);

        private readonly object _lock = new();
        private readonly Dictionary<NotifyKind, (string Text, int Count)> _held = new();
        private DateTime _lastPingUtc = DateTime.MinValue;

        /// <summary>true = şimdi göster.</summary>
        public bool Route(NotifyKind kind, string text, AppConfig cfg, bool inGame, DateTime nowUtc)
        {
            // Sıcaklık alarmında açık/kapalı kararı sınırlarla verilir: oyuna özel sınır genel alarm kapalıyken de uyarır
            if (kind != NotifyKind.TempAlarm && !cfg.IsNotifyOn(kind)) return false;

            lock (_lock)
            {
                if (inGame && cfg.NotifyInGame != NotifyInGame.All && cfg.LevelOf(kind) != NotifyLevel.Important)
                {
                    if (cfg.NotifyInGame == NotifyInGame.Hold && !IsMomentary(kind))
                        _held[kind] = (text, _held.TryGetValue(kind, out var h) ? h.Count + 1 : 1);
                    return false;
                }
                if (kind == NotifyKind.PingSpike)
                {
                    if (nowUtc - _lastPingUtc < PingCooldown) return false;
                    _lastPingUtc = nowUtc;
                }
                return true;
            }
        }

        /// <summary>Oyun bitince: bekletilenler, tür başına son metin (birden çoksa kaç kez olduğuyla).</summary>
        public List<string> TakeHeld()
        {
            lock (_lock)
            {
                var lines = _held.OrderBy(kv => kv.Key)
                                 .Select(kv => kv.Value.Count > 1 ? $"{kv.Value.Text} (×{kv.Value.Count})" : kv.Value.Text)
                                 .ToList();
                _held.Clear();
                return lines;
            }
        }

        /// <summary>Yalnızca o an anlamlı olanlar; oyun bittikten sonra göstermenin faydası yok.</summary>
        private static bool IsMomentary(NotifyKind kind)
            => kind is NotifyKind.PresetSwitched or NotifyKind.GpuProfile or NotifyKind.SonarConnection;
    }

    /// <summary>Bir cihazın pili düşük / kritik seviyeye her inişinde bir kez haber verir.</summary>
    public sealed class BatteryAlert
    {
        public const int ResetMargin = 5;   // eşikte %40-41 arası gidip gelme tekrar tekrar uyarmasın
        private BatteryLevel _notified = BatteryLevel.Normal;

        public bool ShouldNotify(int? percent, bool charging, int low, int critical)
        {
            var level = DeviceBattery.Classify(percent, charging, low, critical);
            if (level == BatteryLevel.Charging || percent >= low + ResetMargin) _notified = BatteryLevel.Normal;
            if (level is not (BatteryLevel.Low or BatteryLevel.Critical) || level <= _notified) return false;
            _notified = level;
            return true;
        }
    }
}
