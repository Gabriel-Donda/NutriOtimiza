using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;

namespace OtimizaPC.Core.Security
{
    /// <summary>
    /// Decide se um caminho está fora do alcance de quem não é administrador.
    /// O app roda elevado: tudo que ele executa ou obedece precisa estar num lugar que só administradores alteram.
    /// </summary>
    public static class ProtectedPath
    {
        private static readonly SecurityIdentifier Administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        private static readonly SecurityIdentifier SystemAccount = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        private static readonly SecurityIdentifier TrustedInstaller =
            new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

        // Bits genéricos que podem aparecer sem tradução numa ACE (GENERIC_ALL e GENERIC_WRITE)
        private const FileSystemRights GenericWrite = (FileSystemRights)0x50000000;

        private const FileSystemRights TakeOver = FileSystemRights.Delete | FileSystemRights.ChangePermissions |
                                                  FileSystemRights.TakeOwnership | GenericWrite;

        /// <summary>Trocar o conteúdo do arquivo, ou plantar uma DLL ao lado dele.</summary>
        internal const FileSystemRights ChangeContent = TakeOver | FileSystemRights.WriteData | FileSystemRights.AppendData |
                                                        FileSystemRights.DeleteSubdirectoriesAndFiles;

        /// <summary>
        /// Nas pastas acima basta impedir que alguém troque a pasta de baixo.
        /// Criar itens novos ali é normal: a raiz C:\ permite isso a qualquer usuário.
        /// </summary>
        internal const FileSystemRights ReplaceChild = TakeOver | FileSystemRights.DeleteSubdirectoriesAndFiles;

        /// <summary>True só quando nem o arquivo nem as pastas acima podem ser trocados por um usuário comum.</summary>
        public static bool IsFileProtected(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return false;
                var file = Path.GetFullPath(path);
                // Pendrive e rede ficam fora: quem controla a mídia ou o servidor controla o arquivo
                if (new DriveInfo(Path.GetPathRoot(file)).DriveType != DriveType.Fixed) return false;
                if (!File.Exists(file) || IsReparsePoint(file) ||
                    CanBeChangedByOthers(File.GetAccessControl(file, Sections), ChangeContent)) return false;

                var rights = ChangeContent;
                for (var folder = Path.GetDirectoryName(file); folder != null; folder = Path.GetDirectoryName(folder))
                {
                    if (IsReparsePoint(folder) || CanBeChangedByOthers(Directory.GetAccessControl(folder, Sections), rights)) return false;
                    rights = ReplaceChild;
                }
                return true;
            }
            catch (Exception ex)
            {
                // Sem conseguir ler as permissões, não há como afirmar que o caminho é seguro
                Log.Warn($"Não foi possível verificar as permissões de '{path}': {ex.Message}");
                return false;
            }
        }

        private const AccessControlSections Sections = AccessControlSections.Owner | AccessControlSections.Access;

        private static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

        internal static bool CanBeChangedByOthers(FileSystemSecurity security, FileSystemRights rights) =>
            // O dono sempre pode reescrever as permissões
            !IsTrusted(security.GetOwner(typeof(SecurityIdentifier))) ||
            security.GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<FileSystemAccessRule>().Any(rule =>
                rule.AccessControlType == AccessControlType.Allow &&
                (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0 &&
                (rule.FileSystemRights & rights) != 0 && !IsTrusted(rule.IdentityReference));

        private static bool IsTrusted(IdentityReference sid) =>
            IsAdministratorsOrSystem(sid) || TrustedInstaller.Equals(sid);

        private static bool IsAdministratorsOrSystem(IdentityReference sid) =>
            Administrators.Equals(sid) || SystemAccount.Equals(sid);

        /// <summary>
        /// Confere uma pasta que só administradores e SYSTEM acessam, criando-a se for pedido.
        /// Devolve false se ela não existe; lança se existe com permissões que não são confiáveis
        /// (qualquer usuário pode criar pastas em ProgramData antes do app).
        /// </summary>
        public static bool CheckPrivateDirectory(string path, bool create)
        {
            if (!Directory.Exists(path))
            {
                if (!create) return false;

                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.SetOwner(Administrators);
                foreach (var sid in new[] { Administrators, SystemAccount })
                    security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                        AccessControlType.Allow));
                Directory.CreateDirectory(path, security);
            }

            if (IsReparsePoint(path)) throw new IOException($"A pasta '{path}' é um link e não pode ser usada.");
            var acl = Directory.GetAccessControl(path, Sections);
            if (!IsAdministratorsOrSystem(acl.GetOwner(typeof(SecurityIdentifier))) ||
                acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<FileSystemAccessRule>()
                    .Any(rule => rule.AccessControlType == AccessControlType.Allow && !IsAdministratorsOrSystem(rule.IdentityReference)))
                throw new SecurityException($"A pasta '{path}' tem permissões incompatíveis.");
            return true;
        }
    }
}
