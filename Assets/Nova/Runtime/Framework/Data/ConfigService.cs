using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nova.Framework.Data
{
    /// <summary>
    /// Runtime registry for generated configuration tables.
    /// Load the generated JSON TextAssets through the app's resource provider, then register
    /// each typed table once during the data boot stage.
    /// </summary>
    public sealed class ConfigService
    {
        private readonly Dictionary<string, IConfigTableDescriptor> _tables =
            new Dictionary<string, IConfigTableDescriptor>(StringComparer.Ordinal);

        public int TableCount => _tables.Count;

        public IReadOnlyCollection<string> TableNames => _tables.Keys;

        public bool Contains(string tableName)
        {
            return !string.IsNullOrWhiteSpace(tableName) && _tables.ContainsKey(tableName);
        }

        /// <summary>Registers an already loaded table. Duplicate names are rejected.</summary>
        public ConfigTable<T> Register<T>(ConfigTable<T> table) where T : class
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            if (string.IsNullOrWhiteSpace(table.TableName))
                throw new ArgumentException("A registered config table must have a name.", nameof(table));
            if (_tables.ContainsKey(table.TableName))
                throw new InvalidOperationException("Config table is already registered: " + table.TableName);

            _tables.Add(table.TableName, table);
            return table;
        }

        /// <summary>Registers an already loaded composite-index table. Duplicate names are rejected.</summary>
        public ConfigCompositeTable<T> Register<T>(ConfigCompositeTable<T> table) where T : class
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            EnsureNameAvailable(table.TableName);
            _tables.Add(table.TableName, table);
            return table;
        }

        /// <summary>
        /// Replaces an existing single-key table of the same row type. Build the replacement
        /// with FromJsonStrict or FromJsonByKeyStrict first. Earlier references keep their data.
        /// </summary>
        public ConfigTable<T> Replace<T>(ConfigTable<T> table) where T : class
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            Get<T>(table.TableName);
            _tables[table.TableName] = table;
            return table;
        }

        /// <summary>
        /// Replaces an existing composite table of the same row type after loading it with
        /// FromJsonCompositeStrict. Use the original key selector and uniqueness policy.
        /// </summary>
        public ConfigCompositeTable<T> Replace<T>(ConfigCompositeTable<T> table) where T : class
        {
            if (table == null)
                throw new ArgumentNullException(nameof(table));
            GetComposite<T>(table.TableName);
            _tables[table.TableName] = table;
            return table;
        }

        /// <summary>Parses and registers one generated JSON table atomically.</summary>
        public ConfigTable<T> RegisterJson<T>(
            string tableName,
            string json,
            Func<T, int> idSelector,
            bool uniqueIndex = false)
            where T : class
        {
            EnsureNameAvailable(tableName);
            var table = ConfigTableLoader.FromJsonStrict(tableName, json, idSelector, uniqueIndex);
            _tables.Add(tableName, table);
            return table;
        }

        /// <summary>Parses and registers one generated JSON TextAsset atomically.</summary>
        public ConfigTable<T> RegisterJson<T>(
            string tableName,
            TextAsset asset,
            Func<T, int> idSelector,
            bool uniqueIndex = false)
            where T : class
        {
            EnsureNameAvailable(tableName);
            var table = ConfigTableLoader.FromJsonStrict(tableName, asset, idSelector, uniqueIndex);
            _tables.Add(tableName, table);
            return table;
        }

        /// <summary>
        /// Registers a generated table whose key is a string or integral value from 8 to 64 bits.
        /// Use this for uint/long/ulong DTO fields to avoid narrowing or checked casts.
        /// </summary>
        public ConfigTable<T> RegisterJsonByKey<T>(
            string tableName,
            string json,
            Func<T, object> keySelector,
            bool uniqueIndex = false)
            where T : class
        {
            EnsureNameAvailable(tableName);
            var table = ConfigTableLoader.FromJsonByKeyStrict(tableName, json, keySelector, uniqueIndex);
            _tables.Add(tableName, table);
            return table;
        }

        public ConfigTable<T> RegisterJsonByKey<T>(
            string tableName,
            TextAsset asset,
            Func<T, object> keySelector,
            bool uniqueIndex = false)
            where T : class
        {
            EnsureNameAvailable(tableName);
            var table = ConfigTableLoader.FromJsonByKeyStrict(tableName, asset, keySelector, uniqueIndex);
            _tables.Add(tableName, table);
            return table;
        }

        /// <summary>Parses and registers one generated JSON table using a declared composite index.</summary>
        public ConfigCompositeTable<T> RegisterCompositeJson<T>(
            string tableName,
            string json,
            Func<T, ConfigCompositeKey> keySelector,
            bool uniqueIndex = false)
            where T : class
        {
            EnsureNameAvailable(tableName);
            var table = ConfigTableLoader.FromJsonCompositeStrict(tableName, json, keySelector, uniqueIndex);
            _tables.Add(tableName, table);
            return table;
        }

        public ConfigCompositeTable<T> RegisterCompositeJson<T>(
            string tableName,
            TextAsset asset,
            Func<T, ConfigCompositeKey> keySelector,
            bool uniqueIndex = false)
            where T : class
        {
            EnsureNameAvailable(tableName);
            var table = ConfigTableLoader.FromJsonCompositeStrict(tableName, asset, keySelector, uniqueIndex);
            _tables.Add(tableName, table);
            return table;
        }

        public ConfigTable<T> Get<T>(string tableName) where T : class
        {
            if (string.IsNullOrWhiteSpace(tableName))
                throw new ArgumentException("A table name is required.", nameof(tableName));
            if (!_tables.TryGetValue(tableName, out var table))
                throw new KeyNotFoundException("Config table is not registered: " + tableName);

            if (table is ConfigTable<T> typed)
                return typed;

            throw new InvalidOperationException(
                "Config table '" + tableName + "' is registered with " + table.GetType().Name +
                " and row type " + table.RowType.FullName + ". Expected a single-key table of " +
                typeof(T).FullName + ".");
        }

        public ConfigCompositeTable<T> GetComposite<T>(string tableName) where T : class
        {
            if (string.IsNullOrWhiteSpace(tableName))
                throw new ArgumentException("A table name is required.", nameof(tableName));
            if (!_tables.TryGetValue(tableName, out var table))
                throw new KeyNotFoundException("Config table is not registered: " + tableName);

            if (table is ConfigCompositeTable<T> typed)
                return typed;

            throw new InvalidOperationException(
                "Config table '" + tableName + "' is registered with " + table.GetType().Name +
                " and row type " + table.RowType.FullName + ".");
        }

        public bool TryGet<T>(string tableName, out ConfigTable<T> table) where T : class
        {
            table = null;
            return !string.IsNullOrWhiteSpace(tableName) &&
                   _tables.TryGetValue(tableName, out var registered) &&
                   (table = registered as ConfigTable<T>) != null;
        }

        public bool TryGetComposite<T>(string tableName, out ConfigCompositeTable<T> table) where T : class
        {
            table = null;
            return !string.IsNullOrWhiteSpace(tableName) &&
                   _tables.TryGetValue(tableName, out var registered) &&
                   (table = registered as ConfigCompositeTable<T>) != null;
        }

        /// <summary>Gets the source-ordered rows independently of the registered key shape.</summary>
        public bool TryGetRows<T>(string tableName, out IReadOnlyList<T> rows) where T : class
        {
            rows = null;
            if (string.IsNullOrWhiteSpace(tableName) || !_tables.TryGetValue(tableName, out var registered))
                return false;
            if (registered is IConfigTable<T> single) rows = single.All;
            else if (registered is IConfigCompositeTable<T> composite) rows = composite.All;
            return rows != null;
        }

        public bool Unregister(string tableName)
        {
            return !string.IsNullOrWhiteSpace(tableName) && _tables.Remove(tableName);
        }

        public void Clear() => _tables.Clear();

        private void EnsureNameAvailable(string tableName)
        {
            if (string.IsNullOrWhiteSpace(tableName))
                throw new ArgumentException("A table name is required.", nameof(tableName));
            if (_tables.ContainsKey(tableName))
                throw new InvalidOperationException("Config table is already registered: " + tableName);
        }
    }
}
