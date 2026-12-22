using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using OtimizaPC.Cleaning;
using OtimizaPC.Core;
using OtimizaPC.Core.Security;
using OtimizaPC.Tweaks;
using OtimizaPC.Tweaks.Apps;
using OtimizaPC.Tweaks.Uninstall;
using Xunit;

namespace OtimizaPC.Tests
{
    public class ProtectedDataTests
    {
        // Permissões reais do Windows em SDDL. BA = Administradores, SY = SYSTEM, BU = Usuários, AU = Usuários autenticados.
        [Theory]
        [InlineData("O:BAD:(A;ID;FA;;;SY)(A;ID;FA;;;BA)(A;ID;0x1200a9;;;BU)", false)] // arquivo em Arquivos de Programas
        [InlineData("O:BAD:(A;ID;FA;;;SY)(A;ID;FA;;;BA)(A;ID;0x1301bf;;;AU)", true)] // pasta criada na raiz C:\
        [InlineData("O:BAD:(A;;FA;;;BA)(A;;GW;;;BU)", true)] // direito genérico sem tradução
        [InlineData("O:BUD:(A;;FA;;;BA)", true)] // o dono pode reescrever as permissões
        [InlineData("O:BAD:(A;;FA;;;BA)(D;;FA;;;BU)", false)]
        public void DetectsFilesThatOthersCanReplace(string sddl, bool expected)
        {
            Assert.Equal(expected, ProtectedPath.CanBeChangedByOthers(Security(sddl), ProtectedPath.ChangeContent));
        }

        [Fact]
        public void DriveRootIsSafeAsAncestorButNotAsTheFolderOfTheProgram()
        {
            // C:\ deixa usuários criarem pastas (AD), e o Modify vale só para o que está dentro (IO)
            var root = Security("O:S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464" +
                                "D:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)(A;OICIIO;SDGXGWGR;;;AU)(A;;LC;;;AU)");

            Assert.False(ProtectedPath.CanBeChangedByOthers(root, ProtectedPath.ReplaceChild));
            Assert.True(ProtectedPath.CanBeChangedByOthers(root, ProtectedPath.ChangeContent));
        }

        [Fact]
        public void TempFileIsNotProtectedAndCannotBeScheduled()
        {
            var file = Path.GetTempFileName();
            try
            {
                Assert.False(ProtectedPath.IsFileProtected(file));
                Assert.Throws<UnsafeExecutableException>(() => ScheduledCleanup.Enable(file));
            }
            finally { File.Delete(file); }
            Assert.False(ProtectedPath.IsFileProtected(file));
            Assert.False(ProtectedPath.IsFileProtected(null));
        }

        [Fact]
        public void WindowsExecutableIsProtected()
        {
            // Permissões reais, da raiz da unidade até o arquivo: garante que a regra não recusa um lugar legítimo
            Assert.True(ProtectedPath.IsFileProtected(Path.Combine(Environment.SystemDirectory, "schtasks.exe")));
        }

        [Fact]
        public void ReadsTheExecutableFromTheTaskXml()
        {
            const string path = @"D:\Ferramentas & Cia\NutriOtimiza.exe";
            Assert.Equal(path, ScheduledCleanup.ReadCommand(ScheduledCleanup.BuildTaskXml(path, DateTime.Now)));
        }

        [Theory]
        [InlineData(@"PC\ana", "S-1", "PC", "ana", "S-1", true)]
        [InlineData(@"PC\admin", "S-2", "PC", "ana", "S-1", false)]
        [InlineData(@"PC\ana", "S-2", "EMPRESA", "ana", "S-1", false)]
        [InlineData(@"EMPRESA\Ana", "S-1", "EMPRESA", "ana", null, true)]
        [InlineData(@"PC\admin", "S-2", "EMPRESA", "ana", null, false)]
        public void ComparesTheElevatedAccountWithTheSessionAccount(string process, string processSid, string domain, string name, string sid, bool same)
        {
            Assert.Equal(same, SessionUser.Compare(process, processSid, domain, name, sid) == null);
        }

        [Fact]
        public void SameNameInDifferentDomainsKeepsTheDomainInTheWarning()
        {
            var mismatch = SessionUser.Compare(@"PC\ana", "S-2", "EMPRESA", "ana", "S-1");
            Assert.Equal(@"PC\ana", mismatch.ProcessUserName);
            Assert.Equal(@"EMPRESA\ana", mismatch.SessionUserName);
        }

