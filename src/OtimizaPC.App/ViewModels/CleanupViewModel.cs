using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OtimizaPC.App.Services;
using OtimizaPC.Cleaning;
using OtimizaPC.Cleaning.Analysis;
using OtimizaPC.Core;
using OtimizaPC.Core.Settings;
using Wpf.Ui.Controls;

namespace OtimizaPC.App.ViewModels
{
    public enum CleanupItemState
    {
        Idle,
        Scanning,
        Scanned,
        Cleaning,
        Cleaned,
        Error,
    }

    public partial class CleanupItemViewModel : ObservableObject
    {
        [ObservableProperty]
        private bool _isSelected;

        [ObservableProperty]
        private CleanupItemState _state = CleanupItemState.Idle;

        [ObservableProperty]
        private string _sizeText = "—";

        [ObservableProperty]
        private string _statusText;

        public CleanupItemViewModel(Cleaner cleaner)
        {
            Cleaner = cleaner;
            IsEnabled = !cleaner.RequiresAdmin || AppInfo.IsAdministrator;
            IsSelected = cleaner.DefaultSelected && IsEnabled;
            StatusText = IsEnabled ? null : "Requer administrador";
            Icon = IconService.FromExecutable(ResolveExecutablePath(cleaner.Id));
        }

        public Cleaner Cleaner { get; }

        public string Name => Cleaner.Name;

        public string Description => Cleaner.Description;

        public bool IsEnabled { get; }

        /// <summary>Ícone do aplicativo; itens do Windows usam o símbolo genérico quando não há executável.</summary>
        public BitmapSource Icon { get; }

        public bool IsModerate => Cleaner.Risk == CleanupRisk.Moderate;

        public CleanupScan Scan { get; private set; }

        /// <summary>Aplicativo aberto no momento da análise (ex.: navegador); não entra no total a liberar.</summary>
        [ObservableProperty]
        private bool _isBlocked;

        public long SelectedBytes => IsSelected && !IsBlocked && Scan != null && State == CleanupItemState.Scanned ? Scan.Bytes : 0;

        public long ProgressWeightBytes => Scan == null || !Scan.SizeKnown
            ? 100L * 1024 * 1024
            : Math.Max(Scan.Bytes, 256L * 1024);

        private static string ResolveExecutablePath(string id)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? programFiles;

