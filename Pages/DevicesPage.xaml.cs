using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Warden
{
    /// <summary>Ses sayfası: kapalı tutulacak ses cihazları.</summary>
    public partial class DevicesPage : PageBase
    {
        public DevicesPage() => InitializeComponent();

        internal override void LoadConfig()
            => txtDeviceDelay.Text = _context.Config.DeviceDisableDelaySeconds.ToString();

        internal void LoadAudioDevices()
        {
            var allDevices = AudioDeviceEnforcer.GetAllAudioDevices();
            var vmList = new List<AudioDeviceViewModel>();
            foreach (var (id, name, isRender) in allDevices)
            {
                string icon = isRender ? "🔊" : "🎤";
                bool isDisabled = _context.Config.DisabledDevices.Contains(id) ||
                                  AudioDeviceEnforcer.MatchesAnyName(name, _context.Config.DisabledDeviceNames);

                vmList.Add(new AudioDeviceViewModel
                {
                    Id           = id,
                    FriendlyName = $"{icon} {name}",
                    IsDisabled   = isDisabled,
                    WasDisabled  = isDisabled
                });
            }
            listAudioDevices.ItemsSource = vmList;
        }

        private async void BtnSaveDevices_Click(object sender, RoutedEventArgs e)
        {
            // Gecikme değerini de kaydet
            if (int.TryParse(txtDeviceDelay.Text, out int delayVal))
                _context.Config.DeviceDisableDelaySeconds = Math.Clamp(delayVal, 0, 300);

            if (listAudioDevices.ItemsSource is List<AudioDeviceViewModel> vmList)
            {
                // Yeni listeler oluşturulup tek seferde atanır: arka plandaki denetim zamanlayıcısı
                // eski listeyi gezerken Clear/Add yapılması "Collection was modified" hatasına yol açıyordu.
                var ids = new List<string>();
                var names = new List<string>();

                foreach (var vm in vmList)
                {
                    if (vm.IsDisabled)
                    {
                        ids.Add(vm.Id);
                        string cleanName = AudioDeviceEnforcer.CleanDeviceName(vm.FriendlyName);
                        if (!string.IsNullOrEmpty(cleanName) && !names.Contains(cleanName, StringComparer.OrdinalIgnoreCase))
                        {
                            names.Add(cleanName);
                        }
                    }
                }

                _context.Config.DisabledDevices = ids;
                _context.Config.DisabledDeviceNames = names;
                _context.SaveConfig();

                // Yalnızca durumu değişen cihazlara dokunulur. Eskiden işaretsiz TÜM cihazlar görünür yapılıyordu;
                // kullanıcının Windows'ta kendisinin devre dışı bıraktığı cihazlar da yeniden açılıyordu.
                // İşaretli olanlar her seferinde tekrar gizlenir (GG güncellemesiyle geri gelmiş olabilirler).
                var changes = vmList.Where(vm => vm.IsDisabled || vm.WasDisabled)
                                    .Select(vm => (vm.Id, vm.IsDisabled)).ToList();
                foreach (var vm in vmList) vm.WasDisabled = vm.IsDisabled;

                // COM çağrıları cihaz sayısına göre zaman alabilir → UI'yı dondurmamak için arka planda
                btnSaveDevices.IsEnabled = false;
                try
                {
                    await Task.Run(() =>
                    {
                        foreach (var (id, disabled) in changes)
                            AudioDeviceEnforcer.SetDeviceState(id, disabled);
                    });
                }
                finally
                {
                    btnSaveDevices.IsEnabled = true;
                }

                txtSavedDevice.Visibility = Visibility.Visible;
                await System.Threading.Tasks.Task.Delay(3000);
                txtSavedDevice.Visibility = Visibility.Collapsed;
            }
        }

        private void TxtDeviceDelay_LostFocus(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(txtDeviceDelay.Text, out int val))
            {
                val = Math.Clamp(val, 0, 300);
                txtDeviceDelay.Text = val.ToString();
                _context.Config.DeviceDisableDelaySeconds = val;
                _context.SaveConfig();
            }
            else
            {
                txtDeviceDelay.Text = _context.Config.DeviceDisableDelaySeconds.ToString();
            }
        }

        internal override void ApplyLanguage()
        {
            lblDeviceManagerHeader.Text = Loc.Get("DeviceManagerHeader");
            lblDeviceManagerDesc.Text   = Loc.Get("DeviceManagerDesc");
            lblDeviceDelay.Text         = Loc.Get("DeviceDelayTitle");
            btnSaveDevices.Content      = Loc.Get("BtnSaveAndApply");
            txtSavedDevice.Text         = Loc.Get("SavedSuccess");
        }
    }

    public class AudioDeviceViewModel
    {
        public string Id { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
        public bool IsDisabled { get; set; }
        public bool WasDisabled { get; set; }   // Sayfa açıldığındaki / son kayıttaki durum
    }
}
