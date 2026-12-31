using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace Warden
{
    /// <summary>
    /// Sayfaların ana pencereden (MainWindow) kullandığı her şey. Birden çok sayfanın kullandığı durum
    /// (Sonar bağlantısı, preset listesi, son preset, açık sayfa) yalnızca pencerede tutulur, sayfalar okur.
    /// </summary>
    internal interface IPageHost
    {
        TrayApplicationContext Context { get; }
        SteelSeriesClient Client { get; }

        // Pencerenin kendi durumu (gizli sayfa / tepsideki pencere için iş yapılmaz)
        bool IsLoaded { get; }
        bool IsVisible { get; }
        string CurrentPage { get; }

        /// <summary>Kontroller config'den doldurulurken true: kaydetme olayları yok sayılır.</summary>
        bool IsPopulatingControls { get; }

        IReadOnlyList<SonarConfig> SonarPresets { get; }
        bool SonarConnected { get; }
        string LastPresetName { get; }

        /// <summary>Gizlenebilen sol menü sekmeleri ve seçili dildeki adları.</summary>
        IReadOnlyList<(string Key, string Label)> NavEntries { get; }

        void ShowPage(string page);
        void SetNavHidden(string key, bool hidden);
        void ToggleRecording();

        /// <summary>Sonar sayfasına geçer ve oyun taramasını orada başlatır.</summary>
        void ScanGames();

        /// <summary>Ayarlar kaydedildi: Sonar bağlantısı ve kapalı modül görünümü yeni ayarlara uysun.</summary>
        void OnSettingsSaved();

        void ApplyLanguage();

        /// <summary>Dil değişti: dinamik oluşturulan satırlar, sensör adları ve tepsi menüsü de yeni dile geçsin.</summary>
        void RefreshDynamicTexts();
    }

    /// <summary>Ana penceredeki sayfaların ortak tabanı. Pencere <see cref="Attach"/> ile bağlanır; XAML yüklenirken bağlı değildir.</summary>
    public abstract class PageBase : System.Windows.Controls.UserControl
    {
        private protected IPageHost _host = null!;
        private protected TrayApplicationContext _context = null!;

        internal void Attach(IPageHost host)
        {
            _host = host;
            _context = host.Context;
        }

        /// <summary>Kontrolleri config'den doldurur (kaydetme olayları bu sırada kapalıdır).</summary>
        internal virtual void LoadConfig() { }

        internal abstract void ApplyLanguage();

        /// <summary>Sayfa menüden açılınca (pencere gizliyken de çağrılabilir).</summary>
        internal virtual void OnShown() { }

        /// <summary>Başka bir sayfa açılınca.</summary>
        internal virtual void OnHidden() { }

        // Telemetri sayfası her saniye yenilenir; fırçalar her seferinde yeniden oluşturulmak yerine önbelleğe alınır
        private static readonly Dictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

        internal static SolidColorBrush BrushFrom(string hex)
        {
            if (!BrushCache.TryGetValue(hex, out var brush))
            {
                brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                brush.Freeze();
                BrushCache[hex] = brush;
            }
            return brush;
        }

        /// <summary>Tablo satırı: ilk sütun esnek (oyun adı), diğerleri sabit genişlikte; satırlar arasında ince çizgi.</summary>
        private protected UIElement BuildTableRow(string[] cells, double[] fixedWidths, bool header, bool first)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (double w in fixedWidths)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });

            for (int i = 0; i < cells.Length; i++)
            {
                var text = new TextBlock
                {
                    Text = cells[i],
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0),
                    FontSize = header ? 10.5 : 12,
                    FontWeight = header || i == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = (Brush)FindResource(header ? "TxtMuted" : i == 0 ? "TxtPrimary" : "TxtSecond")
                };
                Grid.SetColumn(text, i);
                grid.Children.Add(text);
            }

            return new Border
            {
                BorderBrush = (Brush)FindResource("Border"),
                BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0),
                Padding = new Thickness(0, 9, 0, 9),
                Child = grid
            };
        }
    }
}
