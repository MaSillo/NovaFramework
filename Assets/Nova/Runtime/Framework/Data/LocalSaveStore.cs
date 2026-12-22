using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Cysharp.Threading.Tasks;
using Nova.Framework.Assets;
using UnityEngine;

namespace Nova.Framework.Data
{
    /// <summary>小型本地快照，进程内串行写入。同目录提交，仅保留最近一份有效主档作为备份。</summary>
    public sealed class LocalSaveStore : ISaveStore
    {
        [Serializable]
        private sealed class Envelope
        {
            public int format;
            public int version;
            public string payload;
            public string sha256;
        }

        private enum FileState { Missing, Corrupt, Valid }

        private const int Format = 1;
        private static readonly object Gate = new object();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly string _root;

        public LocalSaveStore() : this(DefaultRoot()) { }

        /// <summary>在 Save 后立即等待本次 WebGL 存储提交。重试只同步已有数据，不重新执行业务写入。</summary>
        public static UniTask WaitForSaveAsync(bool retry = false)
        {
            if (retry) WebGlPersistentStorageSync.RequestFlush();
            return WebGlPersistentStorageSync.WaitForSaveAsync();
        }

        public LocalSaveStore(string rootDirectory)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory)) throw new ArgumentException(nameof(rootDirectory));
            _root = Path.GetFullPath(rootDirectory);
        }

        private static string DefaultRoot()
        {
            var root = Application.persistentDataPath;
            if (string.IsNullOrWhiteSpace(root)) throw new NotSupportedException("No persistent data directory.");
            return Path.Combine(root, "Nova", "Saves");
        }

        public SaveLoadResult<T> Load<T>(string account, string slot, SaveSchema<T> schema) where T : class
        {
            if (schema == null) throw new ArgumentNullException(nameof(schema));
            var key = Key(account, slot);
            lock (Gate)
                return Read(Path.Combine(_root, key + ".json"), key, schema, out _);
        }

        public void Save<T>(string account, string slot, SaveSchema<T> schema, T value) where T : class
        {
            if (schema == null) throw new ArgumentNullException(nameof(schema));
            var key = Key(account, slot);
            var path = Path.Combine(_root, key + ".json");
            lock (Gate)
            {
                // Never overwrite a newer, unreadable or unmigratable save, even if the caller skipped Load.
                var prior = Read(path, key, schema, out var hasPrimary);
                var envelope = new Envelope { format = Format, version = schema.Version, payload = schema.Encode(value) };
                envelope.sha256 = Digest(key, envelope);
                var bytes = Utf8.GetBytes(JsonUtility.ToJson(envelope));

                Directory.CreateDirectory(_root);
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush(true);
                    }

                    // If the primary was corrupt, keep the known-good backup instead of rotating bad bytes into it.
                    if (hasPrimary)
                        File.Replace(temp, path, prior.FromBackup ? null : path + ".bak");
                    else
                        File.Move(temp, path);
                }
                finally
                {
                    try { File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }

                // Save remains synchronous for existing callers. On WebGL this also
                // requests the browser-side IDBFS commit without blocking the main thread.
                WebGlPersistentStorageSync.RequestFlush();
            }
        }

        private static SaveLoadResult<T> Read<T>(string path, string key, SaveSchema<T> schema,
            out bool hasPrimary) where T : class
        {
            var primary = TryRead(path, key, out var envelope);
            hasPrimary = primary != FileState.Missing;
            var fromBackup = primary != FileState.Valid;
            if (fromBackup)
            {
                var backup = TryRead(path + ".bak", key, out envelope);
                if (!hasPrimary && backup == FileState.Missing) return default;
                if (backup != FileState.Valid)
                    throw new InvalidDataException("No intact save or backup exists for this slot.");
            }

            // A migration error is not file damage. Never silently roll back to an older save.
            var value = schema.Decode(envelope.version, envelope.payload);
            return new SaveLoadResult<T>(value, envelope.version, fromBackup);
        }

        private static FileState TryRead(string path, string key, out Envelope envelope)
        {
            envelope = null;
            string json;
            try { json = File.ReadAllText(path, Utf8); }
            catch (FileNotFoundException) { return FileState.Missing; }
            catch (DirectoryNotFoundException) { return FileState.Missing; }
            catch (DecoderFallbackException) { return FileState.Corrupt; }

            try { envelope = JsonUtility.FromJson<Envelope>(json); }
            catch (ArgumentException) { return FileState.Corrupt; }
            if (envelope == null || envelope.format < 1) return FileState.Corrupt;
            if (envelope.format > Format) throw new NotSupportedException($"Unknown save format {envelope.format}.");
            if (envelope.version < 1 || string.IsNullOrEmpty(envelope.payload) ||
                !string.Equals(Digest(key, envelope), envelope.sha256, StringComparison.Ordinal))
                return FileState.Corrupt;
            return FileState.Valid;
        }

        private static string Key(string account, string slot)
        {
            if (string.IsNullOrWhiteSpace(account)) throw new ArgumentException(nameof(account));
            if (string.IsNullOrWhiteSpace(slot)) throw new ArgumentException(nameof(slot));
            // Length framing keeps ("a:b", "c") distinct from ("a", "b:c"). No identifier becomes a path segment.
            return Hash(FormattableString.Invariant($"{account.Length}:{account}{slot}"));
        }

        // Detects accidental damage and slot mixups, not deliberate modification.
        private static string Digest(string key, Envelope envelope) =>
            Hash(FormattableString.Invariant($"{key}:{envelope.format}:{envelope.version}:{envelope.payload}"));

        private static string Hash(string text)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Utf8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
        }
    }
}
