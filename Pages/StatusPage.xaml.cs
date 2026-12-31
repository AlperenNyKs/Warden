using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;

namespace Warden
{
    /// <summary>Sistem durumu sayfası: yetki, bağımlılıklar ve güncelleme kontrolü.</summary>
    public partial class StatusPage : PageBase
    {
        public StatusPage() => InitializeComponent();

        internal override void OnShown() => _ = RunStatusChecksAsync();

        private enum CheckState { Ok, Warning, Error, Pending }

        private sealed record StatusCheck(CheckState State, string Title, string Detail, string? LinkText = null, string? Url = null);

        private int _statusRunId;

        private async Task RunStatusChecksAsync()
        {
            int runId = ++_statusRunId;
            btnRecheckStatus.IsEnabled = false;
            spStatusChecks.Children.Clear();
            spStatusChecks.Children.Add(BuildStatusRow(new StatusCheck(CheckState.Pending, Loc.Get("StatusChecking"), "")));

            try
            {
                var checks = new List<StatusCheck>();

                // Yönetici yetkisi + kurulum konumu (ACL taraması dosya sayısına göre birkaç yüz ms sürebilir)
                bool isAdmin = false, insecure = true;
                string insecureReason = "";
                await Task.Run(() =>
                {
                    using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                    isAdmin = new System.Security.Principal.WindowsPrincipal(id)
                        .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
                    insecure = InstallLocationGuard.IsWritableByNonAdmins(Environment.ProcessPath ?? "", out insecureReason);
                });

                checks.Add(isAdmin
                    ? new StatusCheck(CheckState.Ok, Loc.Get("StatusAdmin"), Loc.Get("StatusAdminOk"))
                    : new StatusCheck(CheckState.Error, Loc.Get("StatusAdmin"), Loc.Get("StatusAdminMissing")));

                checks.Add(insecure
                    ? new StatusCheck(CheckState.Warning, Loc.Get("StatusInstall"), Loc.Format("StatusInstallInsecure", insecureReason))
                    : new StatusCheck(CheckState.Ok, Loc.Get("StatusInstall"), Loc.Format("StatusInstallOk",
                        System.IO.Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "")));

                // Kapalı modüllerin bağımlılıkları "eksik" diye uyarılmaz (ve GG'ye bağlanılmaz)
                var cfg = _context.Config;
                string moduleOff = Loc.Get("StatusModuleOff");

                // SteelSeries GG + Sonar
                bool ggInstalled = false;
                if (cfg.ModuleSonar)
                {
                    try { _host.Client.GetCorePropsPath(); ggInstalled = true; } catch { ggInstalled = false; }
                }

                if (!cfg.ModuleSonar)
                {
                    checks.Add(new StatusCheck(CheckState.Ok, "SteelSeries GG", moduleOff));
                }
                else if (!ggInstalled)
                {
                    checks.Add(new StatusCheck(CheckState.Warning, "SteelSeries GG", Loc.Get("StatusGgMissing"),
                                               Loc.Get("StatusDownload"), "https://steelseries.com/gg"));
                }
                else
                {
                    checks.Add(new StatusCheck(CheckState.Ok, "SteelSeries GG", Loc.Get("StatusGgOk")));
                    try
                    {
                        var addressTask = _host.Client.GetSonarAddressAsync();
                        if (await Task.WhenAny(addressTask, Task.Delay(8000)) != addressTask)
                            throw new TimeoutException();
                        string address = await addressTask;
                        checks.Add(new StatusCheck(CheckState.Ok, "Sonar", Loc.Format("StatusSonarOk", address)));
                    }
                    catch
                    {
                        checks.Add(new StatusCheck(CheckState.Warning, "Sonar", Loc.Get("StatusSonarMissing")));
                    }
                }

                // MSI Afterburner
                string? afterburner = cfg.GpuProfileActive ? await Task.Run(() => _context.AfterburnerPath) : null;
                checks.Add(!cfg.GpuProfileActive
                    ? new StatusCheck(CheckState.Ok, "MSI Afterburner", moduleOff)
                    : afterburner != null
                    ? new StatusCheck(CheckState.Ok, "MSI Afterburner", afterburner)
                    : new StatusCheck(CheckState.Warning, "MSI Afterburner", Loc.Get("StatusAfterburnerMissing"),
                                      Loc.Get("StatusDownload"), "https://www.msi.com/Landing/afterburner/graphics-cards"));

                if (!cfg.ModuleHardware)
                {
                    // Sensörler çalışmıyor: PawnIO / GPU kontrolü (ve 10 sn bekleme) gereksiz
                    checks.Add(new StatusCheck(CheckState.Ok, Loc.Get("StatusGpu"), moduleOff));
                }
                else
                {
                    // PawnIO
                    checks.Add(HardwareMonitorService.IsPawnIoInstalled
                        ? new StatusCheck(CheckState.Ok, "PawnIO", Loc.Get("StatusPawnIoOk"))
                        : new StatusCheck(CheckState.Warning, "PawnIO", Loc.Get("StatusPawnIoMissing"),
                                          Loc.Get("StatusDownload"), "https://pawnio.eu/"));

                    // GPU (telemetri bu sayfa açıkken çalışır; ilk tarama birkaç saniye sürebilir)
                    for (int i = 0; i < 40 && _context.LastSnapshot?.HardwareReady != true; i++)
                        await Task.Delay(250);
                    var gpu = _context.LastSnapshot?.PrimaryGpu;
                    checks.Add(gpu != null
                        ? new StatusCheck(CheckState.Ok, Loc.Get("StatusGpu"), $"{gpu.Vendor} · {gpu.Name}")
                        : new StatusCheck(CheckState.Warning, Loc.Get("StatusGpu"), Loc.Get("StatusGpuMissing")));
                }

                // Güncelleme
                var update = _context.LastUpdateResult;
                string installed = Loc.Format("UpdateCurrentVersion", UpdateService.CurrentVersion.ToString(3));
                if (update is { Status: UpdateCheckStatus.UpdateAvailable, Update: { } pending })
                    checks.Add(new StatusCheck(CheckState.Warning, Loc.Get("StatusUpdate"), Loc.Format("UpdateAvailable", pending.Tag)));
                else if (update is { Status: UpdateCheckStatus.UpToDate })
                    checks.Add(new StatusCheck(CheckState.Ok, Loc.Get("StatusUpdate"), installed));
                else
                    checks.Add(new StatusCheck(CheckState.Pending, Loc.Get("StatusUpdate"), installed));

                if (runId != _statusRunId) return;   // bu arada yeniden başlatıldı
                spStatusChecks.Children.Clear();
                foreach (var c in checks) spStatusChecks.Children.Add(BuildStatusRow(c));
            }
            finally
            {
                if (runId == _statusRunId) btnRecheckStatus.IsEnabled = true;
            }
        }

