using System;

namespace Warden
{
    public enum BatteryDeviceKind { Headset, Mouse }

    /// <summary>
    /// Bir cihazdan okunan pil durumu. Percent null = cihaz kapalı/uykuda (dongle takılı ama yanıt yok).
    /// DongleStalled = kulaklık bağlı ama dongle yanıtlarını iletmiyor; yalnızca dongle'ı çıkarıp takmak düzeltir.
    /// </summary>
    public sealed record BatteryReading(BatteryDeviceKind Kind, string Name, int? Percent, bool Charging, bool DongleStalled = false);

    /// <summary>
    /// Kablosuz cihazların pil protokolleri (üretici yazılımı gerekmez; dongle'a doğrudan HID raporu gönderilir).
    /// Saf fonksiyonlar: HID erişimi Services/DeviceBatteryService içinde.
    /// </summary>
    public enum BatteryLevel { Unknown, Charging, Normal, Low, Critical }

    public static class DeviceBattery
    {
        public const int LowPercent = 40;
        public const int CriticalPercent = 20;

        /// <summary>Tepsi ikonunun rengini belirleyen durum. Şarj, düşük seviyeden önce gelir.</summary>
        public static BatteryLevel Classify(int? percent, bool charging,
            int lowPercent = LowPercent, int criticalPercent = CriticalPercent)
        {
            if (percent == null) return BatteryLevel.Unknown;
            if (charging) return BatteryLevel.Charging;
            if (percent <= criticalPercent) return BatteryLevel.Critical;
            if (percent <= lowPercent) return BatteryLevel.Low;
            return BatteryLevel.Normal;
        }

        /// <summary>
        /// Simgenin alttan kaç satırının dolu çizileceği. Boş olmayan pil en az bir satır,
        /// tam dolu olmayan pil en fazla (rows - 1) satır gösterir: %3 boş, %97 dolu görünmesin.
        /// </summary>
        public static int FilledRows(int percent, int rows)
        {
            if (percent <= 0) return 0;
            if (percent >= 100) return rows;
            return Math.Clamp((int)Math.Round(rows * percent / 100.0), 1, rows - 1);
        }

        // ── HyperX Cloud III S Wireless (dongle 03F0:06BE / 03F0:02CC) ─────────────
        // İstek: 64 baytlık output raporu "0C 02 03 01 00 <komut>" (byte 3 = 01 → yalnızca okuma),
        // kullanım sayfası 0x01C0 / kullanım 0x0001 olan koleksiyona.
        // Yanıt: input raporu 0x0C, byte 5 = komut, byte 6 = değer (0xFF = kulaklık kapalı).
        // Kaynak: HeyOkay/HaloBattery docs/protocols.md, GuacamoleGH/HyperX-Battery-Tray (MIT); cihazda doğrulandı.
        public const ushort HyperXVendorId = 0x03F0;
        public static readonly ushort[] HyperXCloud3SProductIds = { 0x06BE, 0x02CC };
        public const ushort HyperXUsagePage = 0x01C0;
        public const ushort HyperXUsage = 0x0001;
        public const int HyperXReportLength = 64;
        public const byte HyperXReportId = 0x0C;
        public const byte HyperXCmdBattery = 0x06;
        public const byte HyperXCmdCharging = 0x48;
        public const byte HyperXCmdLink = 0x02;   // dongle kendisi yanıtlar: 2 = kulaklık bağlı

        /// <summary>
        /// Dongle, elektrik aldıktan sonraki ilk USB tanınmasında tanımlayıcı isteğinin boyutuna bakar; Windows'tan farklı
        /// soran biri (PC açılışında BIOS/UEFI) ilk olursa kulaklığın yanıtlarını iletmediği bir moda girer. Ses çalışır ama
        /// pil okunamaz. Mod elektriği kesilene kadar sürer: USB portunu yazılımla sıfırlamak (cycle port) düzeltmez, denendi.
        /// Belirtisi: bağlantı sorusuna "bağlı" der, pil sorusuna hiç yanıt vermez.
        /// Kaynak: LennardKittner/HyperHeadset #36; cihazda doğrulandı.
        /// </summary>
        public static bool IsHyperXDongleStalled(int? batteryReply, int? linkReply) => batteryReply == null && linkReply == 2;

        public static byte[] HyperXRequest(byte command)
        {
            var buf = new byte[HyperXReportLength];
            buf[0] = HyperXReportId; buf[1] = 0x02; buf[2] = 0x03; buf[3] = 0x01; buf[4] = 0x00; buf[5] = command;
            return buf;
        }

        /// <summary>Bu komutun yanıtıysa değeri (0xFF dahil) döndürür, başka bir raporsa null.</summary>
        public static int? ParseHyperXReply(ReadOnlySpan<byte> report, byte command)
        {
            if (report.Length < 7 || report[0] != HyperXReportId || report[5] != command) return null;
            return report[6];
        }

        // ── ATK fareler (VID 0x373B; ör. ATK Ghost: dongle 11D8, kablolu 120D) ───────
        // Kullanım sayfası 0xFF02 / kullanım 0x0002, rapor ID 0x08 + 16 bayt komut:
        //   [1] komut  [2] durum  [3..4] EEPROM adresi  [5] veri uzunluğu  [6..15] veri  [16] checksum
        // checksum = 0x55 - (rapor ID + diğer tüm baytlar)  (mod 256)
        // Pil (komut 0x04) yanıtı: veri[0] = yüzde, veri[1] = 1 şarjda.
        // Fare uykudaysa dongle pil komutuna hiç yanıt vermez.
        // Kaynak: cyberphantom52/libatk-rs; cihazda doğrulandı.
        public const ushort AtkVendorId = 0x373B;
        public const ushort AtkUsagePage = 0xFF02;
        public const ushort AtkUsage = 0x0002;
        public const int AtkReportLength = 17;
        public const byte AtkReportId = 0x08;
        public const byte AtkCmdBattery = 0x04;

        public static byte[] AtkRequest(byte command)
        {
            var buf = new byte[AtkReportLength];
            buf[0] = AtkReportId;
            buf[1] = command;
            buf[16] = AtkChecksum(buf);
            return buf;
        }

        public static byte AtkChecksum(ReadOnlySpan<byte> frame)
        {
            int sum = 0;
            for (int i = 0; i < AtkReportLength - 1 && i < frame.Length; i++) sum += frame[i];
            return unchecked((byte)(0x55 - sum));
        }

        /// <summary>Pil yanıtıysa (yüzde, şarj) döndürür; başka rapor ya da geçersiz değer ise null.</summary>
        public static (int Percent, bool Charging)? ParseAtkBattery(ReadOnlySpan<byte> report)
        {
            if (report.Length < 8 || report[0] != AtkReportId || report[1] != AtkCmdBattery) return null;
            int len = report[5];
            if (len < 1 || report[6] > 100) return null;
            return (report[6], len >= 2 && report[7] == 1);
        }
    }
}
