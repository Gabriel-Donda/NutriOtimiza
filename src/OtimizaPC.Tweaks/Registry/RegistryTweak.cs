using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;
using OtimizaPC.Core;

namespace OtimizaPC.Tweaks.Registry
{
    /// <summary>Otimização feita por um conjunto de valores no registro.</summary>
    public class RegistryTweak : Tweak
    {
        public RegistryTweak(string id, string name, string description, string category)
            : base(id, name, description, category)
        {
        }

        public List<RegistryChange> Changes { get; } = new List<RegistryChange>();

        /// <summary>
        /// Valores que versões anteriores desta otimização gravavam e que hoje ela não grava mais.
        /// Só servem para aceitar registros de desfazer antigos; nunca são aplicados.
        /// </summary>
        public List<RegistryChange> LegacyChanges { get; } = new List<RegistryChange>();

        public override bool RequiresAdmin => Changes.Any(c => c.Hive != RegistryHive.CurrentUser);

        public override TweakState GetState()
        {
            var current = Changes.Count(c =>
            {
                try
                {
                    return c.IsCurrent();
                }
                catch
                {
                    return false;
                }
            });
            if (current == Changes.Count) return TweakState.Applied;
            return current == 0 ? TweakState.NotApplied : TweakState.Partial;
        }

        public override void Prepare(UndoRecord record)
        {
            foreach (var change in Changes)
            {
                var hive = change.Hive.ToString();
                // Reaplicar não sobrescreve o original já guardado
                if (record.HasRegistryBackup(hive, change.Path, change.Name)) continue;

                var backup = new RegistryBackup
                {
                    Hive = hive,
                    Path = change.Path,
                    Name = change.Name,
                    CreatedKey = RegistryAccess.FirstMissingKey(change.Hive, change.Path),
                };

                using (var key = RegistryAccess.Open(change.Hive, change.Path, writable: false))
                {
                    var existing = key?.GetValue(change.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (existing != null)
                    {
                        var kind = key.GetValueKind(change.Name);
                        backup.Existed = true;
                        backup.Kind = kind.ToString();
                        backup.Data = RegistryChange.Serialize(existing, kind);
                    }
                }
                record.Registry.Add(backup);
            }
        }

        public override void Apply(UndoRecord record)
        {
            foreach (var change in Changes)
            {
                using (var root = RegistryAccess.BaseKey(change.Hive))
                using (var key = root.CreateSubKey(change.Path, writable: true))
                {
                    key.SetValue(change.Name, change.Value, change.Kind);
                }
            }
            AfterApply();
        }

        public override void Revert(UndoRecord record)
        {
            if (record?.Registry != null && record.Registry.Count > 0)
            {
                // O registro de desfazer fica numa pasta que o usuário pode alterar sem ser administrador.
                // Só restaura os valores que esta otimização declara; o resto é ignorado.
                var restored = new List<RegistryBackup>();
                // Ordem inversa: desfaz primeiro o que foi alterado por último
                foreach (var backup in Enumerable.Reverse(record.Registry))
                {
                    if (!TryValidateBackup(backup, out var hive, out var reason))
                    {
                        Log.Warn($"Registro de desfazer ignorado em '{Id}': {reason} ({backup?.Hive}\\{backup?.Path}\\{backup?.Name})");
                        continue;
                    }
                    Restore(hive, backup);
                    restored.Add(backup);
                }

                // Valores sem backup válido voltam ao padrão do Windows, como se não houvesse registro de desfazer
                foreach (var change in Changes.Where(c => !restored.Any(b => Matches(b, c))))
                    RestoreDefault(change);
            }
            else
            {
                foreach (var change in Changes)
                    RestoreDefault(change);
            }
            AfterRevert();
        }

        /// <summary>
        /// Aceita só backups de valores declarados em <see cref="Changes"/> ou <see cref="LegacyChanges"/>,
        /// com tipo e dados legíveis e chave criada dentro do próprio caminho.
        /// </summary>
        internal bool TryValidateBackup(RegistryBackup backup, out RegistryHive hive, out string reason)
        {
            hive = default(RegistryHive);
            reason = null;
            if (backup == null)
            {
                reason = "entrada vazia";
                return false;
            }

            var declared = Changes.Concat(LegacyChanges).FirstOrDefault(c => Matches(backup, c));
            if (declared == null)
            {
                reason = "valor não pertence a esta otimização";
                return false;
            }
            hive = declared.Hive;

            if (backup.Existed)
            {
                if (!Enum.TryParse(backup.Kind, ignoreCase: false, out RegistryValueKind kind) || !RestorableKinds.Contains(kind))
                {
                    reason = "tipo de valor inválido";
                    return false;
                }
                try
                {
                    if (backup.Data == null) throw new FormatException();
                    RegistryChange.Deserialize(backup.Data, kind);
                }
                catch (Exception ex) when (ex is FormatException || ex is OverflowException)
                {
                    reason = "dados ilegíveis";
                    return false;
                }
            }
            else if (!string.IsNullOrEmpty(backup.CreatedKey) && !IsValidCreatedKey(backup.CreatedKey, declared.Path))
            {
                reason = "chave criada fora do caminho do valor";
                return false;
            }

            return true;
        }

        private static readonly RegistryValueKind[] RestorableKinds =
        {
            RegistryValueKind.String, RegistryValueKind.ExpandString, RegistryValueKind.DWord,
            RegistryValueKind.QWord, RegistryValueKind.Binary, RegistryValueKind.MultiString,
        };

        private static bool Matches(RegistryBackup backup, RegistryChange change) =>
            backup != null
            && string.Equals(backup.Hive, change.Hive.ToString(), StringComparison.Ordinal)
            && string.Equals(backup.Path, change.Path, StringComparison.OrdinalIgnoreCase)
            && string.Equals(backup.Name ?? string.Empty, change.Name, StringComparison.OrdinalIgnoreCase);

        /// <summary>A chave criada é o próprio caminho ou um ancestral dele com pelo menos dois níveis (nunca "SOFTWARE").</summary>
        internal static bool IsValidCreatedKey(string createdKey, string path) =>
            createdKey.IndexOf('\\') > 0
            && !createdKey.EndsWith("\\", StringComparison.Ordinal)
            && IsSameOrBelow(path, createdKey);

        private static bool IsSameOrBelow(string path, string key) =>
            string.Equals(path, key, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase);

        /// <summary>Ação extra após aplicar (ex.: parar um serviço).</summary>
        protected virtual void AfterApply()
        {
        }

        protected virtual void AfterRevert()
        {
        }

        private static void Restore(RegistryHive hive, RegistryBackup backup)
        {
            using (var root = RegistryAccess.BaseKey(hive))
            {
                if (backup.Existed)
                {
                    using (var key = root.OpenSubKey(backup.Path, writable: true))
                    {
                        if (key == null) return;
                        var kind = (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), backup.Kind);
                        key.SetValue(backup.Name, RegistryChange.Deserialize(backup.Data, kind), kind);
                    }
                    return;
                }

                // O valor não existia: remove e, se o app criou chaves para ele, apaga as que ficaram vazias
                DeleteValueAndPrune(root, backup.Path, backup.Name ?? string.Empty, backup.CreatedKey);
            }
        }

