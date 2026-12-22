using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Nova.Framework.Data
{
    /// <summary>按账号和槽位读写业务快照。Load 不会回写，只有 Save 显式提交。</summary>
    public interface ISaveStore
    {
        SaveLoadResult<T> Load<T>(string account, string slot, SaveSchema<T> schema) where T : class;
        void Save<T>(string account, string slot, SaveSchema<T> schema, T value) where T : class;
    }

    public readonly struct SaveLoadResult<T> where T : class
    {
        public bool Found => SourceVersion > 0;
        public T Value { get; }
        public bool FromBackup { get; }

        /// <summary>迁移前的文件版本。主档和备份都不存在时为 0。</summary>
        public int SourceVersion { get; }

        internal SaveLoadResult(T value, int sourceVersion, bool fromBackup)
        {
            Value = value;
            SourceVersion = sourceVersion;
            FromBackup = fromBackup;
        }
    }

    /// <summary>使用 JsonUtility 可序列化的 DTO 和从 n 到 n+1 的纯函数定义存档格式。</summary>
    public sealed class SaveSchema<T> where T : class
    {
        private readonly Dictionary<int, Func<string, string>> _steps =
            new Dictionary<int, Func<string, string>>();
        private readonly Func<T, bool> _validate;

        public int Version { get; }

        public SaveSchema(int version, Func<T, bool> validate = null)
        {
            if (version < 1) throw new ArgumentOutOfRangeException(nameof(version));
            var type = typeof(T);
            if (!type.IsSerializable || type.IsAbstract || type == typeof(object) ||
                typeof(UnityEngine.Object).IsAssignableFrom(type) ||
                typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
                throw new ArgumentException("Use a serializable save DTO with fields.");
            Version = version;
            _validate = validate;
        }

        /// <summary>注册 sourceVersion → sourceVersion + 1。读档与保存前检查都可能调用。</summary>
        public SaveSchema<T> MigrateFrom(int sourceVersion, Func<string, string> migrate)
        {
            if (sourceVersion < 1 || sourceVersion >= Version)
                throw new ArgumentOutOfRangeException(nameof(sourceVersion));
            if (migrate == null) throw new ArgumentNullException(nameof(migrate));
            _steps.Add(sourceVersion, migrate);
            return this;
        }

        internal T Decode(int sourceVersion, string payload)
        {
            if (sourceVersion > Version)
                throw new NotSupportedException($"Save v{sourceVersion} requires a newer client (v{Version}).");

            for (var v = sourceVersion; v < Version; v++)
            {
                if (!_steps.TryGetValue(v, out var migrate))
                    throw new NotSupportedException($"Missing save migration v{v} -> v{v + 1}.");
                payload = migrate(payload);
                if (string.IsNullOrWhiteSpace(payload))
                    throw new InvalidDataException($"Save migration v{v} -> v{v + 1} returned no data.");
            }

            T value;
            try { value = JsonUtility.FromJson<T>(payload); }
            catch (ArgumentException ex) { throw new InvalidDataException("Invalid save payload.", ex); }
            if (value == null || (_validate != null && !_validate(value)))
                throw new InvalidDataException($"Save validation failed for v{Version}.");
            return value;
        }

        internal string Encode(T value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (value.GetType() != typeof(T)) throw new ArgumentException("Expected the exact save DTO type.", nameof(value));
            var payload = JsonUtility.ToJson(value);
            Decode(Version, payload); // Validate the persisted fields, including the effects of Unity serialization.
            return payload;
        }
    }
}
