using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using OtimizaPC.Tweaks;
using OtimizaPC.Tweaks.Registry;
using OtimizaPC.Tweaks.Startup;
using OtimizaPC.Tweaks.SystemTools;
using Xunit;

namespace OtimizaPC.Tests
{
    /// <summary>Testes numa chave isolada em HKCU\Software\OtimizaPC.Tests, removida ao final.</summary>
    public sealed class RegistryTweakTests : IDisposable
    {
        private const string TestRoot = @"Software\OtimizaPC.Tests";
        private readonly string _base = TestRoot + @"\" + Guid.NewGuid().ToString("N");
        private readonly string _undoFile = Path.Combine(Path.GetTempPath(), "OtimizaPC.Tests", Guid.NewGuid().ToString("N") + ".json");

        public void Dispose()
        {
            Registry.CurrentUser.DeleteSubKeyTree(_base, false);
            using (var root = Registry.CurrentUser.OpenSubKey(TestRoot))
            {
                if (root != null && root.SubKeyCount == 0 && root.ValueCount == 0)
                    Registry.CurrentUser.DeleteSubKey(TestRoot, false);
            }
            if (File.Exists(_undoFile)) File.Delete(_undoFile);
        }

        private RegistryTweak Tweak(params RegistryChange[] changes)
        {
            var tweak = new RegistryTweak("teste", "Teste", "Teste", TweakCategories.Interface);
            tweak.Changes.AddRange(changes);
            return tweak;
        }

        /// <summary>Mesmo fluxo do TweakService: prepara, salva em disco, aplica.</summary>
        private UndoRecord ApplyWithUndo(Tweak tweak)
        {
            var store = new UndoStore(_undoFile);
            var record = store.GetOrCreate(tweak.Id);
            tweak.Prepare(record);
            store.Save(record);
            tweak.Apply(record);
            return record;
        }

