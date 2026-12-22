using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Nova.Framework.Data
{
    /// <summary>
    /// Reads the CSV convention used by the configured table pipeline, where one header cell
    /// contains the {name} marker. Records before that header are retained as preamble.
    /// </summary>
    public sealed class SemanticCsvDocument
    {
        public const string NameMarker = "{name}";

        private readonly List<string> _columns;
        private readonly List<Row> _rows;
        private readonly List<string[]> _preamble;
        private readonly string[] _header;

        private SemanticCsvDocument(
            List<string> columns,
            List<Row> rows,
            List<string[]> preamble,
            string[] header,
            int headerRecordIndex)
        {
            _columns = columns;
            _rows = rows;
            _preamble = preamble;
            _header = header;
            HeaderRecordIndex = headerRecordIndex;
        }

        /// <summary>Column names in header order, with {name} removed from its cell.</summary>
        public IReadOnlyList<string> Columns => _columns;

        /// <summary>Data rows following the semantic header.</summary>
        public IReadOnlyList<Row> Rows => _rows;

        /// <summary>One-based CSV record number of the semantic header.</summary>
        public int HeaderRecordIndex { get; }

        /// <summary>Compatible row offset. The first data row has index zero.</summary>
        public int Bias => HeaderRecordIndex;

        public int MaxRecord() => _rows.Count;

        public Row GetRecord(int zeroBasedDataIndex)
        {
            return zeroBasedDataIndex >= 0 && zeroBasedDataIndex < _rows.Count
                ? _rows[zeroBasedDataIndex]
                : null;
        }

        public IReadOnlyList<Row> GetRecords(string columnName, string value)
        {
            var matches = new List<Row>();
            for (var i = 0; i < _rows.Count; i++)
            {
                if (string.Equals(_rows[i][columnName], value, StringComparison.Ordinal))
                    matches.Add(_rows[i]);
            }

            return matches;
        }

        public void ClearRecords() => _rows.Clear();

        /// <summary>Adds a row. Every key must exist in the document's column list.</summary>
        public Row AddRecord(IReadOnlyDictionary<string, string> values)
        {
            if (values == null)
                throw new ArgumentNullException(nameof(values));

            foreach (var pair in values)
            {
                if (!ContainsColumn(pair.Key))
                    throw new ArgumentException("Unknown CSV column: " + pair.Key, nameof(values));
            }

            var rowValues = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < _columns.Count; i++)
            {
                if (values.TryGetValue(_columns[i], out var value))
                    rowValues[_columns[i]] = value;
            }

            var row = new Row(HeaderRecordIndex + _rows.Count + 1, rowValues, _columns);
            _rows.Add(row);
            return row;
        }

        public static SemanticCsvDocument Load(string path, Encoding encoding = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("A CSV file path is required.", nameof(path));

            var contents = File.ReadAllText(path, encoding ?? Encoding.UTF8);
            return Parse(contents);
        }

        public static SemanticCsvDocument Parse(string contents)
        {
            if (string.IsNullOrWhiteSpace(contents))
                throw new FormatException("CSV content is empty.");

            var records = ParseRecords(contents);
            var headerIndex = -1;
            var markerColumn = -1;

            for (var row = 0; row < records.Count && headerIndex < 0; row++)
            {
                for (var column = 0; column < records[row].Count; column++)
                {
                    if (records[row][column].IndexOf(NameMarker, StringComparison.Ordinal) < 0)
                        continue;

                    headerIndex = row;
                    markerColumn = column;
                    break;
                }
            }

            if (headerIndex < 0)
                throw new FormatException("CSV semantic header does not contain the {name} marker.");

            var header = records[headerIndex].ToArray();
            var columns = new List<string>(header.Length);
            for (var column = 0; column < header.Length; column++)
            {
                var name = column == markerColumn
                    ? header[column].Replace(NameMarker, string.Empty)
                    : header[column];

                if (column == markerColumn && string.IsNullOrWhiteSpace(name))
                    throw new FormatException("CSV semantic header has an empty column name.");

                columns.Add(name);
            }

            var preamble = new List<string[]>(headerIndex);
            for (var i = 0; i < headerIndex; i++)
                preamble.Add(records[i].ToArray());

            var rows = new List<Row>(records.Count - headerIndex - 1);
            for (var recordIndex = headerIndex + 1; recordIndex < records.Count; recordIndex++)
            {
                var fields = records[recordIndex];
                if (fields.Count == 1 && fields[0].Length == 0)
                    continue;

                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                var fieldCount = Math.Min(fields.Count, columns.Count);
                for (var column = 0; column < fieldCount; column++)
                    values[columns[column]] = fields[column];

                rows.Add(new Row(recordIndex + 1, values, columns));
            }

            return new SemanticCsvDocument(columns, rows, preamble, header, headerIndex + 1);
        }

        /// <summary>
        /// Serializes the retained preamble, semantic header, and data rows using CSV
        /// quoting for delimiters, quotes, and line breaks.
        /// </summary>
        public string ToCsv()
        {
            var builder = new StringBuilder();
            var needsSeparator = false;

            for (var i = 0; i < _preamble.Count; i++)
            {
                AppendRecord(builder, _preamble[i]);
                needsSeparator = true;
            }

            if (needsSeparator)
                builder.Append("\r\n");

            AppendRecord(builder, _header);
            for (var i = 0; i < _rows.Count; i++)
            {
                builder.Append("\r\n");
                AppendRow(builder, _rows[i]);
            }

            return builder.ToString();
        }

        public void Save(string path, Encoding encoding = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("A CSV file path is required.", nameof(path));

            File.WriteAllText(path, ToCsv(), encoding ?? new UTF8Encoding(false));
        }

        private bool ContainsColumn(string columnName)
        {
            for (var i = 0; i < _columns.Count; i++)
            {
                if (string.Equals(_columns[i], columnName, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        private void AppendRow(StringBuilder builder, Row row)
        {
            for (var i = 0; i < _columns.Count; i++)
            {
                if (i > 0)
                    builder.Append(',');

                row.TryGetValue(_columns[i], out var value);
                AppendField(builder, value ?? string.Empty);
            }
        }

        private static void AppendRecord(StringBuilder builder, IReadOnlyList<string> fields)
        {
            for (var i = 0; i < fields.Count; i++)
            {
                if (i > 0)
                    builder.Append(',');

                AppendField(builder, fields[i] ?? string.Empty);
            }
        }

        private static void AppendField(StringBuilder builder, string value)
        {
            var needsQuotes = value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
            if (!needsQuotes)
            {
                builder.Append(value);
                return;
            }

            builder.Append('"');
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] == '"')
                    builder.Append('"');
                builder.Append(value[i]);
            }
            builder.Append('"');
        }

        private static List<List<string>> ParseRecords(string contents)
        {
            var records = new List<List<string>>();
            var fields = new List<string>();
            var field = new StringBuilder();
            var inQuotes = false;
            var afterClosingQuote = false;

            for (var i = 0; i < contents.Length; i++)
            {
                var current = contents[i];

                if (inQuotes)
                {
                    if (current == '"')
                    {
                        if (i + 1 < contents.Length && contents[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                            afterClosingQuote = true;
                        }
                    }
                    else
                    {
                        field.Append(current);
                    }
                    continue;
                }

                if (afterClosingQuote && current != ',' && current != '\r' && current != '\n' && !char.IsWhiteSpace(current))
                    throw new FormatException("Unexpected character after a quoted CSV field.");

                if (current == '"' && field.Length == 0 && !afterClosingQuote)
                {
                    inQuotes = true;
                    continue;
                }

                if (current == ',')
                {
                    fields.Add(field.ToString());
                    field.Clear();
                    afterClosingQuote = false;
                    continue;
                }

                if (current == '\r' || current == '\n')
                {
                    if (current == '\r' && i + 1 < contents.Length && contents[i + 1] == '\n')
                        i++;

                    fields.Add(field.ToString());
                    field.Clear();
                    afterClosingQuote = false;
                    records.Add(fields);
                    fields = new List<string>();
                    continue;
                }

                if (!afterClosingQuote)
                    field.Append(current);
            }

            if (inQuotes)
                throw new FormatException("CSV content ends inside a quoted field.");

            if (field.Length > 0 || fields.Count > 0 || afterClosingQuote)
            {
                fields.Add(field.ToString());
                records.Add(fields);
            }

            return records;
        }

        public sealed class Row
        {
            private readonly Dictionary<string, string> _values;
            private readonly IReadOnlyList<string> _columns;

            internal Row(int recordIndex, Dictionary<string, string> values, IReadOnlyList<string> columns)
            {
                RecordIndex = recordIndex;
                _values = values;
                _columns = columns;
            }

            /// <summary>One-based CSV record number, including the header and preamble.</summary>
            public int RecordIndex { get; }

            public string this[string columnName]
            {
                get => _values.TryGetValue(columnName, out var value) ? value : null;
            }

            public void SetValue(string columnName, string value)
            {
                if (string.IsNullOrEmpty(columnName))
                    throw new ArgumentException("A column name is required.", nameof(columnName));

                var found = false;
                for (var i = 0; i < _columns.Count; i++)
                {
                    if (string.Equals(_columns[i], columnName, StringComparison.Ordinal))
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                    throw new ArgumentException("Unknown CSV column: " + columnName, nameof(columnName));

                _values[columnName] = value;
            }

            internal bool TryGetValue(string columnName, out string value)
            {
                return _values.TryGetValue(columnName, out value);
            }
        }
    }
}
