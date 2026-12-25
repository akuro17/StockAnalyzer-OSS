using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;

namespace StockAnalyzer.Avalonia.Services
{
    public class FontSettingsManager : IFontSettingsManager
    {
        private static readonly string DefaultFontSettingsFilePath = StockAnalyzer.Core.Common.PathDiscovery.ResolveConfigPath("user_font_settings.json");

        private const string BaseFontSizeKey = "BaseFontSize";
        private const string SubtitleFontSizeKey = "SubtitleFontSize";
        private const string TitleFontSizeKey = "TitleFontSize";
        private const string DetailFontSizeKey = "DetailFontSize";
        private const string HelperFontSizeKey = "HelperFontSize";
        private const string TooltipFontSizeKey = "TooltipFontSize";

        private const double MinFontSize = 12.0;
        private const double MaxFontSize = 24.0;

        private readonly string _fontSettingsFilePath;
        private readonly object _stateLock = new();
        private long _stateVersion;

        private double _baseFontSize = FontDefaults.Base;
        private double _titleFontSize = FontDefaults.Title;
        private double _detailFontSize = FontDefaults.Detail;
        private double _helperFontSize = FontDefaults.Helper;
        private double _tooltipFontSize = FontDefaults.Tooltip;

        public FontSettingsManager()
            : this(DefaultFontSettingsFilePath)
        {
        }

        /// <summary>Test seam: lets tests persist/load font settings in an isolated location.</summary>
        internal FontSettingsManager(string fontSettingsFilePath)
        {
            _fontSettingsFilePath = fontSettingsFilePath;
        }

        public double BaseFontSize
        {
            get => _baseFontSize;
            private set
            {
                if (Math.Abs(_baseFontSize - value) > 0.001)
                {
                    _baseFontSize = value;
                    OnPropertyChanged();
                }
            }
        }

        public double TitleFontSize
        {
            get => _titleFontSize;
            private set
            {
                if (Math.Abs(_titleFontSize - value) > 0.001)
                {
                    _titleFontSize = value;
                    OnPropertyChanged();
                }
            }
        }

        public double DetailFontSize
        {
            get => _detailFontSize;
            private set
            {
                if (Math.Abs(_detailFontSize - value) > 0.001)
                {
                    _detailFontSize = value;
                    OnPropertyChanged();
                }
            }
        }

        public double HelperFontSize
        {
            get => _helperFontSize;
            private set
            {
                if (Math.Abs(_helperFontSize - value) > 0.001)
                {
                    _helperFontSize = value;
                    OnPropertyChanged();
                }
            }
        }

        public double TooltipFontSize
        {
            get => _tooltipFontSize;
            private set
            {
                if (Math.Abs(_tooltipFontSize - value) > 0.001)
                {
                    _tooltipFontSize = value;
                    OnPropertyChanged();
                }
            }
        }

        public void SetBaseFontSize(double size)
        {
            if (!double.IsFinite(size) || size < MinFontSize || size > MaxFontSize)
                return;

            lock (_stateLock)
            {
                _stateVersion++;
            }
            BaseFontSize = size;
            UpdateBaseAndSubtitleAppResources(size);
        }

        public void SetTitleFontSize(double size)
        {
            if (!double.IsFinite(size) || size < MinFontSize || size > MaxFontSize)
                return;

            lock (_stateLock)
            {
                _stateVersion++;
            }
            TitleFontSize = size;
            UpdateAppResource(TitleFontSizeKey, size);
        }

        public void SetDetailFontSize(double size)
        {
            if (!double.IsFinite(size) || size < MinFontSize || size > MaxFontSize)
                return;

            lock (_stateLock)
            {
                _stateVersion++;
            }
            DetailFontSize = size;
            UpdateAppResource(DetailFontSizeKey, size);
        }

        public void SetHelperFontSize(double size)
        {
            if (!double.IsFinite(size) || size < MinFontSize || size > MaxFontSize)
                return;

            lock (_stateLock)
            {
                _stateVersion++;
            }
            HelperFontSize = size;
            UpdateAppResource(HelperFontSizeKey, size);
        }