        private static void RestoreDefault(RegistryChange change)
        {
            using (var root = RegistryAccess.BaseKey(change.Hive))
            {
                if (change.DefaultValue != null)
                {
                    using (var key = root.OpenSubKey(change.Path, writable: true))
                        key?.SetValue(change.Name, change.DefaultValue, change.Kind);
                }
                else
                {
                    DeleteValueAndPrune(root, change.Path, change.Name, change.DefaultDeleteKey);
                }
            }
            Log.Info($"Revertido para o padrão do Windows (sem registro de desfazer): {change}");
        }

        /// <summary>
        /// Remove o valor e depois as chaves vazias, subindo até <paramref name="topKey"/> (inclusive).
        /// Nunca apaga uma chave que ainda tenha valores ou subchaves de outro programa.
        /// </summary>
        internal static void DeleteValueAndPrune(RegistryKey root, string path, string name, string topKey)
        {
            using (var key = root.OpenSubKey(path, writable: true))
            {
                if (key == null) return;
                key.DeleteValue(name, throwOnMissingValue: false);
            }

            if (string.IsNullOrEmpty(topKey) || !IsSameOrBelow(path, topKey)) return;

            var current = path;
            while (current.Length >= topKey.Length)
            {
                using (var key = root.OpenSubKey(current))
                {
                    if (key == null || key.ValueCount > 0 || key.SubKeyCount > 0) return;
                }
                root.DeleteSubKey(current, throwOnMissingSubKey: false);

                var separator = current.LastIndexOf('\\');
                if (separator < 0) return;
                current = current.Substring(0, separator);
            }
        }
    }
}
