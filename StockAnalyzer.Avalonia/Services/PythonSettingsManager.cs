using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Threading;

namespace StockAnalyzer.Avalonia.Services
{
    public class PythonSettingsManager : IPythonSettingsManager, IPythonSettingsPersistence
    {
        private readonly string PythonSettingsFilePath;
        public PythonSettingsManager(string? filePath = null) => PythonSettingsFilePath = filePath ?? StockAnalyzer.Core.Common.PathDiscovery.ResolveConfigPath("user_python_settings.json");

        private bool _showUpdateConfirmationDialog = true;

        public bool ShowUpdateConfirmationDialog
        {
            get => _showUpdateConfirmationDialog;
            private set
            {
                if (_showUpdateConfirmationDialog != value)
                {
                    _showUpdateConfirmationDialog = value;
                    OnPropertyChanged();
                }
            }
        }

        public void SetShowUpdateConfirmationDialog(bool value)
        {
            ShowUpdateConfirmationDialog = value;
        }

        public async Task SaveAsync()
        {
            try
            {
                await SaveCheckedAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to save python settings: {ex.Message}");
            }
        }

        public async Task SaveCheckedAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var data = new PythonPersistenceData { ShowUpdateConfirmationDialog = ShowUpdateConfirmationDialog };
            using (await StockAnalyzer.Core.Common.SerializedPathGate.AcquireAsync(PythonSettingsFilePath, ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                // AtomicJsonFile's commit is indivisible/non-cancellable; do not throw after a successful commit.
                await StockAnalyzer.Core.Common.AtomicJsonFile.SaveAsync(PythonSettingsFilePath, data, options: null, preserveBackup: false, cancellationToken: ct).ConfigureAwait(false);
            }
        }
        public async Task LoadAsync()
        {
            try
            {
                if (!File.Exists(PythonSettingsFilePath))
                {
                    SetShowUpdateConfirmationDialog(true);
                    await SaveAsync();
                    return;
                }

                var data = await StockAnalyzer.Core.Common.AtomicJsonFile.LoadAsync<PythonPersistenceData?>(PythonSettingsFilePath);
                if (data.HasValue)
                {
                    SetShowUpdateConfirmationDialog(data.Value.ShowUpdateConfirmationDialog);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to load python settings: {ex.Message}");
                SetShowUpdateConfirmationDialog(true);
            }
        }

        private readonly record struct PythonPersistenceData
        {
            public bool ShowUpdateConfirmationDialog { get; init; }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
