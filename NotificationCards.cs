using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;

namespace Warden
{
    /// <summary>
    /// Warden'ın kendi bildirim kartları: seçilen köşede üst üste dizilir, odağı almaz, tıklanınca eylemi çalıştırır.
    /// UI thread'inden kullanılır. Özel (exclusive) tam ekran oyunların üstünde görünmez.
    /// </summary>
    public sealed class NotificationCards
    {
        private const int MaxCards = 3;
        private const double CardWidth = 340, Gap = 10, ScreenMargin = 16;

        private readonly List<Window> _cards = new();   // en yeni sonda

        public void Show(string text, NotifyLevel level, NotifyCorner corner, Action? onClick)
        {
            while (_cards.Count >= MaxCards) _cards[0].Close();

            int split = text.IndexOf('\n');
            var panel = new StackPanel();
            panel.Children.Add(Line(split < 0 ? text : text[..split], "TxtPrimary", 14, FontWeights.SemiBold));
            if (split >= 0) panel.Children.Add(Line(text[(split + 1)..], "TxtSecond", 12, FontWeights.Normal));

            var card = new Window
            {
                Width = CardWidth, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
                ShowInTaskbar = false, ShowActivated = false, Topmost = true, Title = "Warden",
                WindowStartupLocation = WindowStartupLocation.Manual, Cursor = System.Windows.Input.Cursors.Hand,
                Content = new Border
                {
                    Background = Res("BgCard"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 13, 16, 14),
                    BorderBrush = Res(level == NotifyLevel.Important ? "Accent" : "BorderLight"), BorderThickness = new Thickness(1),
                    Child = panel
                }
            };
            card.SourceInitialized += (s, e) => MakeUnfocusable(card);
            card.SizeChanged += (s, e) => Arrange(corner);
            card.Closed += (s, e) => { _cards.Remove(card); Arrange(corner); };
            card.MouseLeftButtonUp += (s, e) => { card.Close(); onClick?.Invoke(); };
            card.MouseRightButtonUp += (s, e) => card.Close();

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(level == NotifyLevel.Important ? 12 : 6) };
            timer.Tick += (s, e) => { timer.Stop(); card.Close(); };
            card.MouseEnter += (s, e) => timer.Stop();   // okunurken kaybolmasın
            card.MouseLeave += (s, e) => timer.Start();
            card.Closed += (s, e) => timer.Stop();

            _cards.Add(card);
            card.Show();
            if (SystemParameters.ClientAreaAnimation)
                card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            timer.Start();

            if (level == NotifyLevel.Normal) System.Media.SystemSounds.Asterisk.Play();
            else if (level == NotifyLevel.Important) System.Media.SystemSounds.Exclamation.Play();
        }

        /// <summary>En yeni kart köşeye en yakın durur, eskiler ekranın içine doğru kayar.</summary>
        private void Arrange(NotifyCorner corner)
        {
            var area = SystemParameters.WorkArea;
            bool top = corner is NotifyCorner.TopLeft or NotifyCorner.TopRight;
            bool left = corner is NotifyCorner.TopLeft or NotifyCorner.BottomLeft;
            double offset = ScreenMargin;
            for (int i = _cards.Count - 1; i >= 0; i--)
            {
                var c = _cards[i];
                c.Left = left ? area.Left + ScreenMargin : area.Right - CardWidth - ScreenMargin;
                c.Top = top ? area.Top + offset : area.Bottom - offset - c.ActualHeight;
                offset += c.ActualHeight + Gap;
            }
        }

        private static Brush Res(string key) => (Brush)System.Windows.Application.Current.FindResource(key);

        private static TextBlock Line(string text, string brush, double size, FontWeight weight) => new()
        {
            Text = text, Foreground = Res(brush), FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), Margin = new Thickness(0, 0, 0, 2)
        };

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        /// <summary>Kart tıklanınca bile oyunun odağını almaz ve Alt+Tab'da görünmez.</summary>
        private static void MakeUnfocusable(Window w)
        {
            const int ExStyle = -20, NoActivate = 0x08000000, ToolWindow = 0x00000080;
            var hwnd = new WindowInteropHelper(w).Handle;
            SetWindowLong(hwnd, ExStyle, GetWindowLong(hwnd, ExStyle) | NoActivate | ToolWindow);
        }
    }
}
