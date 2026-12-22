using System;
using System.IO;
using System.Security.Principal;

namespace OtimizaPC.Core
{
    /// <summary>Informações gerais do aplicativo.</summary>
    public static class AppInfo
    {
        public const string Name = "NutriOtimiza";

        /// <summary>
        /// Repositório do GitHub com as versões publicadas ("dono/nome"), usado quando as configurações não indicam outro.
        /// Embutido no app para que as máquinas instaladas se atualizem sem nenhuma configuração.
        /// </summary>
        public const string DefaultUpdateRepository = "Gabriel-Donda/NutriOtimiza";

        public static string Version => typeof(AppInfo).Assembly.GetName().Version.ToString(3);

        /// <summary>Pasta de dados do app (%LocalAppData%\NutriOtimiza).</summary>
        public static string DataDirectory
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        /// <summary>
        /// Pasta para dados que o app obedece com privilégios elevados (%ProgramData%\NutriOtimiza).
        /// Só administradores gravam nela; veja <see cref="Security.ProtectedPath.CheckPrivateDirectory"/>.
        /// </summary>
        public static string ProtectedDataDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Name);

        public static bool IsAdministrator
        {
            get
            {
                try
                {
                    using (var identity = WindowsIdentity.GetCurrent())
                        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
                catch
                {
                    return false;
                }
            }
        }
    }
}