            switch (id)
            {
                case "chrome":
                    return FirstExisting(
                        Path.Combine(local, @"Google\Chrome\Application\chrome.exe"),
                        Path.Combine(programFiles, @"Google\Chrome\Application\chrome.exe"),
                        Path.Combine(programFilesX86, @"Google\Chrome\Application\chrome.exe"));
                case "edge":
                    return FirstExisting(
                        Path.Combine(programFilesX86, @"Microsoft\Edge\Application\msedge.exe"),
                        Path.Combine(programFiles, @"Microsoft\Edge\Application\msedge.exe"),
                        Path.Combine(local, @"Microsoft\Edge\Application\msedge.exe"));
                case "brave":
                    return FirstExisting(
                        Path.Combine(local, @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                        Path.Combine(programFiles, @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                        Path.Combine(programFilesX86, @"BraveSoftware\Brave-Browser\Application\brave.exe"));
                case "vivaldi":
                    return FirstExisting(
                        Path.Combine(local, @"Vivaldi\Application\vivaldi.exe"),
                        Path.Combine(programFiles, @"Vivaldi\Application\vivaldi.exe"),
                        Path.Combine(programFilesX86, @"Vivaldi\Application\vivaldi.exe"));
                case "opera":
                    return FirstExisting(
                        Path.Combine(local, @"Programs\Opera\opera.exe"),
                        Path.Combine(local, @"Programs\Opera GX\opera.exe"),
                        Path.Combine(programFiles, @"Opera\opera.exe"),
                        Path.Combine(programFilesX86, @"Opera\opera.exe"));
                case "firefox":
                    return FirstExisting(
                        Path.Combine(programFiles, @"Mozilla Firefox\firefox.exe"),
                        Path.Combine(programFilesX86, @"Mozilla Firefox\firefox.exe"),
                        Path.Combine(local, @"Mozilla Firefox\firefox.exe"));
                case "discord":
                    return FindVersionedExecutable(Path.Combine(local, "Discord"), "Discord.exe");
                case "teams-classic":
                    return FirstExisting(
                        Path.Combine(roaming, @"Microsoft\Teams\current\Teams.exe"),
                        Path.Combine(local, @"Microsoft\Teams\current\Teams.exe"),
                        Path.Combine(programFiles, @"Microsoft Teams\current\ms-teams.exe"),
                        Path.Combine(programFilesX86, @"Microsoft Teams\current\ms-teams.exe"));
                case "spotify":
                    return FirstExisting(
                        Path.Combine(local, @"Spotify\Spotify.exe"),
                        Path.Combine(roaming, @"Spotify\Spotify.exe"),
                        Path.Combine(programFiles, @"Spotify\Spotify.exe"));
                case "vscode":
                    return FirstExisting(
                        Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"),
                        Path.Combine(programFiles, @"Microsoft VS Code\Code.exe"),
                        Path.Combine(programFilesX86, @"Microsoft VS Code\Code.exe"));
                case "slack":
                    return FindVersionedExecutable(Path.Combine(local, "slack"), "slack.exe")
                        ?? FirstExisting(Path.Combine(programFiles, @"Slack\slack.exe"), Path.Combine(programFilesX86, @"Slack\slack.exe"));
                case "steam":
                    return FirstExisting(
                        Path.Combine(programFilesX86, @"Steam\steam.exe"),
                        Path.Combine(programFiles, @"Steam\steam.exe"));
                case "epic-games":
                    return FirstExisting(
                        Path.Combine(programFilesX86, @"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe"),
                        Path.Combine(programFiles, @"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe"),
                        Path.Combine(local, @"EpicGamesLauncher\Saved\Config\Windows\EpicGamesLauncher.exe"));
                default:
                    return null;
            }
        }

        private static string FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);

        private static string FindVersionedExecutable(string root, string executable)
        {
            if (!Directory.Exists(root)) return null;
            try
            {
                return Directory.GetDirectories(root, "app-*")
                    .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                    .Select(path => Path.Combine(path, executable))
                    .FirstOrDefault(File.Exists);
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Prepara o item para uma nova análise, descartando o resultado anterior.</summary>
        public void ApplyScanning()
        {
            Scan = null;
            IsBlocked = false;
            State = CleanupItemState.Scanning;
            StatusText = "Analisando…";
            OnPropertyChanged(nameof(SelectedBytes));
        }

        public void ApplyCancelled(string message = "Cancelado")
        {
            State = CleanupItemState.Idle;
            StatusText = message;
            OnPropertyChanged(nameof(SelectedBytes));
        }

        public void ApplyScan(CleanupScan scan)
        {
            Scan = scan;
            State = CleanupItemState.Scanned;
            if (!scan.SizeKnown)
            {
                SizeText = "Calculado ao limpar";
                StatusText = scan.Note;
                return;
            }

            SizeText = scan.Bytes > 0 ? Format.Bytes(scan.Bytes) : "Vazio";
            var parts = new List<string>();
            if (scan.ItemCount > 0) parts.Add($"{scan.ItemCount:N0} item(ns)");
            if (scan.InaccessibleFolders > 0) parts.Add($"{scan.InaccessibleFolders} pasta(s) sem acesso");
            if (!string.IsNullOrEmpty(scan.Note)) parts.Add(scan.Note);
            var blocked = Cleaner.GetBlockedReason();
            IsBlocked = blocked != null;
            if (blocked != null) parts.Add(blocked);
            StatusText = parts.Count > 0 ? string.Join(" · ", parts) : null;
            OnPropertyChanged(nameof(SelectedBytes));
        }

        public void ApplyResult(CleanResult result)
        {
            State = result.HasErrors ? CleanupItemState.Error : CleanupItemState.Cleaned;
            SizeText = Format.Bytes(result.FreedBytes);
            var text = "Liberado";
            if (result.Skipped > 0) text += $" · {result.Skipped:N0} item(ns) ignorado(s)";
            if (!string.IsNullOrEmpty(result.Note)) text += " · " + result.Note;
            StatusText = text;
            OnPropertyChanged(nameof(SelectedBytes));
        }

        public void ApplyError(string message)
        {
            State = CleanupItemState.Error;
            StatusText = message;
            OnPropertyChanged(nameof(SelectedBytes));
        }

        public void ApplySkipped(string reason)
        {
            IsBlocked = true;
            StatusText = reason;
            OnPropertyChanged(nameof(SelectedBytes));
        }

        partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(SelectedBytes));

        partial void OnIsBlockedChanged(bool value) => OnPropertyChanged(nameof(SelectedBytes));
    }

