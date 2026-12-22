using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Nova.Core.Logging;
using UnityEngine;

namespace Nova.Framework.Data
{
    /// <summary>Canonicalizes the supported generated CSV key types for dictionary lookup.</summary>
    internal static class ConfigKeyNormalizer
    {
        public static object Normalize(object key, string parameterName)
        {
            if (key is string) return key;
            // Decimal is the canonical internal representation used to make signed and
            // unsigned integer values compare consistently after normalization.
            if (key is decimal) return key;
            if (key is sbyte || key is byte || key is short || key is ushort ||
                key is int || key is uint || key is long || key is ulong)
                return Convert.ToDecimal(key, CultureInfo.InvariantCulture);

            throw new ArgumentException(
                "Config keys must be strings or integral values from 8 to 64 bits.", parameterName);
        }
    }

    /// <summary>
    /// 强类型配置表。
    ///
    /// 设计要点：
    /// 1. 泛型 + id 选择器，访问即强类型，杜绝 table["xxx"] 字符串索引。
    /// 2. 默认保留重复索引并按源顺序访问，可按需要求索引唯一。
    /// 3. 数据源可替换：当前用 JSON（骨架阶段），接真实 CSV 只需换 Loader。
    /// </summary>
    public interface IConfigTableDescriptor
    {
        string TableName { get; }
        int Count { get; }
        Type RowType { get; }
    }

    public interface IConfigTable : IConfigTableDescriptor
    {
        bool Contains(int id);
    }

    public interface IConfigTable<T> : IConfigTable where T : class
    {
        T Get(int id);
        bool TryGet(int id, out T row);
        IReadOnlyList<T> All { get; }
    }

    public sealed class ConfigTable<T> : IConfigTable<T> where T : class
    {
        private readonly Dictionary<object, List<T>> _rows = new Dictionary<object, List<T>>();
        private readonly List<T> _ordered = new List<T>();
        private static readonly IReadOnlyList<T> EmptyRows = Array.Empty<T>();

        public ConfigTable(string tableName) => TableName = tableName;

        public string TableName { get; }

        public int Count => _ordered.Count;

        public Type RowType => typeof(T);

        public IReadOnlyList<T> All => _ordered;

        public bool Contains(int id) => ContainsByKey(id);

        /// <summary>Checks a string or integral config key without narrowing its source type.</summary>
        public bool ContainsByKey(object key) => _rows.ContainsKey(ConfigKeyNormalizer.Normalize(key, nameof(key)));

        public T Get(int id)
        {
            return GetByKey(id);
        }

        /// <summary>Gets the first row for a string or integral config key.</summary>
        public T GetByKey(object key)
        {
            var normalized = ConfigKeyNormalizer.Normalize(key, nameof(key));
            if (_rows.TryGetValue(normalized, out var rows) && rows.Count > 0) return rows[0];

            NovaLog.Error(LogChannel.Data, "config.row.missing",
                new[]
                {
                    new LogField("table", TableName),
                    new LogField("id", key),
                });

            throw new KeyNotFoundException($"{TableName}[{key}]");
        }

        /// <summary>Returns the first row with this id, preserving source order.</summary>
        public bool TryGet(int id, out T row)
        {
            return TryGetByKey(id, out row);
        }

        /// <summary>Looks up a string or integral config key without throwing when it is absent.</summary>
        public bool TryGetByKey(object key, out T row)
        {
            var normalized = ConfigKeyNormalizer.Normalize(key, nameof(key));
            if (_rows.TryGetValue(normalized, out var rows) && rows.Count > 0)
            {
                row = rows[0];
                return true;
            }
            row = null;
            return false;
        }

        /// <summary>Returns every row with this id in source order, or an empty list.</summary>
        public IReadOnlyList<T> LookupAll(int id)
        {
            return LookupAllByKey(id);
        }

        /// <summary>Returns all rows for a string or integral key in source order.</summary>
        public IReadOnlyList<T> LookupAllByKey(object key)
        {
            var normalized = ConfigKeyNormalizer.Normalize(key, nameof(key));
            return _rows.TryGetValue(normalized, out var rows) ? rows : EmptyRows;
        }