        private void BtnRecheckStatus_Click(object sender, RoutedEventArgs e) => _ = RunStatusChecksAsync();

        private UIElement BuildStatusRow(StatusCheck check)
        {
            (string icon, string color) = check.State switch
            {
                CheckState.Ok => ("✔", "#7EE787"),
                CheckState.Warning => ("!", "#FACC15"),
                CheckState.Error => ("✖", "#FF3B5C"),
                _ => ("…", "#A3A3B2")
            };

            var row = new Border
            {
                Background = (Brush)FindResource("BgInput"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconText = new TextBlock
            {
                Text = icon,
                Foreground = BrushFrom(color),
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            grid.Children.Add(iconText);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock
            {
                Text = check.Title,
                Foreground = (Brush)FindResource("TxtPrimary"),
                FontWeight = FontWeights.SemiBold
            });
            if (!string.IsNullOrEmpty(check.Detail))
            {
                texts.Children.Add(new TextBlock
                {
                    Text = check.Detail,
                    Foreground = (Brush)FindResource("TxtSecond"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 12, 0)
                });
            }
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            if (check.Url != null)
            {
                var btn = new Button
                {
                    Content = check.LinkText,
                    Style = (Style)FindResource("FlatButton"),
                    Padding = new Thickness(12, 6, 12, 6),
                    VerticalAlignment = VerticalAlignment.Center,
                    Tag = check.Url
                };
                btn.Click += (s, e) => { if (s is Button b && b.Tag is string url) OpenUrl(url); };
                Grid.SetColumn(btn, 2);
                grid.Children.Add(btn);
            }

            row.Child = grid;
            return row;
        }

        /// <summary>Bağlantıyı yükseltilmemiş kabuk üzerinden açar (tarayıcı yönetici yetkisi almasın).</summary>
        private static void OpenUrl(string url)
        {
            try
            {
                using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{url}\"",
                    UseShellExecute = false
                });
            }
            catch { }
        }

        internal override void ApplyLanguage()
        {
            lblStatusHeader.Text  = Loc.Get("StatusHeader");
            lblStatusDesc.Text    = Loc.Get("StatusDesc");
            lblRecheckStatus.Text = Loc.Get("StatusRecheck");
        }
    }
}
