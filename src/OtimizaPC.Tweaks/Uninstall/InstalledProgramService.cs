using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using Microsoft.Win32;

namespace OtimizaPC.Tweaks.Uninstall
{
    public sealed class InstalledProgramService
    {
        internal const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        private static readonly string[] ValueNames =
        {
            "DisplayName", "DisplayVersion", "Publisher", "InstallDate", "EstimatedSize",
            "InstallLocation", "DisplayIcon", "UninstallString", "QuietUninstallString",
            "SystemComponent", "ParentKeyName", "ReleaseType", "WindowsInstaller", "ProductCode"
        };

        public IReadOnlyList<InstalledProgram> ListInstalled()
        {
            var programs = new List<InstalledProgram>();
            foreach (var (hive, view) in Sources())
            {
                ReadEntries(hive, view, (name, values) =>
                {
                    var program = Parse(values, hive, view, name);
                    if (program != null) programs.Add(program);
                });
            }
            return Deduplicate(programs);
        }

        /// <summary>
        /// Pastas usadas por todos os outros programas registrados, inclusive componentes ocultos que não aparecem na lista.
        /// </summary>
        public IReadOnlyList<string> ListPathsInUse(InstalledProgram except)
        {
            var paths = new List<string>();
            foreach (var (hive, view) in Sources())
            {
                ReadEntries(hive, view, (name, values) =>
                {
                    if (hive == except.Hive && view == except.View &&
                        string.Equals(name, except.SubKeyName, StringComparison.OrdinalIgnoreCase)) return;
                    paths.AddRange(PathsOf(values, File.Exists));
                });
            }
            return paths;
        }

        internal static IEnumerable<string> PathsOf(IReadOnlyDictionary<string, object> values, Func<string, bool> fileExists)
        {
            var location = ReadText(values, "InstallLocation")?.Trim('"');
            if (!string.IsNullOrWhiteSpace(location)) yield return Environment.ExpandEnvironmentVariables(location);

            // Muitos programas não informam InstallLocation; o ícone e o desinstalador mostram onde eles estão
            var icon = ReadText(values, "DisplayIcon");
            var comma = icon?.LastIndexOf(',') ?? -1;
            if (comma > 0 && int.TryParse(icon.Substring(comma + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                icon = icon.Substring(0, comma);
            UninstallCommandParser.TryParse(ReadText(values, "UninstallString"), out var uninstaller, out _);

            foreach (var candidate in new[] { icon, uninstaller })
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                var file = Environment.ExpandEnvironmentVariables(candidate.Trim().Trim('"'));
                var separator = file.LastIndexOf('\\');
                if (separator > 0 && fileExists(file)) yield return file.Substring(0, separator);
            }
        }

        private static IEnumerable<(RegistryHive Hive, RegistryView View)> Sources()
        {
            if (Environment.Is64BitOperatingSystem) yield return (RegistryHive.LocalMachine, RegistryView.Registry64);
            yield return (RegistryHive.LocalMachine, RegistryView.Registry32);
            // O caminho em HKCU é compartilhado entre as visões nos sistemas suportados.
            yield return (RegistryHive.CurrentUser, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);
        }

        private static void ReadEntries(RegistryHive hive, RegistryView view, Action<string, IReadOnlyDictionary<string, object>> read)
        {
            try
            {
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var uninstall = root.OpenSubKey(UninstallPath, writable: false))
                {
                    if (uninstall == null) return;

                    foreach (var name in uninstall.GetSubKeyNames())
                    {
                        try
                        {
                            using (var key = uninstall.OpenSubKey(name, writable: false))
                            {
                                if (key == null) continue;

                                read(name, ValueNames.ToDictionary(valueName => valueName, valueName => key.GetValue(valueName)));
                            }
                        }
                        catch (Exception ex) when (IsRegistryAccessError(ex))
                        {
                            // Uma entrada inacessível não impede a leitura das demais.
                        }
                    }
                }
            }
            catch (Exception ex) when (IsRegistryAccessError(ex))
            {
                // Uma origem inacessível não impede a leitura das outras visões.
            }
        }

        private static bool IsRegistryAccessError(Exception ex) =>
            ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException;

        internal static InstalledProgram Parse(
            IReadOnlyDictionary<string, object> values, RegistryHive hive, RegistryView view, string subKeyName)
        {
            var name = ReadText(values, "DisplayName");
            var uninstallString = ReadText(values, "UninstallString");
            var releaseType = ReadText(values, "ReleaseType");
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(uninstallString) ||
                ReadText(values, "SystemComponent") == "1" || !string.IsNullOrEmpty(ReadText(values, "ParentKeyName")) ||
                (releaseType != null && (releaseType.IndexOf("Update", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         releaseType.IndexOf("Hotfix", StringComparison.OrdinalIgnoreCase) >= 0)))
                return null;

            return new InstalledProgram
            {
                DisplayName = name,
                DisplayVersion = ReadText(values, "DisplayVersion"),
                Publisher = ReadText(values, "Publisher"),
                InstallDate = DateTime.TryParseExact(ReadText(values, "InstallDate"), "yyyyMMdd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? (DateTime?)date : null,
                EstimatedSizeKb = long.TryParse(ReadText(values, "EstimatedSize"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var size) ? (long?)size : null,
                InstallLocation = ReadText(values, "InstallLocation"),
                DisplayIcon = ReadText(values, "DisplayIcon"),
                UninstallString = uninstallString,
                QuietUninstallString = ReadText(values, "QuietUninstallString"),
                Hive = hive,
                View = view,
                SubKeyName = subKeyName,
                IsMsi = ReadText(values, "WindowsInstaller") == "1" ||
                        Guid.TryParse(subKeyName, out _) || Guid.TryParse(ReadText(values, "ProductCode"), out _)
            };
        }

        internal static IReadOnlyList<InstalledProgram> Deduplicate(IEnumerable<InstalledProgram> programs)
        {
            var seen = new HashSet<(string Name, string Version, string Publisher)>();
            return programs.Where(program => seen.Add((
                program.DisplayName.ToUpperInvariant(),
                program.DisplayVersion?.ToUpperInvariant() ?? string.Empty,
                program.Publisher?.ToUpperInvariant() ?? string.Empty))).ToList();
        }

        private static string ReadText(IReadOnlyDictionary<string, object> values, string name)
        {
            values.TryGetValue(name, out var value);
            if (value is string text) return text.Trim();
            return value is int || value is long ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
        }
    }
}