        private object Read(string path, string name)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(path))
                return key?.GetValue(name);
        }

        private void Write(string path, string name, object value, RegistryValueKind kind)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(path))
                key.SetValue(name, value, kind);
        }

        [Fact]
        public void Reverter_RestauraValorOriginal()
        {
            var path = _base + @"\Existente";
            Write(path, "Valor", 7, RegistryValueKind.DWord);
            var tweak = Tweak(RegistryChange.Dword(RegistryHive.CurrentUser, path, "Valor", 0, 1));

            var record = ApplyWithUndo(tweak);
            Assert.Equal(0, Read(path, "Valor"));
            Assert.Equal(TweakState.Applied, tweak.GetState());

            tweak.Revert(record);
            Assert.Equal(7, Read(path, "Valor")); // o original (7), não o padrão (1)
        }

        [Fact]
        public void Reverter_RemoveValorEChavesCriadas()
        {
            var created = _base + @"\Nova";
            var path = created + @"\Sub";
            var tweak = Tweak(RegistryChange.Dword(RegistryHive.CurrentUser, path, "Valor", 1));

            var record = ApplyWithUndo(tweak);
            Assert.Equal(1, Read(path, "Valor"));

            tweak.Revert(record);
            using (var key = Registry.CurrentUser.OpenSubKey(created))
                Assert.Null(key);
        }

        [Fact]
        public void Reverter_PreservaValoresDeOutrosProgramasNaChaveCriada()
        {
            var created = _base + @"\Politica";
            var tweak = Tweak(RegistryChange.Dword(RegistryHive.CurrentUser, created, "Nosso", 1));

            var record = ApplyWithUndo(tweak);
            Write(created, "DeOutroPrograma", "x", RegistryValueKind.String);

            tweak.Revert(record);
            Assert.Null(Read(created, "Nosso"));
            Assert.Equal("x", Read(created, "DeOutroPrograma"));
        }

        [Fact]
        public void Reaplicar_NaoPerdeOriginal()
        {
            var path = _base + @"\Reaplicar";
            Write(path, "Valor", "original", RegistryValueKind.String);
            var tweak = Tweak(RegistryChange.String(RegistryHive.CurrentUser, path, "Valor", "novo"));

            ApplyWithUndo(tweak);
            var record = ApplyWithUndo(tweak); // segunda aplicação não pode gravar "novo" como original

            tweak.Revert(record);
            Assert.Equal("original", Read(path, "Valor"));
        }

        [Fact]
        public void Reverter_SemRegistroUsaPadraoDoWindows()
        {
            var path = _base + @"\SemRegistro";
            var tweak = Tweak(
                RegistryChange.Dword(RegistryHive.CurrentUser, path, "ComPadrao", 0, 1),
                RegistryChange.Dword(RegistryHive.CurrentUser, path, "SemPadrao", 1));
            tweak.Apply(new UndoRecord("teste"));

            tweak.Revert(null);
            Assert.Equal(1, Read(path, "ComPadrao"));
            Assert.Null(Read(path, "SemPadrao"));
        }

        [Fact]
        public void Reverter_SemRegistroRemoveChaveDoMenuClassico()
        {
            var top = _base + @"\CLSID\{teste}";
            var tweak = Tweak(new RegistryChange(RegistryHive.CurrentUser, top + @"\InprocServer32", string.Empty, string.Empty, RegistryValueKind.String)
            {
                DefaultDeleteKey = top,
            });
            tweak.Apply(new UndoRecord("teste"));
            Assert.Equal(TweakState.Applied, tweak.GetState());

            tweak.Revert(null);
            using (var key = Registry.CurrentUser.OpenSubKey(top))
                Assert.Null(key);
        }

        [Fact]
        public void Estado_Parcial()
        {
            var path = _base + @"\Parcial";
            Write(path, "A", 1, RegistryValueKind.DWord);
            var tweak = Tweak(
                RegistryChange.Dword(RegistryHive.CurrentUser, path, "A", 1),
                RegistryChange.Dword(RegistryHive.CurrentUser, path, "B", 1));

            Assert.Equal(TweakState.Partial, tweak.GetState());
        }

        [Fact]
        public void UndoStore_PersisteTodosOsTiposEntreSessoes()
        {
            var path = _base + @"\Tipos";
            Write(path, "Bin", new byte[] { 1, 2, 3 }, RegistryValueKind.Binary);
            Write(path, "Multi", new[] { "a", "b" }, RegistryValueKind.MultiString);
            Write(path, "Q", 1234567890123L, RegistryValueKind.QWord);
            Write(path, "Exp", "%TEMP%\\x", RegistryValueKind.ExpandString);
            var tweak = Tweak(
                new RegistryChange(RegistryHive.CurrentUser, path, "Bin", new byte[] { 9 }, RegistryValueKind.Binary),
                new RegistryChange(RegistryHive.CurrentUser, path, "Multi", new[] { "z" }, RegistryValueKind.MultiString),
                new RegistryChange(RegistryHive.CurrentUser, path, "Q", 0L, RegistryValueKind.QWord),
                RegistryChange.String(RegistryHive.CurrentUser, path, "Exp", "x"));

            ApplyWithUndo(tweak);

            // Nova instância: simula reabrir o app
            var reloaded = new UndoStore(_undoFile).Get("teste");
            tweak.Revert(reloaded);

            Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])Read(path, "Bin"));
            Assert.Equal(new[] { "a", "b" }, (string[])Read(path, "Multi"));
            Assert.Equal(1234567890123L, Read(path, "Q"));
            using (var key = Registry.CurrentUser.OpenSubKey(path))
            {
                Assert.Equal(RegistryValueKind.ExpandString, key.GetValueKind("Exp"));
                Assert.Equal("%TEMP%\\x", key.GetValue("Exp", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
            }
        }

        [Fact]
        public void PrioridadeDeJogos_GravaApenasCategoriaDeAgendamento()
        {
            var tweak = TweakCatalog.CreateGamePriority();

            var change = Assert.Single(tweak.Changes);
            Assert.Equal(RegistryHive.LocalMachine, change.Hive);
            Assert.Equal(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", change.Path);
            Assert.Equal("Scheduling Category", change.Name);
            Assert.Equal(RegistryValueKind.String, change.Kind);
            Assert.Equal("High", change.Value);
        }

        [Theory]
        [InlineData("Normal")]
        [InlineData(null)]
        public void PrioridadeDeJogos_ReverterRestauraSnapshotLegado(string originalSfio)
        {
            var path = _base + @"\Games";
            var catalogTweak = TweakCatalog.CreateGamePriority();
            var current = new RegistryTweak(catalogTweak.Id, catalogTweak.Name, catalogTweak.Description, catalogTweak.Category);
            // Usa a definição do catálogo em uma chave de teste sem elevação.
            foreach (var change in catalogTweak.Changes)
                current.Changes.Add(new RegistryChange(RegistryHive.CurrentUser, path, change.Name, change.Value, change.Kind, change.DefaultValue));
            foreach (var change in catalogTweak.LegacyChanges)
                current.LegacyChanges.Add(new RegistryChange(RegistryHive.CurrentUser, path, change.Name, change.Value, change.Kind, change.DefaultValue));

            var legacy = new RegistryTweak("game-priority", current.Name, current.Description, current.Category);
            legacy.Changes.Add(RegistryChange.Dword(RegistryHive.CurrentUser, path, "Priority", 6, 2));
            legacy.Changes.Add(RegistryChange.String(RegistryHive.CurrentUser, path, "Scheduling Category", "High", "Medium"));
            legacy.Changes.Add(RegistryChange.String(RegistryHive.CurrentUser, path, "SFIO Priority", "High", "Normal"));

            Write(path, "Priority", 4, RegistryValueKind.DWord);
            Write(path, "Scheduling Category", "Low", RegistryValueKind.String);
            if (originalSfio != null)
                Write(path, "SFIO Priority", originalSfio, RegistryValueKind.String);

            ApplyWithUndo(legacy);
            Assert.Equal(TweakState.Applied, current.GetState());
            var reloaded = new UndoStore(_undoFile).Get(current.Id);
            Assert.NotNull(reloaded);

            current.Revert(reloaded);

            Assert.Equal(4, Read(path, "Priority"));
            Assert.Equal("Low", Read(path, "Scheduling Category"));
            Assert.Equal(originalSfio, Read(path, "SFIO Priority"));

            current.Apply(new UndoRecord(current.Id));

            Assert.Equal("High", Read(path, "Scheduling Category"));
            Assert.Equal(4, Read(path, "Priority"));
            Assert.Equal(originalSfio, Read(path, "SFIO Priority"));
        }

        [Fact]
        public void Reverter_IgnoraBackupDeValorNaoDeclarado()
        {
            var path = _base + @"\Declarado";
            var foreign = _base + @"\Alheio";
            Write(path, "Valor", 7, RegistryValueKind.DWord);
            var tweak = Tweak(RegistryChange.Dword(RegistryHive.CurrentUser, path, "Valor", 0, 1));
            ApplyWithUndo(tweak);

            // Simula um processo sem privilégios editando o arquivo de desfazer
            var store = new UndoStore(_undoFile);
            var record = store.Get("teste");
            record.Registry.Add(new RegistryBackup
            {
                Hive = "CurrentUser", Path = foreign, Name = "Injetado", Existed = true, Kind = "String", Data = "malicioso",
            });
            store.Save(record);

            tweak.Revert(new UndoStore(_undoFile).Get("teste"));

            Assert.Equal(7, Read(path, "Valor"));
            Assert.Null(Read(foreign, "Injetado"));
        }

        [Fact]
        public void Reverter_BackupAdulteradoVoltaAoPadraoDoWindows()
        {
            var path = _base + @"\Adulterado";
            Write(path, "Valor", 7, RegistryValueKind.DWord);
            var tweak = Tweak(RegistryChange.Dword(RegistryHive.CurrentUser, path, "Valor", 0, 1));
            var record = ApplyWithUndo(tweak);
            record.Registry[0].Kind = "Unknown";

            tweak.Revert(record);

            Assert.Equal(1, Read(path, "Valor")); // padrão do Windows, não o dado adulterado
        }

        [Theory]
        [InlineData("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c")]
        [InlineData("8C5E7FDA-E8BF-4A96-9A85-A6E23A8C635C", "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c")]
        [InlineData("4f7c0de1-0f1a-4c3b-9d4e-0f7a5e1a0001", "381b4222-f694-41f0-9685-ff5bb260df2e")] // a própria cópia do app
        [InlineData("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c /import C:\\x.pow", "381b4222-f694-41f0-9685-ff5bb260df2e")]
        [InlineData("", "381b4222-f694-41f0-9685-ff5bb260df2e")]
        [InlineData(null, "381b4222-f694-41f0-9685-ff5bb260df2e")]
        public void PlanoDeEnergia_ReverterSoAceitaGuidPuro(string stored, string expected)
        {
            var record = new UndoRecord("power-plan");
            if (stored != null) record.Extra["previousScheme"] = stored;
            Assert.Equal(expected, PowerPlanTweak.PreviousSchemeFor(record));
        }

        [Theory]
        [InlineData(@"Software\App", @"Software\App\Sub", true)]
        [InlineData(@"Software\App\Sub", @"Software\App\Sub", true)]
        [InlineData("Software", @"Software\App", false)]
        [InlineData(@"Software\Ap", @"Software\App", false)]
        [InlineData(@"Software\Outro", @"Software\App", false)]
        [InlineData(@"Software\App\", @"Software\App\Sub", false)]
        public void Reverter_ChaveCriadaPrecisaSerAncestralDoCaminho(string createdKey, string path, bool expected)
        {
            Assert.Equal(expected, RegistryTweak.IsValidCreatedKey(createdKey, path));
        }

        [Fact]
        public void Catalogo_IdsUnicosEItensValidos()
        {
            var all = TweakCatalog.Create();
            Assert.NotEmpty(all);
            Assert.Equal(all.Count, all.Select(t => t.Id).Distinct().Count());
            Assert.All(all, t =>
            {
                Assert.False(string.IsNullOrWhiteSpace(t.Name));
                Assert.False(string.IsNullOrWhiteSpace(t.Description));
                Assert.Contains(t.Category, TweakCategories.Order);
                if (t is RegistryTweak reg) Assert.NotEmpty(reg.Changes);
            });
        }

        [Theory]
        [InlineData("\"C:\\Program Files\\App\\app.exe\" --minimized", @"C:\Program Files\App\app.exe")]
        [InlineData(@"C:\Tools\tool.exe /background", @"C:\Tools\tool.exe")]
        [InlineData(@"C:\Program Files\Sem Aspas\prog.exe -x", @"C:\Program Files\Sem Aspas\prog.exe")]
        [InlineData("rundll32.exe shell32.dll,Control_RunDLL", "rundll32.exe")]
        public void Inicializacao_ExtraiExecutavel(string command, string expected)
        {
            Assert.Equal(expected, StartupManager.ExtractExecutable(command));
        }

        [Fact]
        public void Inicializacao_FormatoDoGerenciadorDeTarefas()
        {
            var enabled = StartupManager.ApprovedValue(true);
            var disabled = StartupManager.ApprovedValue(false);
            Assert.Equal(12, enabled.Length);
            Assert.Equal(2, enabled[0]);
            Assert.Equal(3, disabled[0]);
            Assert.NotEqual(0L, BitConverter.ToInt64(disabled, 4)); // data em que foi desativado
        }
    }
}