        /// <summary>Adds a row and preserves repeated ids in source order.</summary>
        public bool Add(int id, T row)
        {
            return AddByKey(id, row);
        }

        /// <summary>Adds a row using a string or integral generated key.</summary>
        public bool AddByKey(object key, T row)
        {
            if (row == null) return false;
            var normalized = ConfigKeyNormalizer.Normalize(key, nameof(key));

            if (!_rows.TryGetValue(normalized, out var rows))
            {
                rows = new List<T>();
                _rows.Add(normalized, rows);
            }

            rows.Add(row);
            _ordered.Add(row);
            return true;
        }

        /// <summary>Adds a row only when its id has no existing rows.</summary>
        public bool AddUnique(int id, T row)
        {
            return AddUniqueByKey(id, row);
        }

        /// <summary>Adds a row only if its string or integral key has no existing row.</summary>
        public bool AddUniqueByKey(object key, T row)
        {
            if (row == null) return false;
            var normalized = ConfigKeyNormalizer.Normalize(key, nameof(key));
            if (_rows.ContainsKey(normalized))
            {
                NovaLog.Error(LogChannel.Data, "config.row.duplicated",
                    new[]
                    {
                        new LogField("table", TableName),
                        new LogField("id", key),
                    });
                return false;
            }
            return AddByKey(key, row);
        }

        public void Clear()
        {
            _rows.Clear();
            _ordered.Clear();
        }
    }

    /// <summary>
    /// 配置表加载器。
    ///
    /// 当前实现：JSON（Unity JsonUtility，骨架阶段够用）。
    /// 接真实策划表时替换为 CSV 解析或二进制表，接口不变。
    /// </summary>
    public static class ConfigTableLoader
    {
        [Serializable]
        private sealed class Wrapper<T>
        {
            public T[] rows;
        }

        /// <summary>从 JSON 加载。JSON 形如 {"rows":[{...},{...}]}。</summary>
        public static ConfigTable<T> FromJson<T>(string tableName, string json, Func<T, int> idSelector)
            where T : class
        {
            var table = new ConfigTable<T>(tableName);

            if (string.IsNullOrEmpty(json))
            {
                NovaLog.Error(LogChannel.Data, "config.json.empty",
                    new[] { new LogField("table", tableName) });
                return table;
            }

            Wrapper<T> wrapper;
            try
            {
                wrapper = JsonUtility.FromJson<Wrapper<T>>(json);
            }
            catch (Exception ex)
            {
                NovaLog.Error(LogChannel.Data, "config.json.parse_failed",
                    new[]
                    {
                        new LogField("table", tableName),
                        new LogField("error", ex.Message),
                    });
                return table;
            }

            if (wrapper?.rows == null)
            {
                NovaLog.Error(LogChannel.Data, "config.json.no_rows",
                    new[] { new LogField("table", tableName) });
                return table;
            }

            var added = 0;
            var skipped = 0;
            foreach (var row in wrapper.rows)
            {
                if (row == null) { skipped++; continue; }

                var id = idSelector(row);
                if (table.Add(id, row)) added++;
                else skipped++;
            }

            NovaLog.Info(LogChannel.Data, "config.loaded",
                new[]
                {
                    new LogField("table", tableName),
                    new LogField("rows", added),
                    new LogField("skipped", skipped),
                });

            return table;
        }

