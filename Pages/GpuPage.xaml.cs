using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;

namespace Warden
{
    /// <summary>GPU sayfası: canlı değerler, saat sınırı ve Afterburner profili.</summary>
    public partial class GpuPage : PageBase
    {
        public GpuPage() => InitializeComponent();

        internal override void LoadConfig()
        {
                txtTargetMhz.Text = _context.Config.TargetMhz.ToString(System.Globalization.CultureInfo.CurrentCulture);
                foreach (ComboBoxItem item in cbTargetProfile.Items)
                {
                    if (item.Tag?.ToString() == _context.Config.TargetProfile.ToString())
                    { cbTargetProfile.SelectedItem = item; break; }
                }
                foreach (ComboBoxItem item in cbCooldown.Items)
                {
                    if (item.Tag?.ToString() == _context.Config.CooldownSeconds.ToString())
                    { cbCooldown.SelectedItem = item; break; }
                }
        }

        private void GpuSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (_context == null || !_host.IsLoaded || _host.IsPopulatingControls) return;

            if (double.TryParse(txtTargetMhz.Text, out double mhz) && mhz >= 0 && !double.IsInfinity(mhz))
                _context.Config.TargetMhz = mhz;
            else
                txtTargetMhz.Text = _context.Config.TargetMhz.ToString(System.Globalization.CultureInfo.CurrentCulture);

            if (cbTargetProfile.SelectedItem is ComboBoxItem profileItem && int.TryParse(profileItem.Tag?.ToString(), out int profile))
                _context.Config.TargetProfile = profile;

            if (cbCooldown.SelectedItem is ComboBoxItem cooldownItem && int.TryParse(cooldownItem.Tag?.ToString(), out int cd))
                _context.Config.CooldownSeconds = cd;

            _context.SaveConfig();
        }

        /// <summary>Sayfayı birincil GPU ile günceller (NVIDIA, AMD veya Intel).</summary>
        internal void UpdateGpuData(TelemetrySnapshot snapshot)
        {
            var data = snapshot.PrimaryGpu;
            if (data == null)
            {
                txtGpuName.Text = snapshot.HardwareReady ? Loc.Get("GpuNotFound") : Loc.Get("GpuDetecting");
                txtGpuClock.Text = txtGpuTemp.Text = txtGpuUsage.Text = "–";
                txtGpuClock.Foreground = (Brush)FindResource("TxtPrimary");
                return;
            }

            txtGpuName.Text = data.Name;
            txtGpuClock.Text = Math.Round(data.CoreClockMhz).ToString();
            txtGpuTemp.Text = data.TemperatureCelsius.ToString();
            txtGpuUsage.Text = data.UsagePercentage.ToString();

            if (_context.Config.TargetMhz > 0 && data.CoreClockMhz > _context.Config.TargetMhz)
                txtGpuClock.Foreground = (Brush)FindResource("Red");
            else
                txtGpuClock.Foreground = (Brush)FindResource("TxtPrimary");
        }

        internal override void ApplyLanguage()
        {
            lblGpuMonitorHeader.Text  = Loc.Get("GpuMonitorHeader");
            lblGpuMonitorDesc.Text    = Loc.Get("GpuMonitorDesc");
            lblGpuCoreClock.Text      = Loc.Get("GpuCoreClock");
            lblGpuTemperature.Text    = Loc.Get("GpuTemperature");
            lblGpuUsage.Text          = Loc.Get("GpuUsage");
            lblGpuSettingsHeader.Text = Loc.Get("GpuSettingsHeader");
            lblGpuLimitTitle.Text     = Loc.Get("GpuLimitTitle");
            lblGpuLimitDesc.Text      = Loc.Get("GpuLimitDesc");
            lblGpuProfileTitle.Text   = Loc.Get("GpuProfileTitle");
            lblGpuProfileDesc.Text    = Loc.Get("GpuProfileDesc");
            lblGpuCooldownTitle.Text  = Loc.Get("GpuCooldownTitle");
            lblGpuCooldownDesc.Text   = Loc.Get("GpuCooldownDesc");

            foreach (ComboBoxItem item in cbTargetProfile.Items)
                item.Content = Loc.Format("ProfileN", item.Tag);
            foreach (ComboBoxItem item in cbCooldown.Items)
                item.Content = Loc.Format("SecondsN", item.Tag);
        }
    }
}