    public sealed partial class CleanupGroupViewModel : ObservableObject
    {
        public CleanupGroupViewModel(string name, IEnumerable<CleanupItemViewModel> items)
        {
            Name = name;
            Items = new ObservableCollection<CleanupItemViewModel>(items);
        }

        public string Name { get; }

        public ObservableCollection<CleanupItemViewModel> Items { get; }

        [ObservableProperty]
        private bool _isExpanded = true;

        public int ItemCount => Items.Count;

        public string ToggleHint => IsExpanded ? "Clique para recolher" : "Clique para expandir";

        partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(ToggleHint));

        public SymbolRegular Icon => IconFor(Name);

        private static SymbolRegular IconFor(string name)
        {
            switch (name)
            {
                case CleanupGroups.Windows: return SymbolRegular.Window24;
                case CleanupGroups.Browsers: return SymbolRegular.Globe24;
                case CleanupGroups.Apps: return SymbolRegular.Apps24;
                case CleanupGroups.Privacy: return SymbolRegular.Shield24;
                default: return SymbolRegular.Broom24;
            }
        }
    }

    public partial class CleanupViewModel : ObservableObject, IActivatable
    {
        private const int ScanConcurrency = 4;

        private readonly IDialogService _dialogs;
        private readonly SettingsStore _store;
        private readonly AppSettings _settings;
        private CancellationTokenSource _cts;
        private bool _loaded;
        private bool _changingExpansion;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(CleanCommand), nameof(CancelCommand))]
        private bool _isBusy;

        [ObservableProperty]
        private bool _hasScanned;

        [ObservableProperty]
        private double _progress;

        [ObservableProperty]
        private string _progressText = "0 de 0 itens";

        [ObservableProperty]
        private string _headline = "Analise o computador para ver quanto espaço pode ser liberado";

        [ObservableProperty]
        private string _statusMessage;

        public CleanupViewModel(IDialogService dialogs, SettingsStore store)
        {
            _dialogs = dialogs;
            _store = store;
            _settings = _store.Current;
            if (_settings.CollapsedCleanupGroups == null)
                _settings.CollapsedCleanupGroups = new List<string>();
        }

        public ObservableCollection<CleanupGroupViewModel> Groups { get; } = new ObservableCollection<CleanupGroupViewModel>();

        private IEnumerable<CleanupItemViewModel> AllItems => Groups.SelectMany(g => g.Items);

        public string SelectedTotalText => Format.Bytes(AllItems.Sum(i => i.SelectedBytes));

        public bool CanClean => HasScanned && !IsBusy;

        public bool ShowPrimaryScan => !IsBusy && !HasScanned;

        public bool ShowSecondaryScan => !IsBusy && HasScanned;

        public bool ShowClean => !IsBusy && HasScanned;

        public bool ShowCancel => IsBusy;

        public void OnActivated()
        {
            if (_loaded) return;
            _loaded = true;
            LoadCatalog();
        }

        public void OnDeactivated()
        {
        }

        private void LoadCatalog()
        {
            var order = new[] { CleanupGroups.Windows, CleanupGroups.Browsers, CleanupGroups.Apps, CleanupGroups.Privacy };
            foreach (var group in CleanupCatalog.Create().GroupBy(c => c.Group).OrderBy(g => Array.IndexOf(order, g.Key)))
            {
                var items = group.Select(c => new CleanupItemViewModel(c)).ToList();
                foreach (var item in items) item.PropertyChanged += OnItemChanged;
                var viewModel = new CleanupGroupViewModel(group.Key, items)
                {
                    IsExpanded = !_settings.CollapsedCleanupGroups.Contains(group.Key)
                };
                viewModel.PropertyChanged += OnGroupPropertyChanged;
                Groups.Add(viewModel);
            }
            StatusMessage = DefaultStatus;
        }

        private static string DefaultStatus =>
            AppInfo.IsAdministrator ? null : "Executando sem administrador: itens do sistema estão desabilitados.";

        private void OnItemChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CleanupItemViewModel.SelectedBytes))
                OnPropertyChanged(nameof(SelectedTotalText));
        }

        partial void OnIsBusyChanged(bool value)
        {
            OnPropertyChanged(nameof(CanClean));
            OnPropertyChanged(nameof(ShowPrimaryScan));
            OnPropertyChanged(nameof(ShowSecondaryScan));
            OnPropertyChanged(nameof(ShowClean));
            OnPropertyChanged(nameof(ShowCancel));
        }

        partial void OnHasScannedChanged(bool value)
        {
            OnPropertyChanged(nameof(CanClean));
            OnPropertyChanged(nameof(ShowPrimaryScan));
            OnPropertyChanged(nameof(ShowSecondaryScan));
            OnPropertyChanged(nameof(ShowClean));
            CleanCommand.NotifyCanExecuteChanged();
        }

        private bool CanScan() => !IsBusy;

        [RelayCommand(CanExecute = nameof(CanScan))]
        private async Task ScanAsync()
        {
            var items = AllItems.Where(i => i.IsEnabled).ToList();
            if (items.Count == 0) return;

            IsBusy = true;
            Progress = 0;
            Headline = "Analisando…";
            HasScanned = false;
            // Um novo scan não pode reutilizar tamanhos/seleções da análise anterior
            foreach (var item in items) item.ApplyScanning();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var done = 0;
            var byCleaner = items.ToDictionary(i => i.Cleaner);

            try
            {
                IProgress<CleanupScanOutcome> progress = new Progress<CleanupScanOutcome>(outcome =>
                {
                    ApplyScanOutcome(outcome, byCleaner);
                    var completed = Interlocked.Increment(ref done);
                    Progress = completed * 100.0 / items.Count;
                    ProgressText = $"{completed} de {items.Count} itens";
                });

                var result = await CleanupAnalyzer.ScanAsync(
                    items.Select(i => i.Cleaner), token, progress.Report, ScanConcurrency);

                // Só uma análise completa libera a limpeza; cancelamento ou falha deixam a análise parcial
                HasScanned = result.IsComplete;

                if (result.WasCancelled)
                {
                    Headline = "Análise cancelada";
                    StatusMessage = "A análise foi cancelada: analise novamente para liberar a limpeza.";
                    Log.Warn($"Análise de limpeza cancelada após {result.ScannedCount} de {items.Count} itens");
                }
                else if (result.HasErrors)
                {
                    var failed = result.Items.Count(i => i.Error != null);
                    Headline = "Análise incompleta";
                    StatusMessage = $"{failed} item(ns) não puderam ser analisados. Analise novamente para liberar a limpeza.";
                    Log.Warn($"Análise de limpeza incompleta: {failed} item(ns) com falha");
                }
                else
                {
                    Headline = $"{Format.Bytes(result.TotalBytes)} podem ser liberados";
                    Progress = 100;
                    ProgressText = $"{items.Count} de {items.Count} itens";
                    StatusMessage = DefaultStatus;
                    Log.Info($"Análise de limpeza concluída: {Format.Bytes(result.TotalBytes)} em {result.ScannedCount} itens");
                }
            }
            catch (OperationCanceledException)
            {
                HasScanned = false;
                Headline = "Análise cancelada";
                StatusMessage = "A análise foi cancelada: analise novamente para liberar a limpeza.";
            }
            finally
            {
                IsBusy = false;
                OnPropertyChanged(nameof(SelectedTotalText));
            }
        }

        private void ApplyScanOutcome(CleanupScanOutcome outcome, IDictionary<Cleaner, CleanupItemViewModel> byCleaner)
        {
            if (!byCleaner.TryGetValue(outcome.Cleaner, out var item)) return;

            if (outcome.WasCancelled)
            {
                item.ApplyCancelled();
                return;
            }

            if (outcome.Error != null)
            {
                item.ApplyError("Erro: " + outcome.Error);
                return;
            }

            item.ApplyScan(outcome.Scan);
        }

        private bool CanRunClean() => HasScanned && !IsBusy;

        [RelayCommand(CanExecute = nameof(CanRunClean))]
        private async Task CleanAsync()
        {
            var candidates = AllItems.Where(i => i.IsSelected && i.IsEnabled && i.State == CleanupItemState.Scanned).ToList();

            // Reavalia agora: o usuário pode ter fechado (ou aberto) um navegador depois da análise
            foreach (var item in candidates) item.IsBlocked = item.Cleaner.GetBlockedReason() != null;
            var selected = candidates.Where(i => !i.IsBlocked).ToList();
            var blockedNames = candidates.Where(i => i.IsBlocked).Select(i => i.Name).ToList();

            if (selected.Count == 0)
            {
                StatusMessage = blockedNames.Count > 0
                    ? "Feche os aplicativos indicados para limpar: " + string.Join(", ", blockedNames)
                    : "Nenhum item analisado está selecionado.";
                return;
            }

            if (!await _dialogs.ConfirmAsync("Confirmar limpeza", BuildConfirmation(selected, blockedNames), "Limpar"))
                return;

            IsBusy = true;
            Progress = 0;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            long freed = 0;
            var skippedFiles = 0;
            var skippedCategories = blockedNames.Count;
            var failedCategories = 0;
            var totalWeight = selected.Sum(i => i.ProgressWeightBytes);
            long processedWeight = 0;
            var processed = 0;
            CleanupItemViewModel interrupted = null;
            ProgressText = $"0 de {selected.Count} categorias processadas";
            StatusMessage = "Limpando…";

            try
            {
                foreach (var item in selected)
                {
                    if (token.IsCancellationRequested) break;

                    var blocked = item.Cleaner.GetBlockedReason();
                    if (blocked != null)
                    {
                        item.ApplySkipped(blocked);
                        skippedCategories++;
                    }
                    else
                    {
                        Headline = $"Limpando: {item.Name}";
                        item.State = CleanupItemState.Cleaning;
                        item.StatusText = "Limpando…";
                        try
                        {
                            var result = await Task.Run(() => item.Cleaner.Clean(item.Scan, token), token);
                            item.ApplyResult(result);
                            freed += result.FreedBytes;
                            skippedFiles += result.Skipped;
                            if (result.HasErrors) failedCategories++;
                            Log.Info($"Limpeza '{item.Cleaner.Id}': {Format.Bytes(result.FreedBytes)} liberados, {result.Deleted} removidos, {result.Skipped} ignorados");
                        }
                        catch (OperationCanceledException ex)
                        {
                            interrupted = item;
                            if (ex is CleanupCancelledException cancellation)
                            {
                                freed += cancellation.Result.FreedBytes;
                                skippedFiles += cancellation.Result.Skipped;
                                item.SizeText = Format.Bytes(cancellation.Result.FreedBytes);
                                item.ApplyCancelled($"Interrompido · {item.SizeText} liberados");
                            }
                            else
                            {
                                item.ApplyCancelled("Interrompido");
                            }
                            break;
                        }
                        catch (Exception ex)
                        {
                            Log.Error($"Falha ao limpar '{item.Name}'", ex);
                            item.ApplyError("Erro: " + ex.Message);
                            failedCategories++;
                        }
                    }

                    processed++;
                    processedWeight += item.ProgressWeightBytes;
                    Progress = processedWeight * 100.0 / totalWeight;
                    ProgressText = $"{processed} de {selected.Count} categorias processadas";
                }

                var pending = selected.Count - processed - (interrupted == null ? 0 : 1);
                var cancelled = processed < selected.Count;
                var summary = new List<string> { $"{Format.Bytes(freed)} liberados" };
                if (cancelled)
                {
                    foreach (var item in selected.Skip(selected.Count - pending))
                        item.ApplyCancelled("Pendente");

                    if (interrupted != null) summary.Add($"{interrupted.Name} interrompido");
                    summary.Add($"{pending} categoria(s) pendente(s)");
                }
                if (failedCategories > 0) summary.Add($"{failedCategories} categoria(s) com erro");
                if (skippedCategories > 0) summary.Add($"{skippedCategories} categoria(s) ignorada(s)");
                if (skippedFiles > 0) summary.Add($"{skippedFiles:N0} item(ns) ignorado(s)");

                if (cancelled)
                    Headline = "Limpeza cancelada";
                else if (failedCategories > 0)
                    Headline = "Limpeza terminou com erros";
                else if (skippedCategories > 0 || skippedFiles > 0)
                    Headline = "Limpeza terminou com itens ignorados";
                else
                    Headline = "Limpeza concluída";
                StatusMessage = string.Join(" · ", summary);
            }
            finally
            {
                HasScanned = false;
                IsBusy = false;
                OnPropertyChanged(nameof(SelectedTotalText));
            }
        }

        private static string BuildConfirmation(IReadOnlyList<CleanupItemViewModel> selected, IReadOnlyList<string> blockedNames)
        {
            var known = selected.Where(i => i.Scan.SizeKnown).Sum(i => i.Scan.Bytes);
            var sb = new StringBuilder();
            sb.Append($"Serão limpos {selected.Count} item(ns), liberando cerca de {Format.Bytes(known)}.");

            if (blockedNames.Count > 0)
                sb.Append("\n\nIgnorados porque estão abertos: ").Append(string.Join(", ", blockedNames)).Append('.');

            var moderate = selected.Where(i => i.IsModerate).Select(i => i.Name).ToList();
            if (moderate.Count > 0)
                sb.Append("\n\nAtenção, itens com efeito colateral: ").Append(string.Join(", ", moderate)).Append('.');

            if (selected.Any(i => !i.Scan.SizeKnown))
                sb.Append("\n\nA limpeza de componentes do Windows (DISM) pode levar vários minutos.");

            sb.Append("\n\nOs arquivos removidos não vão para a lixeira.");
            return sb.ToString();
        }

        private bool CanCancel() => IsBusy;

        [RelayCommand(CanExecute = nameof(CanCancel))]
        private void Cancel()
        {
            _cts?.Cancel();
            StatusMessage = "Cancelando…";
        }

        [RelayCommand]
        private void SelectRecommended()
        {
            foreach (var item in AllItems)
                item.IsSelected = item.IsEnabled && item.Cleaner.DefaultSelected;
        }

        [RelayCommand]
        private void SelectNone()
        {
            foreach (var item in AllItems) item.IsSelected = false;
        }

        [RelayCommand]
        private void ToggleGroup(CleanupGroupViewModel group)
        {
            if (group != null) group.IsExpanded = !group.IsExpanded;
        }

        [RelayCommand]
        private void CollapseAll()
        {
            SetAllGroupsExpanded(false);
        }

        [RelayCommand]
        private void ExpandAll()
        {
            SetAllGroupsExpanded(true);
        }

        private void SetAllGroupsExpanded(bool isExpanded)
        {
            if (Groups.All(group => group.IsExpanded == isExpanded)) return;
            _changingExpansion = true;
            foreach (var group in Groups) group.IsExpanded = isExpanded;
            _changingExpansion = false;
            SaveExpansionState();
        }

        private void OnGroupPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CleanupGroupViewModel.IsExpanded) && !_changingExpansion)
                SaveExpansionState();
        }

        private void SaveExpansionState()
        {
            _settings.CollapsedCleanupGroups.Clear();
            _settings.CollapsedCleanupGroups.AddRange(Groups.Where(group => !group.IsExpanded).Select(group => group.Name));
            _store.Save(_settings);
        }
    }
}