        /// <summary>
        /// Loads a generated table payload and fails fast when its structure or ids are invalid.
        /// Generated data uses Unity JsonUtility's wrapper shape: {"rows":[{...}]}.
        /// </summary>
        public static ConfigTable<T> FromJsonStrict<T>(
            string tableName,
            string json,
            Func<T, int> idSelector,
            bool uniqueIndex = false)
            where T : class
        {
            if (string.IsNullOrWhiteSpace(tableName))
                throw new ArgumentException("A table name is required.", nameof(tableName));
            if (string.IsNullOrWhiteSpace(json))
                throw new FormatException("Config JSON is empty for table " + tableName + ".");
            if (idSelector == null)
                throw new ArgumentNullException(nameof(idSelector));

            Wrapper<T> wrapper;
            try
            {
                wrapper = JsonUtility.FromJson<Wrapper<T>>(json);
            }
            catch (Exception ex)
            {
                throw new FormatException("Config JSON could not be parsed for table " + tableName + ".", ex);
            }

            if (wrapper?.rows == null)
                throw new FormatException("Config JSON has no rows array for table " + tableName + ".");

            var table = new ConfigTable<T>(tableName);
            for (var i = 0; i < wrapper.rows.Length; i++)
            {
                var row = wrapper.rows[i];
                if (row == null)
                    throw new FormatException("Config JSON contains a null row at index " + i + " in table " + tableName + ".");

                int id;
                try
                {
                    id = idSelector(row);
                }
                catch (Exception ex)
                {
                    throw new FormatException("Could not read the id for row " + i + " in table " + tableName + ".", ex);
                }

                if (uniqueIndex && table.Contains(id))
                    throw new FormatException("Duplicate id " + id + " in unique config index " + tableName + ".");
                table.Add(id, row);
            }

            NovaLog.Info(LogChannel.Data, "config.loaded",
                new[]
                {
                    new LogField("table", tableName),
                    new LogField("rows", table.Count),
                });

            return table;
        }

        /// <summary>
        /// Loads generated JSON using a string or integral ID without narrowing uint/long fields.
        /// Integer representations normalize to one value, so e.g. Int32 1 and UInt32 1 share an index.
        /// </summary>
        public static ConfigTable<T> FromJsonByKeyStrict<T>(
            string tableName,
            string json,
            Func<T, object> keySelector,
            bool uniqueIndex = false)
            where T : class
        {
            if (string.IsNullOrWhiteSpace(tableName))
                throw new ArgumentException("A table name is required.", nameof(tableName));
            if (string.IsNullOrWhiteSpace(json))
                throw new FormatException("Config JSON is empty for table " + tableName + ".");
            if (keySelector == null)
                throw new ArgumentNullException(nameof(keySelector));

            Wrapper<T> wrapper;
            try { wrapper = JsonUtility.FromJson<Wrapper<T>>(json); }
            catch (Exception ex) { throw new FormatException("Config JSON could not be parsed for table " + tableName + ".", ex); }
            if (wrapper?.rows == null)
                throw new FormatException("Config JSON has no rows array for table " + tableName + ".");

            var table = new ConfigTable<T>(tableName);
            for (var i = 0; i < wrapper.rows.Length; i++)
            {
                var row = wrapper.rows[i];
                if (row == null)
                    throw new FormatException("Config JSON contains a null row at index " + i + " in table " + tableName + ".");

                object key;
                try { key = ConfigKeyNormalizer.Normalize(keySelector(row), "keySelector"); }
                catch (Exception ex)
                {
                    throw new FormatException("Could not read a supported key for row " + i + " in table " + tableName + ".", ex);
                }
                if (uniqueIndex && table.ContainsByKey(key))
                    throw new FormatException("Duplicate id " + key + " in unique config index " + tableName + ".");
                table.AddByKey(key, row);
            }

            NovaLog.Info(LogChannel.Data, "config.loaded",
                new[] { new LogField("table", tableName), new LogField("rows", table.Count) });
            return table;
        }

        public static ConfigTable<T> FromJsonByKeyStrict<T>(
            string tableName,
            TextAsset asset,
            Func<T, object> keySelector,
            bool uniqueIndex = false)
            where T : class
        {
            if (asset == null)
                throw new ArgumentNullException(nameof(asset), "Config TextAsset is null for table " + tableName + ".");
            return FromJsonByKeyStrict(tableName, asset.text, keySelector, uniqueIndex);
        }

        /// <summary>Loads generated JSON from a Unity TextAsset.</summary>
        public static ConfigTable<T> FromJsonStrict<T>(
            string tableName,
            TextAsset asset,
            Func<T, int> idSelector,
            bool uniqueIndex = false)
            where T : class
        {
            if (asset == null)
                throw new ArgumentNullException(nameof(asset), "Config TextAsset is null for table " + tableName + ".");

            return FromJsonStrict(tableName, asset.text, idSelector, uniqueIndex);
        }

