using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OtimizaPC.App.Services;
using OtimizaPC.App.ViewModels;
using OtimizaPC.Cleaning;
using OtimizaPC.Core;
using OtimizaPC.Core.Settings;
using OtimizaPC.Core.Updates;
using OtimizaPC.Hardware;
using OtimizaPC.Hardware.Sensors;
using OtimizaPC.Tweaks.Uninstall;

namespace OtimizaPC.App
{
    public partial class App : Application
    {
        private SensorService _sensors;
        private MainViewModel _viewModel;

        private const string InstanceMutexName = @"Local\NutriOtimiza.InstanciaUnica";
        private Mutex _instanceMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            RegisterExceptionHandlers();
            UpdateService.EnableModernTls();
            Log.Info($"Iniciando {AppInfo.Name} v{AppInfo.Version} — {Environment.OSVersion} — 64 bits: {Environment.Is64BitProcess} — admin: {AppInfo.IsAdministrator}");

            // Modo oculto: instala o driver PawnIO durante o setup (chamado pelo Inno Setup)
            const string InstallPawnIoArg = "/install-pawnio";
            if (e.Args.Contains(InstallPawnIoArg))
            {
                RunInstallPawnIo();
                return;
            }

            // Modo sem interface, chamado pela tarefa agendada
            if (e.Args.Contains(AutoCleanup.Argument))
            {
                RunAutoCleanup();
                return;
            }

            // Modo oculto, chamado pelo desinstalador do app quando o usuário aceita apagar a quarentena
            if (e.Args.Contains("/apagar-quarentena"))
            {
                CleanQuarantine(quarantine => quarantine.DeleteAll());
                Shutdown();
                return;
            }

            if (!AcquireSingleInstance())
            {
                Shutdown();
                return;
            }

            var settings = new SettingsStore();
            // O tema é aplicado antes de criar a janela: nenhum frame visível usa o tema padrão.
            var appSettings = settings.Current;
            ThemeService.Apply(appSettings.Theme);
            MotionService.Initialize(appSettings.AnimationsEnabled, appSettings.ForceAnimations);

            _sensors = new SensorService();
            _ = _sensors.StartAsync();

            _viewModel = new MainViewModel(
                _sensors,
                new HardwareInfoService(_sensors),
                new HealthService(_sensors),
                new DialogService(),
                settings);

            MainWindow = new MainWindow { DataContext = _viewModel };
            MainWindow.Show();
            _ = _viewModel.CheckForUpdatesOnStartupAsync();
            if (AppInfo.IsAdministrator) _ = Task.Run(() => CleanQuarantine(quarantine => quarantine.PurgeExpired()));
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // Instala a atualização já baixada, sem reabrir o app
            _viewModel?.Settings.InstallPendingOnExit();
            _sensors?.Dispose();
            _instanceMutex?.Dispose();
            Log.Info("Aplicativo encerrado.");
            base.OnExit(e);
        }

        private void RunAutoCleanup()
        {
            try
            {
                AutoCleanup.Run(CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log.Error("Falha na limpeza automática", ex);
            }
            CleanQuarantine(quarantine => quarantine.PurgeExpired());
            Shutdown();
        }

        private static void CleanQuarantine(Action<UninstallQuarantine> clean)
        {
            try
            {
                clean(new UninstallQuarantine(new LeftoverScanner()));
            }
            catch (Exception ex)
            {
                Log.Error("Falha ao limpar a quarentena do desinstalador", ex);
            }
        }

        /// <summary>
        /// Instala o driver PawnIO sem interface (chamado pelo Inno Setup durante a instalação).
        /// Sai com código 0 em sucesso, código não-zero em falha.
        /// </summary>
        private void RunInstallPawnIo()
        {
            int exitCode = 0;
            try
            {
                Log.Info("Instalando PawnIO via argumento de linha de comando /install-pawnio");
                // InstallAsync já verifica IsInstalled internamente e retorna sem erro se já estiver instalado
                PawnIo.InstallAsync().GetAwaiter().GetResult();
                Log.Info("PawnIO instalado com sucesso (ou já presente).");
            }
            catch (Exception ex)
            {
                Log.Warn("Falha ao instalar PawnIO durante o setup: " + ex.Message);
                // Falha silenciosa: o fluxo de runtime em SensorSetupViewModel continua sendo o fallback
                exitCode = 1;
            }
            finally
            {
                Environment.Exit(exitCode);
            }
        }

        /// <summary>Se o app já estiver aberto, traz a janela existente para a frente em vez de abrir outra.</summary>
        private bool AcquireSingleInstance()
        {
            _instanceMutex = new Mutex(true, InstanceMutexName, out var created);
            if (created) return true;

            var current = Process.GetCurrentProcess();
            var other = Process.GetProcessesByName(current.ProcessName).FirstOrDefault(p => p.Id != current.Id && p.MainWindowHandle != IntPtr.Zero);
            if (other != null)
            {
                NativeMethods.ShowWindow(other.MainWindowHandle, NativeMethods.SwRestore);
                NativeMethods.SetForegroundWindow(other.MainWindowHandle);
            }
            _instanceMutex.Dispose();
            _instanceMutex = null;
            return false;
        }

        private static class NativeMethods
        {
            public const int SwRestore = 9;

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            public static extern bool ShowWindow(IntPtr handle, int command);

            [System.Runtime.InteropServices.DllImport("user32.dll")]
            public static extern bool SetForegroundWindow(IntPtr handle);
        }

        private void RegisterExceptionHandlers()
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                Log.Error("Exceção não tratada (AppDomain)", args.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log.Error("Exceção não observada em Task", args.Exception);
                args.SetObserved();
            };
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Error("Exceção não tratada na interface", e.Exception);
            MessageBox.Show(
                "Ocorreu um erro inesperado:\n\n" + e.Exception.Message + "\n\nDetalhes foram salvos no log.",
                AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}
