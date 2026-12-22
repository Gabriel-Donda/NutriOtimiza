using System;
using System.Globalization;
using System.IO;

namespace OtimizaPC.Core
{
    /// <summary>Log simples em arquivo diário (%LocalAppData%\NutriOtimiza\logs).</summary>
    public static class Log
    {
        private const int RetentionDays = 30;
        private const string DateFormat = "yyyy-MM-dd";
        private static readonly object Sync = new object();
        private static bool _purged;

        public static void Info(string message) => Write("INFO", message);

        public static void Warn(string message) => Write("WARN", message);

        public static void Error(string message, Exception ex = null) =>
            Write("ERRO", ex == null ? message : message + Environment.NewLine + ex);

        private static void Write(string level, string message)
        {
            try
            {
                var dir = Path.Combine(AppInfo.DataDirectory, "logs");
                var file = Path.Combine(dir, DateTime.Now.ToString(DateFormat, CultureInfo.InvariantCulture) + ".log");
                lock (Sync)
                {
                    Directory.CreateDirectory(dir);
                    if (!_purged)
                    {
                        _purged = true;
                        DeleteOlderThan(dir, DateTime.Today.AddDays(-RetentionDays));
                    }
                    File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
                }
            }
            catch
            {
                // Falha de log nunca deve derrubar o app
            }
        }

        /// <summary>Apaga os logs diários antigos; qualquer arquivo com outro nome é preservado.</summary>
        internal static void DeleteOlderThan(string directory, DateTime limit)
        {
            foreach (var file in Directory.GetFiles(directory, "*.log"))
            {
                if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), DateFormat, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date) || date >= limit) continue;
                try
                {
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Em uso ou sem permissão: tenta de novo na próxima abertura
                }
            }
        }
    }
}