        /// <summary>Loads generated JSON using one declared composite index.</summary>
        public static ConfigCompositeTable<T> FromJsonCompositeStrict<T>(
            string tableName,
            string json,
            Func<T, ConfigCompositeKey> keySelector,
            bool uniqueIndex = false)
            where T : class
        {
            if (string.IsNullOrWhiteSpace(tableName))
                throw new ArgumentException("A table name is required.", nameof(tableName));
            if (string.IsNullOrWhiteSpace(json))
                throw new FormatException("Config JSON is empty for table " + tableName + ".");
            if (keySelector == null)
                throw new ArgumentNullException(nameof(keySelector));

            Wrapper<T> wrapper;
            try
            {
                wrapper = JsonUtility.FromJson<Wrapper<T>>(json);
            }
            catch (Exception ex)
            {
                throw new FormatException("Config JSON could not be parsed for table " + tableName + ".", ex);
            }

            if (wrapper?.rows == null)
                throw new FormatException("Config JSON has no rows array for table " + tableName + ".");

            var table = new ConfigCompositeTable<T>(tableName);
            for (var i = 0; i < wrapper.rows.Length; i++)
            {
                var row = wrapper.rows[i];
                if (row == null)
                    throw new FormatException("Config JSON contains a null row at index " + i + " in table " + tableName + ".");

                ConfigCompositeKey key;
                try
                {
                    key = keySelector(row);
                }
                catch (Exception ex)
                {
                    throw new FormatException("Could not read the composite key for row " + i + " in table " + tableName + ".", ex);
                }
                if (key == null)
                    throw new FormatException("Composite key selector returned null for row " + i + " in table " + tableName + ".");
                if (uniqueIndex && table.Contains(key))
                    throw new FormatException("Duplicate composite key " + key + " in unique config index " + tableName + ".");
                table.Add(key, row);
            }

            NovaLog.Info(LogChannel.Data, "config.loaded",
                new[]
                {
                    new LogField("table", tableName),
                    new LogField("rows", table.Count),
                    new LogField("index", "composite"),
                });
            return table;
        }

        public static ConfigCompositeTable<T> FromJsonCompositeStrict<T>(
            string tableName,
            TextAsset asset,
            Func<T, ConfigCompositeKey> keySelector,
            bool uniqueIndex = false)
            where T : class
        {
            if (asset == null)
                throw new ArgumentNullException(nameof(asset), "Config TextAsset is null for table " + tableName + ".");

            return FromJsonCompositeStrict(tableName, asset.text, keySelector, uniqueIndex);
        }

        /// <summary>从纯文本 CSV 加载（第一行为表头，第一列为 id）。</summary>
        public static ConfigTable<string[]> FromCsv(string tableName, string csv)
        {
            var table = new ConfigTable<string[]>(tableName);

            if (string.IsNullOrEmpty(csv)) return table;

            var lines = csv.Replace("\r\n", "\n").Split('\n');
            var isFirst = true;

            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                if (isFirst) { isFirst = false; continue; }

                var cells = SplitCsvLine(line);
                if (cells.Length == 0) continue;

                if (!int.TryParse(cells[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                {
                    NovaLog.Warn(LogChannel.Data, "config.csv.bad_id",
                        new[]
                        {
                            new LogField("table", tableName),
                            new LogField("line", line),
                        });
                    continue;
                }

                table.Add(id, cells);
            }

            NovaLog.Info(LogChannel.Data, "config.csv.loaded",
                new[]
                {
                    new LogField("table", tableName),
                    new LogField("rows", table.Count),
                });

            return table;
        }

        private static string[] SplitCsvLine(string line)
        {
            var cells = new List<string>();
            var sb = new StringBuilder();
            var inQuotes = false;

            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];

                if (c == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        sb.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                    continue;
                }

                if (c == ',' && !inQuotes)
                {
                    cells.Add(sb.ToString());
                    sb.Clear();
                    continue;
                }

                sb.Append(c);
            }

            cells.Add(sb.ToString());
            return cells.ToArray();
        }
    }
}
