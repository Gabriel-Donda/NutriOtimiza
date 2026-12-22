using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OtimizaPC.App.Services;
using OtimizaPC.Cleaning;
using OtimizaPC.Core;
using OtimizaPC.Core.Security;
using OtimizaPC.Core.Settings;
using OtimizaPC.Core.Updates;
using OtimizaPC.Hardware;
using OtimizaPC.Hardware.Sensors;

namespace OtimizaPC.App.ViewModels
{
    public sealed class HistoryEntry
    {
        public string When { get; set; }

        public string Area { get; set; }

        public string Message { get; set; }
    }

    public partial class SettingsViewModel : ObservableObject, IActivatable
    {
        private const int HistoryLimit = 300;

        private readonly SettingsStore _store;
        private readonly IDialogService _dialogs;
        private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);

        private readonly AppSettings _settings;
        private readonly DispatcherTimer _updateTimer;
        private bool _suppress;
        private bool _installerLaunched;
        private StagedInstaller _pendingInstaller;

        [ObservableProperty]
        private int _themeIndex;

        [ObservableProperty]
        private bool _animationsEnabled;

        [ObservableProperty]
        private bool _forceAnimations;

        [ObservableProperty]
        private bool _checkUpdatesOnStartup;

        [ObservableProperty]
        private bool _autoInstallUpdates;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(CheckUpdatesCommand), nameof(InstallUpdateCommand))]
        private bool _isUpdating;

        [ObservableProperty]
        private string _updateStatus;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasUpdate))]
        [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
        private UpdateInfo _availableUpdate;

        [ObservableProperty]
        private int _downloadProgress;

        [ObservableProperty]
        private bool _isCleanupScheduled;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanChangeCleanupSchedule))]
        private bool _isCleanupScheduleBusy;

        [ObservableProperty]
        private string _cleanupStatus;

        public bool CanChangeCleanupSchedule => IsAdministrator && !IsCleanupScheduleBusy;

        public SensorSetupViewModel SensorSetup { get; }

        public SettingsViewModel(SettingsStore store, IDialogService dialogs, SensorSetupViewModel sensorSetup)
        {
            SensorSetup = sensorSetup;
            _store = store;
            _dialogs = dialogs;
            _settings = store.Current;

            _suppress = true;
            ThemeIndex = (int)_settings.Theme;
            AnimationsEnabled = _settings.AnimationsEnabled;
            ForceAnimations = _settings.ForceAnimations;
            CheckUpdatesOnStartup = _settings.CheckUpdatesOnStartup;
            AutoInstallUpdates = _settings.AutoInstallUpdates;
            _suppress = false;
            // A capacidade de renderização pode mudar com o app aberto (driver, acesso remoto)
            MotionService.StateChanged += (_, __) => RefreshAnimationsStatus();

            // Reverifica a cada 6 horas com o app aberto
            _updateTimer = new DispatcherTimer { Interval = UpdateCheckInterval };
            _updateTimer.Tick += (_, __) => _ = CheckPeriodicallyAsync();
            _updateTimer.Start();
        }

        public IReadOnlyList<string> ThemeOptions { get; } = new[] { "Igual ao Windows", "Claro", "Escuro" };

        public ObservableCollection<HistoryEntry> History { get; } = new ObservableCollection<HistoryEntry>();

        public bool HasUpdate => AvailableUpdate != null;

        /// <summary>Instalador já baixado e verificado (null se ainda não há).</summary>
        public StagedInstaller PendingInstaller
        {
            get => _pendingInstaller;
            private set
            {
                if (SetProperty(ref _pendingInstaller, value)) OnPropertyChanged(nameof(IsUpdateReady));
            }
        }

        public bool IsUpdateReady => PendingInstaller != null;

        public bool IsAdministrator => AppInfo.IsAdministrator;

        public string VersionText => $"{AppInfo.Name} {AppInfo.Version} ({UpdateService.Architecture})";

        public string SystemText => Format.Join(" · ", WindowsInfo.DisplayVersion, OsInfo.IsServer ? "Windows Server" : null, WindowsInfo.DotNetFrameworkVersion);

        public string DataFolder => AppInfo.DataDirectory;

        /// <summary>Avisa a janela principal quando há atualização (para o aviso no topo).</summary>
        public event EventHandler UpdateFound;

        /// <summary>Estado real das animações: "Animações ativas" ou "Desativadas: motivo".</summary>
        public string AnimationsStatus => MotionService.StatusText;

        public bool AnimationsActive => MotionService.Enabled;

        private void RefreshAnimationsStatus()
        {
            OnPropertyChanged(nameof(AnimationsStatus));
            OnPropertyChanged(nameof(AnimationsActive));
        }

        public void OnActivated()
        {
            RefreshAnimationsStatus();
            SensorSetup.RefreshInstalledState();
            _ = RefreshCleanupStateAsync();
            LoadHistory();
        }

        public void OnDeactivated()
        {
        }

        // ---------- Preferências ----------

        partial void OnThemeIndexChanged(int value)
        {
            if (_suppress) return;
            _settings.Theme = (ThemePreference)value;
            _store.Save(_settings);
            ThemeService.Apply(_settings.Theme);
        }

        partial void OnAnimationsEnabledChanged(bool value)
        {
            if (_suppress) return;
            _settings.AnimationsEnabled = value;
            _store.Save(_settings);
            MotionService.Configure(value);
            RefreshAnimationsStatus();
        }

        partial void OnForceAnimationsChanged(bool value)
        {
            if (_suppress) return;
            _settings.ForceAnimations = value;
            _store.Save(_settings);
            MotionService.ConfigureForce(value);
            RefreshAnimationsStatus();
        }

        partial void OnCheckUpdatesOnStartupChanged(bool value)
        {
            if (_suppress) return;
            _settings.CheckUpdatesOnStartup = value;
            _store.Save(_settings);
        }

        partial void OnAutoInstallUpdatesChanged(bool value)
        {
            if (_suppress) return;
            _settings.AutoInstallUpdates = value;
            _store.Save(_settings);
        }

        // ---------- Atualizações ----------

        /// <summary>Verificação silenciosa na abertura do app: só avisa se houver versão nova.</summary>
        public async Task CheckOnStartupAsync()
        {
            if (!_settings.CheckUpdatesOnStartup || !UpdateService.IsValidRepository(_settings.EffectiveUpdateRepository)) return;
            await CheckAsync(silent: true);
        }

        private async Task CheckPeriodicallyAsync()
        {
            if (!_settings.CheckUpdatesOnStartup || PendingInstaller != null || IsUpdating) return;
            await CheckAsync(silent: true);
        }

        private bool CanCheck() => !IsUpdating;

        [RelayCommand(CanExecute = nameof(CanCheck))]
        private Task CheckUpdatesAsync() => CheckAsync(silent: false);

        private async Task CheckAsync(bool silent)
        {
            var repository = _settings.EffectiveUpdateRepository;
            if (!UpdateService.IsValidRepository(repository))
            {
                if (!silent) UpdateStatus = "Este app não tem um repositório de atualizações configurado.";
                return;
            }

            IsUpdating = true;
            if (!silent) UpdateStatus = "Procurando atualizações…";
            try
            {
                AvailableUpdate = await UpdateService.CheckAsync(repository, CancellationToken.None);
                _settings.LastUpdateCheck = DateTime.Now;
                _store.Save(_settings);

                if (AvailableUpdate != null)
                {
                    UpdateStatus = $"Versão {AvailableUpdate.Version.ToString(3)} disponível.";
                    if (AutoInstallUpdates) await DownloadInBackgroundAsync(AvailableUpdate);
                    UpdateFound?.Invoke(this, EventArgs.Empty);
                }
                else if (!silent)
                {
                    UpdateStatus = "Você já está na versão mais recente.";
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Falha ao verificar atualizações: " + ex.Message);
                if (!silent) UpdateStatus = "Não foi possível verificar: " + ex.Message;
            }
            finally
            {
                IsUpdating = false;
            }
        }

        /// <summary>Baixa o instalador sem interromper o usuário; falhas só vão para o log e o status.</summary>
        private async Task DownloadInBackgroundAsync(UpdateInfo update)
        {
            if (PendingInstaller?.Version == update.Version) return;

            UpdateService.DiscardInstaller(PendingInstaller);
            PendingInstaller = null;

            DownloadProgress = 0;
            UpdateStatus = "Baixando…";
            try
            {
                var progress = new Progress<int>(p =>
                {
                    DownloadProgress = p;
                    UpdateStatus = $"Baixando… {p}%";
                });
                PendingInstaller = await UpdateService.DownloadAsync(update, progress, CancellationToken.None);
                _installerLaunched = false;
                UpdateStatus = $"Atualização {update.Version.ToString(3)} baixada. Será instalada quando você fechar o app.";
            }
            catch (Exception ex)
            {
                Log.Warn("Falha ao baixar a atualização em segundo plano: " + ex.Message);
                UpdateStatus = "Não foi possível baixar a atualização: " + ex.Message;
            }
        }

        /// <summary>Ao fechar o app, instala (sem reabrir) a atualização que já foi baixada.</summary>
        public void InstallPendingOnExit()
        {
            if (PendingInstaller == null || _installerLaunched) return;
            try
            {
                _installerLaunched = true;
                UpdateService.LaunchInstaller(PendingInstaller, relaunch: false);
            }
            catch (Exception ex)
            {
                PendingInstaller = null;
                Log.Error("Falha ao instalar a atualização ao fechar", ex);
                UpdateStatus = "Não foi possível atualizar: " + ex.Message;
                MessageBox.Show(UpdateStatus, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool CanInstall() => HasUpdate && !IsUpdating;

        [RelayCommand(CanExecute = nameof(CanInstall))]
        private async Task InstallUpdateAsync()
        {
            var update = AvailableUpdate;
            if (!await _dialogs.ConfirmAsync($"Atualizar o {AppInfo.Name}",
                    $"Instalar a versão {update.Version.ToString(3)} agora? O {AppInfo.Name} será fechado e reaberto ao final.", "Atualizar"))
                return;

            if (IsUpdating || AvailableUpdate?.Version != update.Version) return;

            IsUpdating = true;
            try
            {
                var installer = PendingInstaller;
                if (installer?.Version != update.Version)
                {
                    UpdateService.DiscardInstaller(installer);
                    PendingInstaller = null;
                    DownloadProgress = 0;
                    UpdateStatus = "Baixando…";
                    var progress = new Progress<int>(p =>
                    {
                        DownloadProgress = p;
                        UpdateStatus = $"Baixando… {p}%";
                    });
                    installer = await UpdateService.DownloadAsync(update, progress, CancellationToken.None);
                    PendingInstaller = installer;
                }
                UpdateStatus = "Instalando…";
                _installerLaunched = true;
                UpdateService.LaunchInstaller(installer, relaunch: true);
            }
            catch (Exception ex)
            {
                PendingInstaller = null;
                _installerLaunched = false;
                Log.Error("Falha ao atualizar", ex);
                UpdateStatus = "Não foi possível atualizar: " + ex.Message;
                IsUpdating = false;
                return;
            }

            Application.Current.Shutdown();
        }

        [RelayCommand]
        private void OpenReleasePage()
        {
            if (AvailableUpdate?.PageUrl != null) Process.Start(AvailableUpdate.PageUrl);
        }

        // ---------- Limpeza automática ----------

        private readonly SessionUser _sessionMismatch = SessionUser.FindMismatch();

        partial void OnIsCleanupScheduledChanged(bool value)
        {
            if (_suppress || IsCleanupScheduleBusy) return;
            _ = RefreshCleanupStateAsync(value);
        }

        private async Task RefreshCleanupStateAsync(bool? requestedState = null)
        {
            if (IsCleanupScheduleBusy) return;

            var previousState = requestedState.HasValue ? !requestedState.Value : IsCleanupScheduled;
            IsCleanupScheduleBusy = true;
            try
            {
                string error = null;
                if (requestedState.HasValue)
                {
                    try
                    {
                        await Task.Run(() =>
                        {
                            if (requestedState.Value)
                            {
                                using (var process = Process.GetCurrentProcess())
                                    ScheduledCleanup.Enable(process.MainModule.FileName);
                            }
                            else
                            {
                                ScheduledCleanup.Disable();
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Falha ao alterar a limpeza automática", ex);
                        error = ex is UnsafeExecutableException ? ex.Message : requestedState.Value
                            ? "Não foi possível ativar a limpeza automática."
                            : "Não foi possível desativar a limpeza automática.";
                    }
                }

                bool enabled;
                string unsafeExecutable;
                try
                {
                    enabled = await Task.Run(() => ScheduledCleanup.IsEnabled());
                    unsafeExecutable = enabled ? await Task.Run(() => ScheduledCleanup.FindUnsafeExecutable()) : null;
                }
                catch (Exception ex)
                {
                    Log.Error("Falha ao consultar a limpeza automática", ex);
                    SetCleanupScheduleState(previousState);
                    CleanupStatus = (error == null ? "" : error + " ") + "Não foi possível confirmar o estado do agendamento.";
                    return;
                }

                SetCleanupScheduleState(enabled);
                if (requestedState.HasValue && enabled != requestedState.Value && error == null)
                    error = "O Agendador não confirmou a alteração.";

                if (error == null && unsafeExecutable != null)
                    error = $"Desative este agendamento: ele roda como administrador a partir de uma pasta que qualquer usuário pode alterar ({unsafeExecutable}).";
                else if (error == null && enabled && _sessionMismatch != null)
                    error = $"Agendada para a conta {_sessionMismatch.ProcessUserName}: só roda quando ela estiver conectada e não limpa os arquivos de {_sessionMismatch.SessionUserName}.";

                CleanupStatus = error ?? (enabled
                    ? "Domingo ao meio-dia, com o usuário conectado. Se o horário for perdido, o Agendador pode executar a limpeza mais tarde."
                    : IsAdministrator ? null : "Agendar requer executar como administrador.");
            }
            finally
            {
                IsCleanupScheduleBusy = false;
                if (requestedState.HasValue) LoadHistory();
            }
        }

        private void SetCleanupScheduleState(bool enabled)
        {
            _suppress = true;
            try
            {
                IsCleanupScheduled = enabled;
            }
            finally
            {
                _suppress = false;
            }
        }

        // ---------- Sensores ----------

        // ---------- Histórico ----------

        [RelayCommand]
        private void LoadHistory()
        {
            History.Clear();
            try
            {
                if (!File.Exists(Core.History.FilePath)) return;
                foreach (var line in Enumerable.Reverse(File.ReadAllLines(Core.History.FilePath)).Take(HistoryLimit))
                {
                    var parts = line.Split('\t');
                    if (parts.Length < 3) continue;
                    History.Add(new HistoryEntry
                    {
                        When = DateTime.TryParseExact(parts[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)
                            ? when.ToString("dd/MM/yyyy HH:mm")
                            : parts[0],
                        Area = parts[1],
                        Message = string.Join("\t", parts.Skip(2)),
                    });
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Falha ao ler o histórico: " + ex.Message);
            }
        }

        [RelayCommand]
        private void OpenDataFolder() => Process.Start("explorer.exe", $"\"{AppInfo.DataDirectory}\"");
    }
}
