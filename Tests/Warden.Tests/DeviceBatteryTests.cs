namespace Warden.Tests
{
    public class DeviceBatteryTests
    {
        private static byte[] Hex(string s) => Convert.FromHexString(s.Replace(" ", ""));

        [Fact]
        public void HyperXRequest_IsReadOnlyBatteryQuery()
        {
            var req = DeviceBattery.HyperXRequest(DeviceBattery.HyperXCmdBattery);
            Assert.Equal(64, req.Length);
            Assert.Equal(Hex("0C 02 03 01 00 06"), req[..6]);
            Assert.All(req[6..], b => Assert.Equal(0, b));
        }

        [Fact]
        public void HyperXReply_RealCapture_ParsesLevelAndCharging()
        {
            // Cloud III S (03F0:06BE) cihazdan alınan yanıtlar: %97, şarjda değil
            Assert.Equal(97, DeviceBattery.ParseHyperXReply(Hex("0C 02 03 01 00 06 61 10 1F 00"), DeviceBattery.HyperXCmdBattery));
            Assert.Equal(0, DeviceBattery.ParseHyperXReply(Hex("0C 02 03 01 00 48 00 00"), DeviceBattery.HyperXCmdCharging));
        }

        [Fact]
        public void HyperXReply_OtherCommandOrReport_IsIgnored()
        {
            Assert.Null(DeviceBattery.ParseHyperXReply(Hex("0C 02 03 01 00 48 01 00"), DeviceBattery.HyperXCmdBattery));
            Assert.Null(DeviceBattery.ParseHyperXReply(Hex("0D 02 03 01 00 06 61 00"), DeviceBattery.HyperXCmdBattery));
            Assert.Null(DeviceBattery.ParseHyperXReply(Hex("0C 02 03"), DeviceBattery.HyperXCmdBattery));
        }

        [Fact]
        public void HyperXReply_HeadsetOff_ReturnsFF()
        {
            // 0xFF = kulaklık kapalı; servis bunu "kapalı" olarak gösterir (> 100)
            Assert.Equal(0xFF, DeviceBattery.ParseHyperXReply(Hex("0C 02 03 01 00 06 FF 00"), DeviceBattery.HyperXCmdBattery));
        }

        [Fact]
        public void HyperXStall_ConnectedButNoBatteryReply()
        {
            // Takılı dongle'dan gerçek yanıt: "bağlı" (2) diyor, pil sorusu yanıtsız
            int? link = DeviceBattery.ParseHyperXReply(Hex("0C 02 03 01 00 02 02 00 00 00"), DeviceBattery.HyperXCmdLink);
            Assert.True(DeviceBattery.IsHyperXDongleStalled(null, link));
            Assert.False(DeviceBattery.IsHyperXDongleStalled(null, 1));      // kulaklık bağlı değil
            Assert.False(DeviceBattery.IsHyperXDongleStalled(null, null));   // dongle'dan hiç yanıt yok
            Assert.False(DeviceBattery.IsHyperXDongleStalled(0xFF, link));   // pil sorusu yanıtlandı: takılı değil
        }

        [Fact]
        public void AtkRequest_HasChecksum()
        {
            Assert.Equal(Hex("08 04 00 00 00 00 00 00 00 00 00 00 00 00 00 00 49"), DeviceBattery.AtkRequest(DeviceBattery.AtkCmdBattery));
            Assert.Equal(0x4A, DeviceBattery.AtkRequest(0x03)[16]);
        }

        [Fact]
        public void AtkReply_RealCaptures()
        {
            // Kabloyla şarj olurken: %95, şarjda
            Assert.Equal((95, true), DeviceBattery.ParseAtkBattery(Hex("08 04 00 00 00 02 5F 01 10 BD 00 00 00 00 00 00 1A")));
            // Dongle üzerinden, kablosuz: %100, şarjda değil
            Assert.Equal((100, false), DeviceBattery.ParseAtkBattery(Hex("08 04 00 00 00 02 64 00 11 6D 00 00 00 00 00 00 65")));
        }

        [Fact]
        public void AtkReply_OtherCommandOrInvalid_IsIgnored()
        {
            Assert.Null(DeviceBattery.ParseAtkBattery(Hex("08 03 00 00 00 01 00 35 2A 54 00 00 00 00 00 00 96")));
            Assert.Null(DeviceBattery.ParseAtkBattery(Hex("08 04 00 00 00 00 00 00 00 00 00 00 00 00 00 00 49")));
            Assert.Null(DeviceBattery.ParseAtkBattery(Hex("08 04 00 00 00 02 C8 00 00 00 00 00 00 00 00 00 00")));
        }

        [Theory]
        [InlineData(null, false, BatteryLevel.Unknown)]
        [InlineData(10, true, BatteryLevel.Charging)]
        [InlineData(20, false, BatteryLevel.Critical)]
        [InlineData(21, false, BatteryLevel.Low)]
        [InlineData(40, false, BatteryLevel.Low)]
        [InlineData(41, false, BatteryLevel.Normal)]
        [InlineData(100, false, BatteryLevel.Normal)]
        public void Classify_Thresholds(int? percent, bool charging, BatteryLevel expected)
        {
            Assert.Equal(expected, DeviceBattery.Classify(percent, charging));
        }

        [Fact]
        public void Classify_CustomThresholds()
        {
            Assert.Equal(BatteryLevel.Low, DeviceBattery.Classify(50, false, lowPercent: 50, criticalPercent: 10));
            Assert.Equal(BatteryLevel.Normal, DeviceBattery.Classify(15, false, lowPercent: 10, criticalPercent: 5));
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 1)]     // boş olmayan pil en az bir satır
        [InlineData(50, 6)]
        [InlineData(97, 11)]   // tam dolu olmayan pil dolu görünmez
        [InlineData(100, 12)]
        public void FilledRows_Rounds(int percent, int expected)
        {
            Assert.Equal(expected, DeviceBattery.FilledRows(percent, 12));
        }

        [Fact]
        public void Normalize_FixesBatterySettings()
        {
            var cfg = new AppConfig { BatteryLowPercent = 30, BatteryCriticalPercent = 50, BatteryColorLow = "red" };
            cfg.Normalize();
            Assert.Equal(30, cfg.BatteryCriticalPercent);
            Assert.Equal(AppConfig.DefaultBatteryColorLow, cfg.BatteryColorLow);
        }
    }
}