        [Fact]
        public void UndoIsImportedOnceFromTheUserFolder()
        {
            WithFolder(folder =>
            {
                var legacy = Path.Combine(folder, "antigo.json");
                var current = Path.Combine(folder, "novo", "tweaks-undo.json");
                new UndoStore(legacy).Save(new UndoRecord("a"));

                Assert.NotNull(new UndoStore(current, legacy).Get("a"));

                new UndoStore(legacy).Save(new UndoRecord("plantado"));
                var reloaded = new UndoStore(current, legacy);
                Assert.NotNull(reloaded.Get("a"));
                Assert.Null(reloaded.Get("plantado"));
            });
        }

        [Fact]
        public void UndoFilePlantedAfterTheFirstRunIsIgnored()
        {
            WithFolder(folder =>
            {
                var legacy = Path.Combine(folder, "antigo.json");
                var current = Path.Combine(folder, "novo", "tweaks-undo.json");
                Assert.Null(new UndoStore(current, legacy).Get("a"));

                new UndoStore(legacy).Save(new UndoRecord("a"));
                Assert.Null(new UndoStore(current, legacy).Get("a"));
            });
        }

        [Fact]
        public void AppLocationMustBeBelowATrustedRoot()
        {
            var root = Path.Combine(Path.GetTempPath(), "WindowsApps");
            Assert.True(AppxService.IsBelowAny(Path.Combine(root, "App_1.0"), new[] { root }));
            Assert.False(AppxService.IsBelowAny(root + "Falso", new[] { root }));
            Assert.False(AppxService.IsBelowAny(Path.Combine(root, "..", "App"), new[] { root }));
            Assert.False(AppxService.IsBelowAny(null, new[] { root }));
        }

        [Fact]
        public void ReinstallDoesNotRegisterAnUntrustedLocation()
        {
            WithFolder(folder =>
            {
                var scripts = new List<string>();
                string opened = null;
                var service = new AppxService(Path.Combine(folder, "removed.json"),
                    script => { scripts.Add(script); return new PowerShellResult(); }, _ => true, uri => opened = uri);

                var result = service.ReinstallDetailed(new RemovedApp { Name = "Test.App", PackageFamilyName = "Test_family", InstallLocation = folder });

                Assert.Equal(ReinstallOutcome.OpenedStore, result.Outcome);
                Assert.Empty(scripts);
                Assert.Contains("Test_family", opened);
            });
        }

        [Fact]
        public void DeletesOnlyOldDailyLogs()
        {
            WithFolder(folder =>
            {
                foreach (var name in new[] { "2026-01-01.log", "2026-03-01.log", "anotacoes.log", "2026-01-01.txt" })
                    File.WriteAllText(Path.Combine(folder, name), "x");

                Log.DeleteOlderThan(folder, new DateTime(2026, 3, 1));

                Assert.False(File.Exists(Path.Combine(folder, "2026-01-01.log")));
                Assert.Equal(3, Directory.GetFiles(folder).Length);
            });
        }

        [Fact]
        public void ReadsFoldersInUseFromLocationIconAndUninstaller()
        {
            var values = new Dictionary<string, object>
            {
                ["InstallLocation"] = "\"C:\\Program Files\\HP\\Scan\"",
                ["DisplayIcon"] = @"C:\Program Files\HP\Print\print.exe,0",
                ["UninstallString"] = "\"C:\\Program Files\\HP\\Setup\\remove.exe\" /x",
            };

            Assert.Equal(new[] { @"C:\Program Files\HP\Scan", @"C:\Program Files\HP\Print", @"C:\Program Files\HP\Setup" },
                InstalledProgramService.PathsOf(values, _ => true));
            // Um registro quebrado, que aponta para arquivos que não existem mais, não segura a pasta
            Assert.Equal(new[] { @"C:\Program Files\HP\Scan" }, InstalledProgramService.PathsOf(values, _ => false));
            Assert.Empty(InstalledProgramService.PathsOf(new Dictionary<string, object>(), _ => true));
        }

        private static FileSystemSecurity Security(string sddl)
        {
            var security = new DirectorySecurity();
            security.SetSecurityDescriptorSddlForm(sddl);
            return security;
        }

        private static void WithFolder(Action<string> test)
        {
            var folder = Path.Combine(Path.GetTempPath(), "OtimizaPC-Tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try { test(folder); }
            finally { Directory.Delete(folder, true); }
        }
    }
}
