using System;
using System.Collections.Generic;
using System.Globalization;
using Nova.Core.Logging;

namespace Nova.Framework.Data
{
    /// <summary>
    /// Immutable key for an index declared by one or more CSV {index} rows.
    /// Components may be integral values from 8 to 64 bits or strings.
    /// </summary>
    public sealed class ConfigCompositeKey : IEquatable<ConfigCompositeKey>
    {
        private readonly object[] _values;

        public ConfigCompositeKey(params object[] values)
        {
            if (values == null || values.Length == 0)
                throw new ArgumentException("A composite key must contain at least one value.", nameof(values));

            _values = new object[values.Length];
            for (var i = 0; i < values.Length; i++)
            {
                try { _values[i] = ConfigKeyNormalizer.Normalize(values[i], nameof(values)); }
                catch (ArgumentException ex)
                {
                    throw new ArgumentException(
                        "Composite key component " + i + " must be a string or integral value from 8 to 64 bits.",
                        nameof(values), ex);
                }
            }
        }

        public int Count => _values.Length;

        public object this[int index] => _values[index];

        public bool Equals(ConfigCompositeKey other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null || _values.Length != other._values.Length) return false;

            for (var i = 0; i < _values.Length; i++)
                if (!Equals(_values[i], other._values[i])) return false;

            return true;
        }

        public override bool Equals(object obj) => Equals(obj as ConfigCompositeKey);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = 17;
                for (var i = 0; i < _values.Length; i++)
                    hash = (hash * 31) + _values[i].GetHashCode();
                return hash;
            }
        }

        public override string ToString()
        {
            var values = new string[_values.Length];
            for (var i = 0; i < _values.Length; i++)
                values[i] = _values[i] is string
                    ? "\"" + _values[i] + "\""
                    : Convert.ToString(_values[i], CultureInfo.InvariantCulture);
            return "(" + string.Join(", ", values) + ")";
        }
    }

    public interface IConfigCompositeTable : IConfigTableDescriptor
    {
        bool Contains(ConfigCompositeKey key);
    }

    public interface IConfigCompositeTable<T> : IConfigCompositeTable where T : class
    {
        T Get(ConfigCompositeKey key);
        bool TryGet(ConfigCompositeKey key, out T row);
        IReadOnlyList<T> All { get; }
    }

    /// <summary>Typed table indexed by an ordered combination of Int32 and String values.</summary>
    public sealed class ConfigCompositeTable<T> : IConfigCompositeTable<T> where T : class
    {
        private readonly Dictionary<ConfigCompositeKey, List<T>> _rows =
            new Dictionary<ConfigCompositeKey, List<T>>();
        private readonly List<T> _ordered = new List<T>();
        private static readonly IReadOnlyList<T> EmptyRows = Array.Empty<T>();

        public ConfigCompositeTable(string tableName)
        {
            if (string.IsNullOrWhiteSpace(tableName))
                throw new ArgumentException("A table name is required.", nameof(tableName));
            TableName = tableName;
        }

        public string TableName { get; }
        public int Count => _ordered.Count;
        public Type RowType => typeof(T);
        public IReadOnlyList<T> All => _ordered;

        public bool Contains(ConfigCompositeKey key)
        {
            return key != null && _rows.ContainsKey(key);
        }

        public T Get(ConfigCompositeKey key)
        {
            if (key == null)
                throw new ArgumentNullException(nameof(key));
            if (_rows.TryGetValue(key, out var rows) && rows.Count > 0) return rows[0];

            NovaLog.Error(LogChannel.Data, "config.composite_row.missing",
                new[]
                {
                    new LogField("table", TableName),
                    new LogField("key", key.ToString()),
                });
            throw new KeyNotFoundException(TableName + key);
        }

        public bool TryGet(ConfigCompositeKey key, out T row)
        {
            if (key == null)
            {
                row = null;
                return false;
            }
            if (_rows.TryGetValue(key, out var rows) && rows.Count > 0)
            {
                row = rows[0];
                return true;
            }
            row = null;
            return false;
        }

        /// <summary>Returns every row with this key in source order, or an empty list.</summary>
        public IReadOnlyList<T> LookupAll(ConfigCompositeKey key)
        {
            return key != null && _rows.TryGetValue(key, out var rows) ? rows : EmptyRows;
        }

        /// <summary>Adds a row and preserves repeated keys in source order.</summary>
        public bool Add(ConfigCompositeKey key, T row)
        {
            if (key == null)
                throw new ArgumentNullException(nameof(key));
            if (row == null)
                return false;
            if (!_rows.TryGetValue(key, out var rows))
            {
                rows = new List<T>();
                _rows.Add(key, rows);
            }

            rows.Add(row);
            _ordered.Add(row);
            return true;
        }

        /// <summary>Adds a row only when the key has no existing rows.</summary>
        public bool AddUnique(ConfigCompositeKey key, T row)
        {
            if (key == null)
                throw new ArgumentNullException(nameof(key));
            if (row == null)
                return false;
            if (_rows.ContainsKey(key))
            {
                NovaLog.Error(LogChannel.Data, "config.composite_row.duplicated",
                    new[]
                    {
                        new LogField("table", TableName),
                        new LogField("key", key.ToString()),
                    });
                return false;
            }
            return Add(key, row);
        }

        public void Clear()
        {
            _rows.Clear();
            _ordered.Clear();
        }
    }
}