        public void SetTooltipFontSize(double size)
        {
            if (!double.IsFinite(size) || size < MinFontSize || size > MaxFontSize)
                return;

            lock (_stateLock)
            {
                _stateVersion++;
            }
            TooltipFontSize = size;
            UpdateAppResource(TooltipFontSizeKey, size);
        }

        /// <summary>
        /// Normalizes persisted font sizes to [12.0, 24.0]; non-finite values fall back to <paramref name="defaultSize"/>.
        /// </summary>
        internal static double NormalizeFontSize(double size, double defaultSize, string keyName)
        {
            if (!double.IsFinite(size))
            {
                Serilog.Log.Warning("Font setting {Key} had non-finite value ({Value}); using default {Default}.", keyName, size, defaultSize);
                return defaultSize;
            }

            if (size < MinFontSize || size > MaxFontSize)
            {
                double clamped = Math.Clamp(size, MinFontSize, MaxFontSize);
                Serilog.Log.Warning("Font setting {Key} ({Value}) was out of range [{Min}, {Max}]; clamping to {Clamped}.", keyName, size, MinFontSize, MaxFontSize, clamped);
                return clamped;
            }

            return size;
        }

        /// <summary>
        /// Seeds the application's semantic font-size resources from <see cref="FontDefaults"/> so the
        /// defaults live in one place (App.axaml no longer declares them). Called once from
        /// <c>App.Initialize</c>; <see cref="LoadAsync"/> later overwrites them with saved user values.
        /// </summary>
        public static void SeedDefaultResources(global::Avalonia.Controls.IResourceDictionary resources)
        {
            resources[BaseFontSizeKey] = FontDefaults.Base;
            resources[SubtitleFontSizeKey] = FontDefaults.Base;
            resources[TitleFontSizeKey] = FontDefaults.Title;
            resources[DetailFontSizeKey] = FontDefaults.Detail;
            resources[HelperFontSizeKey] = FontDefaults.Helper;
            resources[TooltipFontSizeKey] = FontDefaults.Tooltip;
        }

