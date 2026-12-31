using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Warden
{
    /// <summary>
    /// Bir oyuna özel ayarlar. Boş (null) alan "genel ayarı kullan" demektir.
    /// Oyunun Sonar profili burada değil, <see cref="AppConfig.Rules"/> içindedir.
    /// </summary>
    public sealed class GameProfile
    {
        /// <summary>Oyun açılınca uygulanacak Afterburner profili (1–5); oyun kapanınca genel profile dönülür.</summary>
        public int? GpuProfile { get; set; }
        public int? CpuTempLimit { get; set; }
        public int? GpuTempLimit { get; set; }

        [JsonIgnore]
        public bool IsEmpty => GpuProfile == null && CpuTempLimit == null && GpuTempLimit == null;

        /// <summary>Geçersiz Afterburner numarasını siler, sıcaklık sınırlarını izinli aralığa çeker.</summary>
        public void Normalize()
        {
            if (GpuProfile is < 1 or > 5) GpuProfile = null;
            if (CpuTempLimit is int c) CpuTempLimit = Math.Clamp(c, AppConfig.MinTempLimit, AppConfig.MaxTempLimit);
            if (GpuTempLimit is int g) GpuTempLimit = Math.Clamp(g, AppConfig.MinTempLimit, AppConfig.MaxTempLimit);
        }
    }

    /// <summary>
    /// Oyuna özel GPU profilinin uygulanıp uygulanmadığını izler. Saf mantık: Afterburner'ı çağıran taraf çalıştırır.
    /// </summary>
    public sealed class GameGpuProfileState
    {
        /// <summary>Şu an uygulanmış oyuna özel profil; yoksa null.</summary>
        public int? Active { get; private set; }

        /// <summary>Uygulanması gereken Afterburner profili; değişiklik gerekmiyorsa null.</summary>
        public int? Next(int? wanted, int defaultProfile) => wanted == Active ? null : wanted ?? defaultProfile;

        /// <summary><see cref="Next"/> sonucu başarıyla uygulandı.</summary>
        public void Applied(int? wanted) => Active = wanted;
    }

    public partial class AppConfig
    {
        /// <summary>Oyuna özel GPU profili ve sıcaklık sınırları (anahtar: exe adı).</summary>
        public Dictionary<string, GameProfile> GameProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public GameProfile? ProfileOf(string? game)
            => game != null && GameProfiles.TryGetValue(game, out var p) ? p : null;

        /// <summary>Profili kaydeder; hiçbir alanı dolu değilse kaydı siler.</summary>
        public void SetProfile(string game, GameProfile profile)
        {
            profile.Normalize();
            if (profile.IsEmpty) GameProfiles.Remove(game);
            else GameProfiles[game] = profile;
        }

        /// <summary>
        /// Geçerli alarm sınırları; null = o kaynak için alarm yok. Oyuna özel sınır, genel alarm kapalıyken de geçerlidir.
        /// </summary>
        public (int? Cpu, int? Gpu) TempLimitsFor(string? game)
        {
            var p = ProfileOf(game);
            return (p?.CpuTempLimit ?? (TempAlarmEnabled ? CpuTempLimit : null),
                    p?.GpuTempLimit ?? (TempAlarmEnabled ? GpuTempLimit : null));
        }

        /// <summary>
        /// İzleyicinin takip edeceği oyunlar: kurallar + yalnızca özel profili olanlar.
        /// Sonar profili seçilmemiş oyunda varsayılan Sonar profili geçerlidir.
        /// </summary>
        public Dictionary<string, string> WatchedGames()
        {
            var games = new Dictionary<string, string>(Rules, StringComparer.OrdinalIgnoreCase);
            foreach (var game in GameProfiles.Keys) games.TryAdd(game, "");
            foreach (var game in games.Keys.ToList())
                if (string.IsNullOrEmpty(games[game])) games[game] = DefaultPresetId;
            return games;
        }

        private void NormalizeGameProfiles()
        {
            var clean = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);
            foreach (var (game, profile) in GameProfiles ?? new())
            {
                if (string.IsNullOrWhiteSpace(game) || profile == null) continue;
                profile.Normalize();
                if (!profile.IsEmpty) clean[game.Trim()] = profile;
            }
            GameProfiles = clean;
        }
    }
}
