using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Principal;
using OtimizaPC.Core;
using OtimizaPC.Core.Security;

namespace OtimizaPC.Tweaks
{
    /// <summary>Valor original de um item do registro antes de ser alterado.</summary>
    [DataContract]
    public sealed class RegistryBackup
    {
        [DataMember] public string Hive { get; set; }

        [DataMember] public string Path { get; set; }

        [DataMember] public string Name { get; set; }

        [DataMember] public bool Existed { get; set; }

        [DataMember] public string Kind { get; set; }

        [DataMember] public string Data { get; set; }

        /// <summary>Chave mais alta criada pelo app (não existia antes); removida inteira ao reverter.</summary>
        [DataMember] public string CreatedKey { get; set; }
    }

    [DataContract]
    public sealed class UndoRecord
    {
        public UndoRecord(string tweakId)
        {
            TweakId = tweakId;
        }

        [DataMember] public string TweakId { get; set; }

        [DataMember] public DateTime? AppliedAt { get; set; }

        [DataMember] public List<RegistryBackup> Registry { get; set; } = new List<RegistryBackup>();

        [DataMember] public Dictionary<string, string> Extra { get; set; } = new Dictionary<string, string>();

        public bool HasRegistryBackup(string hive, string path, string name) =>
            Registry.Any(b => b.Hive == hive
                              && string.Equals(b.Path, path, StringComparison.OrdinalIgnoreCase)
                              && string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Arquivo JSON com o estado original de cada otimização aplicada.</summary>
    public sealed class UndoStore
    {
        private readonly object _sync = new object();
        private readonly string _filePath;
        private readonly string _legacyPath;
        private Dictionary<string, UndoRecord> _records;

        public UndoStore(string filePath = null)
        {
            if (filePath != null)
            {
                _filePath = filePath;
                return;
            }

            _legacyPath = Path.Combine(AppInfo.DataDirectory, FileName);
            _filePath = ProtectedFile() ?? _legacyPath;
        }

        internal UndoStore(string filePath, string legacyPath)
        {
            _filePath = filePath;
            _legacyPath = legacyPath;
        }

        private const string FileName = "tweaks-undo.json";

        /// <summary>
        /// Arquivo em %ProgramData%, que só administradores alteram. Um por conta, porque parte das otimizações é por usuário.
        /// Null quando não dá para usar a pasta: o app volta ao local antigo, e a validação ao reverter continua valendo.
        /// </summary>
        private static string ProtectedFile()
        {
            if (!AppInfo.IsAdministrator) return null;
            try
            {
                string sid;
                using (var user = WindowsIdentity.GetCurrent()) sid = user.User.Value;

                var folder = AppInfo.ProtectedDataDirectory;
                ProtectedPath.CheckPrivateDirectory(folder, create: true);
                foreach (var name in new[] { "Undo", sid })
                {
                    folder = Path.Combine(folder, name);
                    ProtectedPath.CheckPrivateDirectory(folder, create: true);
                }
                return Path.Combine(folder, FileName);
            }
            catch (Exception ex)
            {
                Log.Error("Pasta protegida indisponível; o registro de desfazer fica na pasta do usuário", ex);
                return null;
            }
        }

        public UndoRecord Get(string tweakId)
        {
            lock (_sync)
                return Load().TryGetValue(tweakId, out var record) ? record : null;
        }

        public UndoRecord GetOrCreate(string tweakId)
        {
            lock (_sync)
            {
                var records = Load();
                if (!records.TryGetValue(tweakId, out var record))
                {
                    record = new UndoRecord(tweakId);
                    records[tweakId] = record;
                }
                return record;
            }
        }

        public void Save(UndoRecord record)
        {
            lock (_sync)
            {
                Load()[record.TweakId] = record;
                Persist();
            }
        }

        public void Remove(string tweakId)
        {
            lock (_sync)
            {
                if (Load().Remove(tweakId)) Persist();
            }
        }

        private Dictionary<string, UndoRecord> Load()
        {
            if (_records != null) return _records;
            _records = new Dictionary<string, UndoRecord>(StringComparer.OrdinalIgnoreCase);
            var source = _filePath;
            var migrating = _legacyPath != null && !File.Exists(_filePath) &&
                            !string.Equals(_filePath, _legacyPath, StringComparison.OrdinalIgnoreCase);
            if (migrating) source = _legacyPath;

            var read = !File.Exists(source) || Read(source);
            if (migrating && read)
            {
                // Grava mesmo vazio: a partir daqui o arquivo antigo, que o usuário pode alterar, não é mais lido
                try
                {
                    Persist();
                }
                catch (Exception ex)
                {
                    Log.Error("Falha ao migrar o registro de desfazer", ex);
                }
            }
            return _records;
        }

        /// <summary>False quando o arquivo está inacessível agora, mas pode ser lido na próxima abertura.</summary>
        private bool Read(string source)
        {
            try
            {
                using (var stream = File.OpenRead(source))
                {
                    var list = (List<UndoRecord>)Serializer().ReadObject(stream);
                    foreach (var record in list) _records[record.TweakId] = record;
                }
                return true;
            }
            catch (Exception ex)
            {
                // Arquivo corrompido: preserva uma cópia para análise e começa do zero
                Log.Error("Registro de desfazer ilegível; uma cópia foi preservada", ex);
                try
                {
                    File.Copy(source, source + ".corrompido-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true);
                }
                catch
                {
                    // Melhor esforço
                }
                return !(ex is IOException || ex is UnauthorizedAccessException);
            }
        }

        private void Persist()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath));
            var temp = _filePath + ".tmp";
            using (var stream = File.Create(temp))
                Serializer().WriteObject(stream, _records.Values.ToList());

            // Troca atômica: um travamento no meio da gravação não corrompe o arquivo existente
            if (File.Exists(_filePath)) File.Replace(temp, _filePath, null);
            else File.Move(temp, _filePath);
        }

        private static DataContractJsonSerializer Serializer() =>
            new DataContractJsonSerializer(typeof(List<UndoRecord>), new DataContractJsonSerializerSettings
            {
                UseSimpleDictionaryFormat = true,
                DateTimeFormat = new DateTimeFormat("o"),
            });
    }
}