        private static void UpdateBaseAndSubtitleAppResources(double size)
        {
            if (Application.Current == null) return;
            if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            {
                var resources = Application.Current.Resources;
                resources[BaseFontSizeKey] = size;
                resources[SubtitleFontSizeKey] = size;
            }
            else
            {
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (Application.Current == null) return;
                    var resources = Application.Current.Resources;
                    resources[BaseFontSizeKey] = size;
                    resources[SubtitleFontSizeKey] = size;
                });
            }
        }

        private static void UpdateAppResource(string key, object value)
        {
            if (Application.Current == null) return;
            if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            {
                Application.Current.Resources[key] = value;
            }
            else
            {
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (Application.Current != null)
                    {
                        Application.Current.Resources[key] = value;
                    }
                });
            }
        }

        private static void UpdateAllAppResources(double baseSize, double titleSize, double detailSize, double helperSize, double tooltipSize)
        {
            if (Application.Current == null) return;
            if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            {
                var resources = Application.Current.Resources;
                resources[BaseFontSizeKey] = baseSize;
                resources[SubtitleFontSizeKey] = baseSize;
                resources[TitleFontSizeKey] = titleSize;
                resources[DetailFontSizeKey] = detailSize;
                resources[HelperFontSizeKey] = helperSize;
                resources[TooltipFontSizeKey] = tooltipSize;
            }
            else
            {
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (Application.Current == null) return;
                    var resources = Application.Current.Resources;
                    resources[BaseFontSizeKey] = baseSize;
                    resources[SubtitleFontSizeKey] = baseSize;
                    resources[TitleFontSizeKey] = titleSize;
                    resources[DetailFontSizeKey] = detailSize;
                    resources[HelperFontSizeKey] = helperSize;
                    resources[TooltipFontSizeKey] = tooltipSize;
                });
            }
        }

        private void ApplyHydratedBatch(double baseSize, double titleSize, double detailSize, double helperSize, double tooltipSize, long expectedVersion)
        {
            lock (_stateLock)
            {
                if (_stateVersion != expectedVersion)
                {
                    return;
                }
                _stateVersion++;
            }

            BaseFontSize = baseSize;
            TitleFontSize = titleSize;
            DetailFontSize = detailSize;
            HelperFontSize = helperSize;
            TooltipFontSize = tooltipSize;
            UpdateAllAppResources(baseSize, titleSize, detailSize, helperSize, tooltipSize);
        }

        public async Task SaveAsync()
        {
            try
            {
                using (await StockAnalyzer.Core.Common.SerializedPathGate.AcquireAsync(_fontSettingsFilePath).ConfigureAwait(false))
                {
                    FontPersistenceData data;
                    lock (_stateLock)
                    {
                        data = new FontPersistenceData
                        {
                            BaseFontSize = _baseFontSize,
                            TitleFontSize = _titleFontSize,
                            DetailFontSize = _detailFontSize,
                            HelperFontSize = _helperFontSize,
                            TooltipFontSize = _tooltipFontSize
                        };
                    }

                    await StockAnalyzer.Core.Common.AtomicJsonFile.SaveAsync(_fontSettingsFilePath, data).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Failed to save font settings to {Path}.", _fontSettingsFilePath);
            }
        }

        public async Task LoadAsync()
        {
            long startVersion;
            lock (_stateLock)
            {
                startVersion = _stateVersion;
            }

            try
            {
                bool fileExists;
                FontPersistenceData? data = null;

                using (await StockAnalyzer.Core.Common.SerializedPathGate.AcquireAsync(_fontSettingsFilePath).ConfigureAwait(false))
                {
                    fileExists = File.Exists(_fontSettingsFilePath);
                    if (fileExists)
                    {
                        data = await StockAnalyzer.Core.Common.AtomicJsonFile.LoadAsync<FontPersistenceData?>(_fontSettingsFilePath).ConfigureAwait(false);
                    }
                }

                if (!fileExists)
                {
                    lock (_stateLock)
                    {
                        if (_stateVersion != startVersion)
                        {
                            return;
                        }
                    }

                    ApplyHydratedBatch(FontDefaults.Base, FontDefaults.Title, FontDefaults.Detail, FontDefaults.Helper, FontDefaults.Tooltip, startVersion);
                    await SaveAsync().ConfigureAwait(false);
                    return;
                }

                if (data.HasValue)
                {
                    var val = data.Value;
                    double baseSize = NormalizeFontSize(val.BaseFontSize, FontDefaults.Base, BaseFontSizeKey);
                    double titleSize = NormalizeFontSize(val.TitleFontSize, FontDefaults.Title, TitleFontSizeKey);
                    double detailSize = NormalizeFontSize(val.DetailFontSize, FontDefaults.Detail, DetailFontSizeKey);
                    double helperSize = NormalizeFontSize(val.HelperFontSize, FontDefaults.Helper, HelperFontSizeKey);
                    // Pre-existing settings files predate this field and deserialize it as 0.0; preserve legacy fallback.
                    double rawTooltip = val.TooltipFontSize == 0.0 ? FontDefaults.Tooltip : val.TooltipFontSize;
                    double tooltipSize = NormalizeFontSize(rawTooltip, FontDefaults.Tooltip, TooltipFontSizeKey);

                    ApplyHydratedBatch(baseSize, titleSize, detailSize, helperSize, tooltipSize, startVersion);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Failed to load font settings from {Path}; using defaults without overwriting.", _fontSettingsFilePath);
                ApplyHydratedBatch(FontDefaults.Base, FontDefaults.Title, FontDefaults.Detail, FontDefaults.Helper, FontDefaults.Tooltip, startVersion);
            }
        }

        private readonly record struct FontPersistenceData
        {
            public double BaseFontSize { get; init; }
            public double TitleFontSize { get; init; }
            public double DetailFontSize { get; init; }
            public double HelperFontSize { get; init; }
            public double TooltipFontSize { get; init; }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
