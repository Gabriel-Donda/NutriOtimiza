using System;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace OtimizaPC.Core.Security
{
    /// <summary>
    /// Detecta quando o app foi elevado com a senha de outra conta. Nesse caso HKCU, %TEMP%, inicialização
    /// e apps da Store são os do administrador, e não os de quem usa o computador.
    /// </summary>
    public sealed class SessionUser
    {
        private SessionUser(string processUser, string sessionUser)
        {
            ProcessUserName = processUser;
            SessionUserName = sessionUser;
        }

        /// <summary>Conta que executa o app.</summary>
        public string ProcessUserName { get; }

        /// <summary>Conta conectada à sessão do Windows onde o app está aberto.</summary>
        public string SessionUserName { get; }

        /// <summary>As duas contas quando são diferentes; null quando são a mesma ou não foi possível comparar.</summary>
        public static SessionUser FindMismatch()
        {
            try
            {
                var name = Query(WtsUserName);
                if (string.IsNullOrEmpty(name)) return null;
                var domain = Query(WtsDomainName);

                using (var identity = WindowsIdentity.GetCurrent())
                    return Compare(identity.Name, identity.User?.Value, domain, name, FindSid(domain, name));
            }
            catch (Exception ex)
            {
                Log.Warn("Não foi possível identificar o usuário da sessão: " + ex.Message);
                return null;
            }
        }

        internal static SessionUser Compare(string processName, string processSid, string sessionDomain, string sessionName, string sessionSid)
        {
            // O SID decide; o nome só é usado quando o Windows não consegue traduzir a conta (ex.: domínio fora do ar)
            var same = processSid != null && sessionSid != null
                ? string.Equals(processSid, sessionSid, StringComparison.OrdinalIgnoreCase)
                : string.Equals(ShortName(processName), sessionName, StringComparison.OrdinalIgnoreCase);
            if (same) return null;

            var process = ShortName(processName);
            return string.Equals(process, sessionName, StringComparison.OrdinalIgnoreCase)
                ? new SessionUser(processName, string.IsNullOrEmpty(sessionDomain) ? sessionName : sessionDomain + "\\" + sessionName)
                : new SessionUser(process, sessionName);
        }

        private static string ShortName(string name) => name?.Substring(name.LastIndexOf('\\') + 1);

        private static string FindSid(string domain, string name)
        {
            try
            {
                var account = string.IsNullOrEmpty(domain) ? new NTAccount(name) : new NTAccount(domain, name);
                return account.Translate(typeof(SecurityIdentifier)).Value;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private const int WtsUserName = 5;
        private const int WtsDomainName = 7;

        private static string Query(int info)
        {
            const int currentSession = -1;
            if (!WTSQuerySessionInformation(IntPtr.Zero, currentSession, info, out var buffer, out _)) return null;
            try
            {
                return Marshal.PtrToStringUni(buffer);
            }
            finally
            {
                WTSFreeMemory(buffer);
            }
        }

        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "WTSQuerySessionInformationW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int info, out IntPtr buffer, out int bytes);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr memory);
    }
}
