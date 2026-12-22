using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace NovaDataTool
{
    internal sealed class CsvRecord
    {
        public int Line;
        public List<string> Cells = new List<string>();
    }

    internal sealed class Column
    {
        public string SourceName;
        public string Name;
        public string TypeName;
        public string CSharpType;
        public string Description;
        public bool IsArray;
        public bool IsFixedArray;
        public bool IsDelimitedArray;
        public bool IsIndex;
        public bool IsUniqueIndex;
        public List<int> SourceIndices = new List<int>();
    }

    internal sealed class TableDefinition
    {
        public string Name;
        public string ClassName;
        public string SourcePath;
        public bool RequireUniqueIndex;
        public List<Column> Columns = new List<Column>();
        public List<IndexDefinition> Indexes = new List<IndexDefinition>();
        public List<CsvRecord> Rows = new List<CsvRecord>();
    }

    internal sealed class IndexDefinition
    {
        public List<Column> Columns = new List<Column>();
    }

    internal static class Program
    {
        private const string GenerateCommand = "打表";
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static int Main(string[] args)
        {
            try
            {
                // Keep the caller's console encoding when it can display Chinese (e.g. GBK).
                var encoding = Console.OutputEncoding;
                if (encoding.GetString(encoding.GetBytes(GenerateCommand)) != GenerateCommand)
                    Console.OutputEncoding = Utf8NoBom;
                bool isGenerate = args.Length > 0 && (args[0] == GenerateCommand ||
                    String.Equals(args[0], "generate", StringComparison.OrdinalIgnoreCase));
                if (args.Length == 0 || args[0] == "--help" || args[0] == "-h" ||
                    (isGenerate && args.Length == 2 && (args[1] == "--help" || args[1] == "-h")))
                {
                    PrintUsage();
                    return args.Length == 0 ? 2 : 0;
                }

                if (!isGenerate)
                    throw new ArgumentException("未知命令“" + args[0] + "”。请使用“打表”。");

                var options = ParseOptions(args.Skip(1).ToArray());
                string input = options.ContainsKey("input") ? options["input"] : null;
                string listFile = options.ContainsKey("list-file") ? options["list-file"] : null;
                if (String.IsNullOrWhiteSpace(input) == String.IsNullOrWhiteSpace(listFile))
                    throw new ArgumentException("Specify exactly one of --input or --list-file.");
                string codeOutput = Required(options, "code-out");
                string dataOutput = Required(options, "data-out");
                if (String.Equals(Path.GetFullPath(codeOutput).TrimEnd('\\', '/'),
                                  Path.GetFullPath(dataOutput).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("--code-out and --data-out must be different directories.");
                string rootNamespace = options.ContainsKey("namespace") ? options["namespace"] : "Nova.Generated.Config";
                string filter = options.ContainsKey("filter") ? options["filter"] : String.Empty;
                bool validateOnly = options.ContainsKey("validate-only");
                bool recursive = options.ContainsKey("recursive");
                bool uniqueIndex = options.ContainsKey("unique-index");
                var uniqueIndexTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (options.ContainsKey("unique-index-tables"))
                {
                    foreach (string tableName in options["unique-index-tables"].Split(','))
                    {
                        string normalizedName = tableName.Trim();
                        if (normalizedName.Length == 0)
                            throw new ArgumentException("--unique-index-tables must be a comma-separated list of table names.");
                        uniqueIndexTables.Add(normalizedName);
                    }
                }
                string encodingName = options.ContainsKey("encoding") ? options["encoding"] : "auto";

                ValidateNamespace(rootNamespace);
                var files = String.IsNullOrWhiteSpace(listFile)
                    ? ResolveInputFiles(input, recursive)
                    : ResolveListFile(listFile, encodingName);
                if (files.Count == 0)
                    throw new InvalidOperationException(String.IsNullOrWhiteSpace(listFile)
                        ? "No .csv files found at " + input
                        : "No table entries found in " + listFile);

                var definitions = new List<TableDefinition>();
                var outputNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var tableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    TableDefinition table = ReadTable(file, filter, encodingName);
                    table.RequireUniqueIndex = uniqueIndex || uniqueIndexTables.Contains(table.Name);
                    ValidateTable(table, table.RequireUniqueIndex);
                    if (!outputNames.Add(table.ClassName))
                        throw new InvalidDataException("Generated class name collision: " + table.ClassName);
                    tableNames.Add(table.Name);
                    definitions.Add(table);
                }

                ValidateGeneratedApi(definitions);

                string unknownStrictTable = uniqueIndexTables.FirstOrDefault(x => !tableNames.Contains(x));
                if (unknownStrictTable != null)
                    throw new ArgumentException("--unique-index-tables names a table that is not part of the current input: " + unknownStrictTable);

                Console.WriteLine("已校验 " + definitions.Count + " 张表。");
                foreach (TableDefinition table in definitions)
                    Console.WriteLine("  " + table.Name + "：" + table.Rows.Count + " 行，" + table.Columns.Count + " 个字段");

                if (!validateOnly)
                {
                    Directory.CreateDirectory(codeOutput);
                    Directory.CreateDirectory(dataOutput);
                    foreach (TableDefinition table in definitions)
                    {
                        WriteCode(table, rootNamespace, Path.Combine(codeOutput, table.ClassName + ".g.cs"));
                        WriteJson(table, Path.Combine(dataOutput, table.Name + ".json"));
                    }
                    WriteGameScheme(definitions, rootNamespace, Path.Combine(codeOutput, "GameScheme.g.cs"));
                    RefreshGeneratedManifest(codeOutput,
                        definitions.Select(x => x.ClassName + ".g.cs").Concat(new[] { "GameScheme.g.cs" }).ToList(), ".g.cs");
                    RefreshGeneratedManifest(dataOutput,
                        definitions.Select(x => x.Name + ".json").ToList(), ".json");
                    Console.WriteLine("C# 代码已写入 " + Path.GetFullPath(codeOutput));
                    Console.WriteLine("JSON 配置已写入 " + Path.GetFullPath(dataOutput));
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("打表失败：" + ex.Message);
                return 1;
            }
        }

        private static Dictionary<string, string> ParseOptions(string[] args)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (!arg.StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException("Unexpected argument " + arg);
                string key = arg.Substring(2);
                if (key == "validate-only" || key == "recursive" || key == "unique-index")
                {
                    result[key] = "true";
                    continue;
                }
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException("Option --" + key + " requires a value.");
                result[key] = args[++i];
            }
            return result;
        }

        private static string Required(Dictionary<string, string> options, string name)
        {
            string value;
            if (!options.TryGetValue(name, out value) || String.IsNullOrWhiteSpace(value))
                throw new ArgumentException("Missing required option --" + name);
            return value;
        }

        private static List<string> ResolveInputFiles(string input, bool recursive)
        {
            if (File.Exists(input))
            {
                if (!String.Equals(Path.GetExtension(input), ".csv", StringComparison.OrdinalIgnoreCase) && !WorkbookInput.IsWorkbook(input))
                    throw new ArgumentException("Input file must be .csv, .xls or .xlsx: " + input);
                return new List<string> { Path.GetFullPath(input) };
            }
            if (!Directory.Exists(input)) throw new DirectoryNotFoundException("Input path does not exist: " + input);
            return Directory.GetFiles(input, "*.csv", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<string> ResolveListFile(string listFile, string encodingName)
        {
            string fullListPath = Path.GetFullPath(listFile);
            if (!File.Exists(fullListPath))
                throw new FileNotFoundException("Table list file does not exist: " + fullListPath, fullListPath);

            string[] lines = ReadText(fullListPath, encodingName).Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            string baseDirectory = Path.GetDirectoryName(fullListPath);
            var files = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < lines.Length; i++)
            {
                string entry = lines[i].Trim().Trim('"');
                if (entry.Length == 0 || entry.StartsWith("#", StringComparison.Ordinal) || entry.StartsWith(";", StringComparison.Ordinal))
                    continue;

                entry = entry.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                string path = Path.IsPathRooted(entry) ? Path.GetFullPath(entry) : Path.GetFullPath(Path.Combine(baseDirectory, entry));
                string identityPath = path;
                string extension = Path.GetExtension(path);
                if (!String.Equals(extension, ".csv", StringComparison.OrdinalIgnoreCase))
                {
                    if (!WorkbookInput.IsWorkbook(path))
                        throw new ArgumentException(fullListPath + ":" + (i + 1).ToString(CultureInfo.InvariantCulture) +
                            " references unsupported file type '" + extension + "'. Use .csv, .xls or .xlsx.");
                    if (!File.Exists(path))
                    {
                        string exportedCsv = Path.ChangeExtension(path, ".csv");
                        if (File.Exists(exportedCsv))
                        {
                            identityPath = exportedCsv;
                            Console.Error.WriteLine("Warning: missing workbook " + path + ". Using " + exportedCsv);
                            path = exportedCsv;
                        }
                        else
                            throw new ArgumentException(fullListPath + ":" + (i + 1).ToString(CultureInfo.InvariantCulture) +
                                " references missing workbook " + path + " and no sibling CSV export was found.");
                    }
                }

                if (!File.Exists(path))
                    throw new FileNotFoundException(fullListPath + ":" + (i + 1).ToString(CultureInfo.InvariantCulture) +
                        " references a missing table file: " + path, path);
                if (!seen.Add(identityPath))
                    throw new InvalidDataException(fullListPath + ":" + (i + 1).ToString(CultureInfo.InvariantCulture) +
                        " lists the same table more than once: " + path);
                files.Add(path);
            }
            return files;
        }

        private static void RefreshGeneratedManifest(string outputDirectory, List<string> currentFiles, string requiredSuffix)
        {
            const string manifestName = "NovaDataTool.manifest.txt";
            string manifestPath = Path.Combine(outputDirectory, manifestName);
            var current = new HashSet<string>(currentFiles, StringComparer.OrdinalIgnoreCase);
            var previous = new List<string>();
            if (File.Exists(manifestPath))
            {
                foreach (string rawLine in File.ReadAllLines(manifestPath, Encoding.UTF8))
                {
                    string name = rawLine.Trim();
                    if (name.Length == 0) continue;
                    if (!String.Equals(Path.GetFileName(name), name, StringComparison.Ordinal) ||
                        !name.EndsWith(requiredSuffix, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Invalid generated-output manifest entry in " + manifestPath + ": " + name);
                    previous.Add(name);
                }
            }

            foreach (string staleName in previous.Where(x => !current.Contains(x)))
            {
                string stalePath = Path.Combine(outputDirectory, staleName);
                if (File.Exists(stalePath)) File.Delete(stalePath);
            }
            File.WriteAllLines(manifestPath, currentFiles, Utf8NoBom);
        }

        private static TableDefinition ReadTable(string path, string filter, string encodingName)
        {
            List<CsvRecord> records = WorkbookInput.IsWorkbook(path)
                ? WorkbookInput.Read(path) : ParseCsv(ReadText(path, encodingName));
            records = records.Where(x => x.Cells.Any(c => !String.IsNullOrWhiteSpace(c))).ToList();
            if (records.Count == 0) throw new InvalidDataException(path + ": table is empty.");

            var metadata = new Dictionary<string, CsvRecord>(StringComparer.OrdinalIgnoreCase);
            var indexRecords = new List<CsvRecord>();
            var data = new List<CsvRecord>();
            for (int i = 0; i < records.Count; i++)
            {
                string markerKey, markerValue;
                if (TryGetMetadataMarker(Cell(records[i], 0), out markerKey, out markerValue))
                {
                    var normalized = new CsvRecord { Line = records[i].Line, Cells = new List<string>(records[i].Cells) };
                    normalized.Cells[0] = markerValue;
                    metadata[markerKey] = normalized;
                    if (markerKey == "index") indexRecords.Add(normalized);
                    continue;
                }
                data.Add(records[i]);
            }

            bool semantic = metadata.ContainsKey("name");
            if (!semantic)
            {
                int headerIndex = records.FindIndex(x => !IsMetadataMarker(Cell(x, 0)));
                if (headerIndex < 0) throw new InvalidDataException(path + ": missing CSV header.");
                metadata["name"] = records[headerIndex];
                data = records.Skip(headerIndex + 1).Where(x => !IsMetadataMarker(Cell(x, 0))).ToList();
            }

            CsvRecord nameRecord;
            if (!metadata.TryGetValue("name", out nameRecord))
                throw new InvalidDataException(path + ": missing {name} row or CSV header.");

            string tableName = Identifier(Path.GetFileNameWithoutExtension(path), false);
            var table = new TableDefinition { Name = tableName, ClassName = Identifier(tableName + "ConfigRow", true), SourcePath = path };
            CsvRecord typeRecord, descRecord, filterRecord, arrayRecord, arrayTypeRecord, indexRecord;
            metadata.TryGetValue("type", out typeRecord);
            metadata.TryGetValue("desc", out descRecord);
            metadata.TryGetValue("filter", out filterRecord);
            metadata.TryGetValue("array", out arrayRecord);
            metadata.TryGetValue("arraytype", out arrayTypeRecord);
            metadata.TryGetValue("index", out indexRecord);

            int columnCount = nameRecord.Cells.Count;
            for (int i = 0; i < columnCount; i++)
            {
                string sourceName = Cell(nameRecord, i).Trim();
                if (String.IsNullOrWhiteSpace(sourceName))
                {
                    if (ColumnHasData(records, i))
                        throw new InvalidDataException(path + ": column " + (i + 1) + " has data but no field name.");
                    continue;
                }
                string filterValue = Cell(filterRecord, i).Trim();
                bool selected = String.IsNullOrEmpty(filter) || filterValue.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
                bool isIndex = indexRecords.Any(x => IsTruthy(Cell(x, i)));
                bool isUniqueIndex = IsTruthy(Cell(indexRecord, i));
                if (!selected && !isIndex) continue;

                string typeName = Cell(typeRecord, i).Trim();
                if (String.IsNullOrEmpty(typeName)) typeName = GuessType(sourceName);
                bool isArray = IsTruthy(Cell(arrayRecord, i)) &&
                               (arrayTypeRecord == null || !String.IsNullOrWhiteSpace(Cell(arrayTypeRecord, i)));
                string elementType = isArray ? Cell(arrayTypeRecord, i).Trim() : typeName;
                if (String.IsNullOrEmpty(elementType)) elementType = "string";
                CSharpTypeFor(elementType);
                Column grouped = table.Columns.FirstOrDefault(x => String.Equals(x.SourceName, sourceName, StringComparison.Ordinal));
                if (grouped == null)
                {
                    grouped = new Column
                    {
                        SourceName = sourceName,
                        Name = Identifier(sourceName, false),
                        TypeName = elementType,
                        Description = Cell(descRecord, i),
                        IsArray = isArray,
                        IsIndex = isIndex,
                        IsUniqueIndex = isUniqueIndex
                    };
                    table.Columns.Add(grouped);
                }
                else
                {
                    if (!String.Equals(grouped.TypeName, elementType, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(path + ": repeated field '" + sourceName + "' has inconsistent types.");
                    grouped.IsArray = true;
                    grouped.IsFixedArray = true;
                    grouped.IsIndex = grouped.IsIndex || isIndex;
                    grouped.IsUniqueIndex = grouped.IsUniqueIndex || isUniqueIndex;
                }
                grouped.SourceIndices.Add(i);
                grouped.IsArray = grouped.IsArray || isArray;
                grouped.IsDelimitedArray = grouped.IsDelimitedArray || isArray;
                if (grouped.SourceIndices.Count > 1) grouped.IsFixedArray = true;
                string csharpType = CSharpTypeFor(grouped.TypeName);
                grouped.CSharpType = grouped.IsArray ? csharpType + "[]" : csharpType;
            }

            if (table.Columns.Count == 0) throw new InvalidDataException(path + ": no selected columns.");
            if (!table.Columns.Any(x => x.IsIndex))
            {
                Column id = table.Columns.FirstOrDefault(x => String.Equals(x.SourceName, "id", StringComparison.OrdinalIgnoreCase) || String.Equals(x.SourceName, "iID", StringComparison.OrdinalIgnoreCase) || String.Equals(x.SourceName, "nID", StringComparison.OrdinalIgnoreCase));
                if (id != null)
                {
                    id.IsIndex = true;
                    id.IsUniqueIndex = true;
                }
            }

            foreach (CsvRecord indexRecordForApi in indexRecords)
            {
                var index = new IndexDefinition();
                for (int sourceIndex = 0; sourceIndex < columnCount; sourceIndex++)
                {
                    if (!IsTruthy(Cell(indexRecordForApi, sourceIndex))) continue;
                    Column column = table.Columns.FirstOrDefault(x => x.SourceIndices.Contains(sourceIndex));
                    if (column == null) continue;
                    if (!index.Columns.Contains(column)) index.Columns.Add(column);
                }
                if (index.Columns.Count > 0) table.Indexes.Add(index);
            }
            if (table.Indexes.Count == 0)
            {
                Column id = table.Columns.FirstOrDefault(x => x.IsIndex);
                if (id != null) table.Indexes.Add(new IndexDefinition { Columns = { id } });
            }

            int skippedEmptyIndexRows = 0;
            foreach (CsvRecord row in data)
            {
                if (row.Cells.All(String.IsNullOrWhiteSpace)) continue;
                List<Column> indexColumns = table.Columns.Where(x => x.IsUniqueIndex).ToList();
                if (indexColumns.Count > 0 && indexColumns.All(x => x.SourceIndices.All(index => String.IsNullOrWhiteSpace(Cell(row, index)))))
                {
                    skippedEmptyIndexRows++;
                    continue;
                }
                table.Rows.Add(row);
            }
            if (skippedEmptyIndexRows > 0)
                Console.Error.WriteLine("Warning: " + table.Name + ": skipped " + skippedEmptyIndexRows + " row(s) with empty index fields.");
            return table;
        }

        private static bool ColumnHasData(List<CsvRecord> records, int index)
        {
            foreach (CsvRecord record in records)
                if (record.Cells.Count > index && !String.IsNullOrWhiteSpace(record.Cells[index])) return true;
            return false;
        }

        private static bool IsMetadataMarker(string value)
        {
            string key, suffix;
            return TryGetMetadataMarker(value, out key, out suffix);
        }

        private static bool TryGetMetadataMarker(string value, out string key, out string suffix)
        {
            key = String.Empty;
            suffix = String.Empty;
            string marker = value == null ? String.Empty : value.Trim();
            if (marker.Length < 3 || marker[0] != '{') return false;
            int close = marker.IndexOf('}');
            if (close < 2) return false;
            key = marker.Substring(1, close - 1).ToLowerInvariant();
            if (key == "decs") key = "desc";
            if (key != "name" && key != "type" && key != "desc" && key != "filter" && key != "array" && key != "arraytype" && key != "index") return false;
            suffix = marker.Substring(close + 1);
            return true;
        }

        private static string GuessType(string name)
        {
            if (String.Equals(name, "id", StringComparison.OrdinalIgnoreCase) || String.Equals(name, "iID", StringComparison.OrdinalIgnoreCase)) return "int32";
            return "string";
        }

        private static string CSharpTypeFor(string typeName)
        {
            string type = typeName.Trim().ToLowerInvariant();
            switch (type)
            {
                case "string": case "str": return "string";
                case "bool": case "boolean": return "bool";
                case "int8": case "sbyte": return "sbyte";
                case "uint8": case "byte": return "byte";
                case "int16": case "short": return "short";
                case "uint16": case "ushort": return "ushort";
                case "int32": case "int": return "int";
                case "uint32": case "uint": return "uint";
                case "int64": case "int64_t": case "long": return "long";
                case "uint64": case "ulong": return "ulong";
                case "float": case "single": return "float";
                case "double": return "double";
                default: throw new InvalidDataException("Unsupported field type '" + typeName + "'. Supported types are string, bool, signed/unsigned integers, float and double.");
            }
        }

        private static void ValidateTable(TableDefinition table, bool uniqueIndex)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Column column in table.Columns)
                if (!names.Add(column.Name)) throw Error(table, null, column, "duplicate field name after C# identifier conversion");

            foreach (CsvRecord row in table.Rows)
            {
                foreach (Column column in table.Columns)
                {
                    if (column.IsDelimitedArray)
                    {
                        foreach (int sourceIndex in column.SourceIndices)
                        {
                            string value = Cell(row, sourceIndex);
                            try { ValidateValue(column, value); }
                            catch (Exception ex) { throw Error(table, row, column, ex.Message); }
                        }
                    }
                    else
                    {
                        foreach (int sourceIndex in column.SourceIndices)
                        {
                            string value = Cell(row, sourceIndex);
                            try { ValidateScalar(column.TypeName, value); }
                            catch (Exception ex) { throw Error(table, row, column, ex.Message); }
                        }
                    }
                }
            }

            List<Column> indexes = table.Columns.Where(x => x.IsUniqueIndex).ToList();
            if (uniqueIndex && indexes.Count == 0)
                throw new InvalidDataException(table.SourcePath + ": no index available for uniqueness validation. Declare {index}.");
            if (indexes.Count > 0)
            {
                foreach (Column key in indexes)
                {
                    string keyType = CSharpTypeFor(key.TypeName);
                    if (key.IsArray)
                        throw Error(table, null, key, "index fields must be scalar values");
                    if (keyType != "string" && !IsIntegralCSharpType(keyType))
                        throw Error(table, null, key,
                            "index type must be string or a signed/unsigned 8-64 bit integer");
                }

                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (CsvRecord row in table.Rows)
                {
                    var parts = new List<string>();
                    foreach (Column key in indexes)
                    {
                        string value = Cell(row, key.SourceIndices[0]);
                        if (String.IsNullOrWhiteSpace(value)) throw Error(table, row, key, "index value is empty");
                        string part = CanonicalIndexValue(key, value);
                        parts.Add(part.Length.ToString(CultureInfo.InvariantCulture) + ":" + part);
                    }
                    string joined = String.Join("\u001f", parts.ToArray());
                    if (!keys.Add(joined))
                    {
                        string message = table.Name + ": duplicate index value at line " + row.Line + ".";
                        if (uniqueIndex) throw new InvalidDataException(table.SourcePath + ":" + message);
                        Console.Error.WriteLine("Warning: " + message + " The row is preserved.");
                    }
                }
            }
        }

        private static bool IsIntegralCSharpType(string type)
        {
            return type == "sbyte" || type == "byte" || type == "short" || type == "ushort" ||
                   type == "int" || type == "uint" || type == "long" || type == "ulong";
        }

        private static string CanonicalIndexValue(Column key, string value)
        {
            if (CSharpTypeFor(key.TypeName) == "string") return value;
            decimal integer = Decimal.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
            return integer.ToString("0", CultureInfo.InvariantCulture);
        }

        private static void ValidateValue(Column column, string value)
        {
            if (column.IsArray)
            {
                if (String.IsNullOrWhiteSpace(value)) return;
                string[] items = value.Split(new[] { '#' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string item in items) ValidateScalar(column.TypeName, item.Trim());
            }
            else ValidateScalar(column.TypeName, value);
        }

        private static void ValidateScalar(string type, string value)
        {
            if (type.Equals("string", StringComparison.OrdinalIgnoreCase) || type.Equals("str", StringComparison.OrdinalIgnoreCase)) return;
            if (String.IsNullOrWhiteSpace(value)) return;
            string t = type.ToLowerInvariant();
            bool ok;
            if (t == "bool" || t == "boolean")
            {
                bool parsedBool;
                ok = value == "0" || value == "1" || Boolean.TryParse(value, out parsedBool);
            }
            else if (t == "int8" || t == "sbyte") { sbyte n; ok = SByte.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n); }
            else if (t == "uint8" || t == "byte") { byte n; ok = Byte.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n); }
            else if (t == "int16" || t == "short") { short n; ok = Int16.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n); }
            else if (t == "uint16" || t == "ushort") { ushort n; ok = UInt16.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n); }
            else if (t == "int32" || t == "int") { int n; ok = Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n); }
            else if (t == "uint32" || t == "uint") { uint n; ok = UInt32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n); }
            else if (t == "int64" || t == "int64_t" || t == "long") { long n; ok = Int64.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n); }
            else if (t == "uint64" || t == "ulong") { ulong n; ok = UInt64.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n); }
            else if (t == "float" || t == "single") { float n; ok = Single.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && !Single.IsInfinity(n) && !Single.IsNaN(n); }
            else if (t == "double") { double n; ok = Double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && !Double.IsInfinity(n) && !Double.IsNaN(n); }
            else throw new InvalidDataException("unsupported type " + type);
            if (!ok) throw new FormatException("invalid " + type + " value '" + value + "'");
        }

        private static void WriteCode(TableDefinition table, string rootNamespace, string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated />");
            sb.AppendLine("// Generated by NovaDataTool. Do not edit this file directly.");
            sb.AppendLine("using System;");
            sb.AppendLine();
            sb.AppendLine("namespace " + rootNamespace + "." + table.Name);
            sb.AppendLine("{");
            sb.AppendLine("    [Serializable]");
            sb.AppendLine("    public sealed class " + table.ClassName);
            sb.AppendLine("    {");
            foreach (Column column in table.Columns)
            {
                string description = column.Description.Replace("\r", " ").Replace("\n", " ").Replace("*/", "* /").Trim();
                if (description.Length > 0) sb.AppendLine("        /// <summary>" + XmlEscape(description) + "</summary>");
                if (column.IsIndex) sb.AppendLine("        /// <remarks>Index field from the source table.</remarks>");
                sb.AppendLine("        public " + column.CSharpType + " " + column.Name + ";");
            }
            sb.AppendLine("    }");
            sb.AppendLine("}");
            File.WriteAllText(path, sb.ToString(), Utf8NoBom);
        }

        private static void ValidateGeneratedApi(List<TableDefinition> tables)
        {
            var methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Igamescheme", "IGameScheme", "Cgamescheme", "GameScheme", "GameSchame", "GameSchemeRuntime",
                "Init", "IsInitialized", "Clear", "Create"
            };
            foreach (TableDefinition table in tables)
            {
                if (table.Indexes.Count == 0)
                    throw new InvalidDataException(table.SourcePath + ": GameScheme table APIs require at least one non-empty {index} definition.");
                string tableMethod = Identifier(table.Name, true);
                AddGeneratedMethod(methods, table, tableMethod);
                AddGeneratedMethod(methods, table, tableMethod + "_nums");
                for (int i = 0; i < table.Indexes.Count; i++)
                {
                    IndexDefinition index = table.Indexes[i];
                    var parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Column column in index.Columns)
                    {
                        if (column.IsArray)
                            throw Error(table, null, column, "index fields used by generated lookup methods must be scalar values");
                        string parameterName = Identifier(column.Name, false).TrimStart('@');
                        if (!parameterNames.Add(parameterName))
                            throw Error(table, null, column, "index method has duplicate parameter names");
                        string type = CSharpTypeFor(column.TypeName);
                        if (type != "string" && !IsIntegralCSharpType(type))
                            throw Error(table, null, column, "generated lookup index type must be string or a signed/unsigned 8-64 bit integer");
                    }
                    AddGeneratedMethod(methods, table, tableMethod + "_" + i.ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        private static void AddGeneratedMethod(HashSet<string> methods, TableDefinition table, string methodName)
        {
            if (!methods.Add(methodName))
                throw new InvalidDataException(table.SourcePath + ": generated game-scheme method name collision: " + methodName);
        }

        private static void WriteGameScheme(List<TableDefinition> tables, string rootNamespace, string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated />");
            sb.AppendLine("// Generated by NovaDataTool. Do not edit this file directly.");
            sb.AppendLine("using UnityEngine;");
            sb.AppendLine("using System.Collections.Generic;");
            sb.AppendLine("using Nova.Framework.Data;");
            sb.AppendLine();
            sb.AppendLine("namespace " + rootNamespace);
            sb.AppendLine("{");
            sb.AppendLine("    /// <summary>Typed access to the generated configuration tables.</summary>");
            sb.AppendLine("    public interface Igamescheme");
            sb.AppendLine("    {");
            foreach (TableDefinition table in tables) AppendGameSchemeInterface(sb, table, rootNamespace);
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    /// <summary>Idiomatic C# spelling of Igamescheme.</summary>");
            sb.AppendLine("    public interface IGameScheme : Igamescheme { }");
            sb.AppendLine();
            sb.AppendLine("    /// <summary>Table facade backed by tables registered in ConfigService.</summary>");
            sb.AppendLine("    public sealed class Cgamescheme : IGameScheme");
            sb.AppendLine("    {");
            foreach (TableDefinition table in tables)
                sb.AppendLine("        private IReadOnlyList<" + RowTypeName(table, rootNamespace) + "> _" + FieldToken(table) + ";");
            foreach (TableDefinition table in tables)
                for (int i = 0; i < table.Indexes.Count; i++)
                    sb.AppendLine("        private Dictionary<ConfigCompositeKey, " + RowTypeName(table, rootNamespace) + "> _" + FieldToken(table) + "_index" + i.ToString(CultureInfo.InvariantCulture) + ";");
            sb.AppendLine();
            sb.AppendLine("        /// <summary>Bind all generated tables atomically. Returns false when a required table is not registered.</summary>");
            sb.AppendLine("        public bool Create(ConfigService dataCenter)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (dataCenter == null) return false;");
            foreach (TableDefinition table in tables)
            {
                string rowType = RowTypeName(table, rootNamespace);
                sb.AppendLine("            IReadOnlyList<" + rowType + "> next_" + FieldToken(table) + ";");
                sb.AppendLine("            if (!dataCenter.TryGetRows<" + rowType + ">(" + Quote(table.Name) + ", out next_" + FieldToken(table) + ")) return false;");
            }
            foreach (TableDefinition table in tables)
            {
                for (int i = 0; i < table.Indexes.Count; i++)
                {
                    string rowType = RowTypeName(table, rootNamespace);
                    string mapName = "next_" + FieldToken(table) + "_index" + i.ToString(CultureInfo.InvariantCulture);
                    string sourceName = "next_" + FieldToken(table);
                    sb.AppendLine("            var " + mapName + " = new Dictionary<ConfigCompositeKey, " + rowType + ">();");
                    sb.AppendLine("            for (int rowIndex = 0; rowIndex < " + sourceName + ".Count; rowIndex++)");
                    sb.AppendLine("            {");
                    sb.AppendLine("                var row = " + sourceName + "[rowIndex];");
                    string nonNullKeys = String.Join(" && ", table.Indexes[i].Columns
                        .Where(x => CSharpTypeFor(x.TypeName) == "string")
                        .Select(x => "row." + x.Name + " != null").ToArray());
                    if (nonNullKeys.Length > 0) sb.AppendLine("                if (" + nonNullKeys + ")");
                    if (nonNullKeys.Length > 0) sb.AppendLine("                {");
                    string indent = nonNullKeys.Length > 0 ? "    " : String.Empty;
                    sb.AppendLine("                " + indent + "var key = new ConfigCompositeKey(" + IndexRowArguments(table.Indexes[i]) + ");");
                    sb.AppendLine("                " + indent + "if (!" + mapName + ".ContainsKey(key)) " + mapName + ".Add(key, row);");
                    if (nonNullKeys.Length > 0) sb.AppendLine("                }");
                    sb.AppendLine("            }");
                }
            }
            foreach (TableDefinition table in tables)
                sb.AppendLine("            _" + FieldToken(table) + " = next_" + FieldToken(table) + ";");
            foreach (TableDefinition table in tables)
                for (int i = 0; i < table.Indexes.Count; i++)
                    sb.AppendLine("            _" + FieldToken(table) + "_index" + i.ToString(CultureInfo.InvariantCulture) + " = next_" + FieldToken(table) + "_index" + i.ToString(CultureInfo.InvariantCulture) + ";");
            sb.AppendLine("            return true;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        /// <summary>Initializes this facade from the shared registered configuration service.</summary>");
            sb.AppendLine("        public bool Init(ConfigService dataCenter) { return Create(dataCenter); }");
            sb.AppendLine("        public bool IsInitialized { get { return " + (tables.Count > 0 ? "_" + FieldToken(tables[0]) + " != null" : "false") + "; } }");
            sb.AppendLine("        public void Clear()");
            sb.AppendLine("        {");
            foreach (TableDefinition table in tables)
                sb.AppendLine("            _" + FieldToken(table) + " = null;");
            foreach (TableDefinition table in tables)
                for (int i = 0; i < table.Indexes.Count; i++)
                    sb.AppendLine("            _" + FieldToken(table) + "_index" + i.ToString(CultureInfo.InvariantCulture) + " = null;");
            sb.AppendLine("        }");
            sb.AppendLine();
            foreach (TableDefinition table in tables) AppendGameSchemeMethods(sb, table, rootNamespace);
            sb.AppendLine("    }");
            AppendGameSchemeRuntime(sb, tables, rootNamespace);
            AppendStaticGameScheme(sb, tables, rootNamespace, "GameScheme", "Static access to the shared configuration tables.");
            AppendStaticGameScheme(sb, tables, rootNamespace, "GameSchame", "Shares the same configuration tables and initialization state as GameScheme.");
            sb.AppendLine("}");
            File.WriteAllText(path, sb.ToString(), Utf8NoBom);
        }

        private static void AppendGameSchemeInterface(StringBuilder sb, TableDefinition table, string rootNamespace)
        {
            string method = Identifier(table.Name, true);
            string rowType = RowTypeName(table, rootNamespace);
            sb.AppendLine("        " + rowType + " " + method + "(int iIndex);");
            sb.AppendLine("        int " + method + "_nums();");
            for (int i = 0; i < table.Indexes.Count; i++)
                sb.AppendLine("        " + rowType + " " + method + "_" + i.ToString(CultureInfo.InvariantCulture) + "(" + IndexParameters(table.Indexes[i]) + ");");
        }

        private static void AppendGameSchemeMethods(StringBuilder sb, TableDefinition table, string rootNamespace)
        {
            string method = Identifier(table.Name, true);
            string field = "_" + FieldToken(table);
            string rowType = RowTypeName(table, rootNamespace);
            sb.AppendLine("        public " + rowType + " " + method + "(int iIndex)");
            sb.AppendLine("        {");
            sb.AppendLine("            var table = " + field + ";");
            sb.AppendLine("            return table != null && iIndex >= 0 && iIndex < table.Count ? table[iIndex] : null;");
            sb.AppendLine("        }");
            sb.AppendLine("        public int " + method + "_nums()");
            sb.AppendLine("        {");
            sb.AppendLine("            return " + field + " == null ? 0 : " + field + ".Count;");
            sb.AppendLine("        }");
            for (int i = 0; i < table.Indexes.Count; i++)
            {
                IndexDefinition index = table.Indexes[i];
                string methodName = method + "_" + i.ToString(CultureInfo.InvariantCulture);
                string[] parameters = index.Columns.Select(x => Identifier(x.Name, false)).ToArray();
                string args = String.Join(", ", parameters);
                // Keep the source parameter names for named callers, even for keys named index or row.
                string map = "index";
                string result = "row";
                while (parameters.Contains(map)) map += "_";
                while (parameters.Contains(result)) result += "_";
                string mapField = field + "_index" + i.ToString(CultureInfo.InvariantCulture);
                if (parameters.Contains(mapField)) mapField = "this." + mapField;
                sb.AppendLine("        public " + rowType + " " + methodName + "(" + IndexParameters(index) + ")");
                sb.AppendLine("        {");
                sb.AppendLine("            var " + map + " = " + mapField + ";");
                sb.AppendLine("            if (" + map + " == null) return null;");
                string nonNullArgs = String.Join(" && ", index.Columns
                    .Where(x => CSharpTypeFor(x.TypeName) == "string")
                    .Select(x => Identifier(x.Name, false) + " != null").ToArray());
                if (nonNullArgs.Length > 0) sb.AppendLine("            if (!(" + nonNullArgs + ")) return null;");
                sb.AppendLine("            " + rowType + " " + result + ";");
                sb.AppendLine("            return " + map + ".TryGetValue(new ConfigCompositeKey(" + args + "), out " + result + ") ? " + result + " : null;");
                sb.AppendLine("        }");
            }
        }

        private static void AppendStaticGameScheme(
            StringBuilder sb, List<TableDefinition> tables, string rootNamespace, string typeName, string summary)
        {
            sb.AppendLine();
            sb.AppendLine("    /// <summary>" + XmlEscape(summary) + "</summary>");
            sb.AppendLine("    public static class " + typeName);
            sb.AppendLine("    {");
            sb.AppendLine("        public static bool IsInitialized { get { return GameSchemeRuntime.IsInitialized; } }");
            sb.AppendLine("        public static bool Init() { return GameSchemeRuntime.Init(); }");
            sb.AppendLine("        public static bool Init(ConfigService dataCenter) { return GameSchemeRuntime.Init(dataCenter); }");
            sb.AppendLine("        public static void Clear() { GameSchemeRuntime.Clear(); }");
            foreach (TableDefinition table in tables)
            {
                string method = Identifier(table.Name, true);
                string rowType = RowTypeName(table, rootNamespace);
                sb.AppendLine("        public static " + rowType + " " + method + "(int iIndex) { return GameSchemeRuntime.Data == null ? null : GameSchemeRuntime.Data." + method + "(iIndex); }");
                sb.AppendLine("        public static int " + method + "_nums() { return GameSchemeRuntime.Data == null ? 0 : GameSchemeRuntime.Data." + method + "_nums(); }");
                for (int i = 0; i < table.Indexes.Count; i++)
                {
                    string methodName = method + "_" + i.ToString(CultureInfo.InvariantCulture);
                    sb.AppendLine("        public static " + rowType + " " + methodName + "(" + IndexParameters(table.Indexes[i]) + ") { return GameSchemeRuntime.Data == null ? null : GameSchemeRuntime.Data." + methodName + "(" +
                        String.Join(", ", table.Indexes[i].Columns.Select(x => Identifier(x.Name, false)).ToArray()) + "); }");
                }
            }
            sb.AppendLine("    }");
        }

        private static void AppendGameSchemeRuntime(StringBuilder sb, List<TableDefinition> tables, string rootNamespace)
        {
            sb.AppendLine();
            sb.AppendLine("    /// <summary>Shared lifecycle and storage for both public GameScheme spellings.</summary>");
            sb.AppendLine("    internal static class GameSchemeRuntime");
            sb.AppendLine("    {");
            sb.AppendLine("        internal static Cgamescheme Data;");
            sb.AppendLine("        internal static bool IsInitialized { get { return Data != null && Data.IsInitialized; } }");
            sb.AppendLine("        internal static bool Init(ConfigService dataCenter)");
            sb.AppendLine("        {");
            sb.AppendLine("            var next = new Cgamescheme();");
            sb.AppendLine("            if (!next.Create(dataCenter)) return false;");
            sb.AppendLine("            Data = next;");
            sb.AppendLine("            return true;");
            sb.AppendLine("        }");
            sb.AppendLine("        internal static void Clear() { Data = null; }");
            sb.AppendLine("        internal static bool Init()");
            sb.AppendLine("        {");
            sb.AppendLine("            var assets = new TextAsset[" + tables.Count.ToString(CultureInfo.InvariantCulture) + "];");
            for (int i = 0; i < tables.Count; i++)
            {
                sb.AppendLine("            assets[" + i.ToString(CultureInfo.InvariantCulture) + "] = Resources.Load<TextAsset>(" + Quote("Nova/ConfigTables/" + tables[i].Name) + ");");
                sb.AppendLine("            if (assets[" + i.ToString(CultureInfo.InvariantCulture) + "] == null) return false;");
            }
            sb.AppendLine("            var configs = new ConfigService();");
            for (int i = 0; i < tables.Count; i++)
            {
                TableDefinition table = tables[i];
                IndexDefinition index = table.Indexes.LastOrDefault();
                if (index == null)
                    throw new InvalidDataException(table.SourcePath + ": GameScheme resource initialization requires at least one non-empty {index} definition.");
                string rowType = RowTypeName(table, rootNamespace);
                string assetName = "assets[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                if (index.Columns.Count == 1)
                {
                    Column key = index.Columns[0];
                    sb.AppendLine("            configs.RegisterJsonByKey<" + rowType + ">(" + Quote(table.Name) + ", " + assetName +
                        ", row => (object)row." + key.Name + ", " + (table.RequireUniqueIndex ? "true" : "false") + ");");
                }
                else
                {
                    sb.AppendLine("            configs.RegisterCompositeJson<" + rowType + ">(" + Quote(table.Name) + ", " + assetName +
                        ", row => new ConfigCompositeKey(" + String.Join(", ", index.Columns.Select(x => "row." + x.Name).ToArray()) +
                        "), " + (table.RequireUniqueIndex ? "true" : "false") + ");");
                }
            }
            sb.AppendLine("            return Init(configs);");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
        }

        private static string IndexParameters(IndexDefinition index)
        {
            return String.Join(", ", index.Columns.Select(x => CSharpTypeFor(x.TypeName) + " " + Identifier(x.Name, false)).ToArray());
        }

        private static string IndexRowArguments(IndexDefinition index)
        {
            return String.Join(", ", index.Columns.Select(x => "row." + x.Name).ToArray());
        }

        private static string RowTypeName(TableDefinition table, string rootNamespace)
        {
            return rootNamespace + "." + table.Name + "." + table.ClassName;
        }

        private static string FieldToken(TableDefinition table)
        {
            return Identifier(table.Name, false).TrimStart('@');
        }

        private static string Quote(string value)
        {
            return "\"" + JsonEscape(value) + "\"";
        }

        private static void WriteJson(TableDefinition table, string path)
        {
            var sb = new StringBuilder();
            sb.Append("{\"rows\":[");
            for (int r = 0; r < table.Rows.Count; r++)
            {
                if (r > 0) sb.Append(',');
                CsvRecord row = table.Rows[r];
                sb.Append('{');
                for (int c = 0; c < table.Columns.Count; c++)
                {
                    if (c > 0) sb.Append(',');
                    Column column = table.Columns[c];
                    sb.Append('"').Append(JsonEscape(column.Name)).Append("\":");
                    WriteJsonValue(sb, column, row);
                }
                sb.Append('}');
            }
            sb.AppendLine("]}");
            File.WriteAllText(path, sb.ToString(), Utf8NoBom);
        }

        private static void WriteJsonValue(StringBuilder sb, Column column, CsvRecord row)
        {
            if (column.IsArray)
            {
                sb.Append('[');
                var values = new List<string>();
                foreach (int index in column.SourceIndices)
                {
                    string cell = Cell(row, index);
                    if (column.IsFixedArray && !column.IsDelimitedArray) values.Add(cell);
                    else if (!String.IsNullOrWhiteSpace(cell)) values.AddRange(cell.Split(new[] { '#' }, StringSplitOptions.RemoveEmptyEntries));
                }
                for (int i = 0; i < values.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    WriteScalar(sb, column.TypeName, values[i].Trim());
                }
                sb.Append(']');
                return;
            }
            WriteScalar(sb, column.TypeName, Cell(row, column.SourceIndices[0]));
        }

        private static void WriteScalar(StringBuilder sb, string type, string raw)
        {
            string value = raw.Trim();
            string t = type.ToLowerInvariant();
            if (t == "string" || t == "str") { sb.Append('"').Append(JsonEscape(raw)).Append('"'); return; }
            if (String.IsNullOrEmpty(value)) { sb.Append("0"); return; }
            if (t == "bool" || t == "boolean")
            {
                bool b;
                if (value == "1") b = true;
                else if (value == "0") b = false;
                else Boolean.TryParse(value, out b);
                sb.Append(b ? "true" : "false");
                return;
            }
            if (t == "float" || t == "single") sb.Append(Single.Parse(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture));
            else if (t == "double") sb.Append(Double.Parse(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture));
            else
            {
                // CSV numeric lexemes such as +0012 are accepted by the schema validator,
                // but they are not valid JSON numbers. Normalize them before writing JSON.
                decimal integer = Decimal.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
                sb.Append(integer.ToString("0", CultureInfo.InvariantCulture));
            }
        }

        private static List<CsvRecord> ParseCsv(string text)
        {
            var result = new List<CsvRecord>();
            var record = new CsvRecord { Line = 1 };
            var cell = new StringBuilder();
            bool quoted = false;
            int line = 1;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (quoted)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                        else quoted = false;
                    }
                    else
                    {
                        cell.Append(ch);
                        if (ch == '\n') line++;
                    }
                    continue;
                }
                if (ch == '"' && cell.Length == 0) { quoted = true; continue; }
                if (ch == ',') { record.Cells.Add(cell.ToString()); cell.Length = 0; continue; }
                if (ch == '\r' || ch == '\n')
                {
                    record.Cells.Add(cell.ToString()); cell.Length = 0;
                    result.Add(record);
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    line++;
                    record = new CsvRecord { Line = line };
                    continue;
                }
                cell.Append(ch);
            }
            if (quoted) throw new InvalidDataException("CSV ends inside a quoted field near line " + record.Line);
            if (cell.Length > 0 || record.Cells.Count > 0)
            {
                record.Cells.Add(cell.ToString());
                result.Add(record);
            }
            return result;
        }

        private static string ReadText(string path, string encodingName)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (encodingName.Equals("gbk", StringComparison.OrdinalIgnoreCase) || encodingName.Equals("936", StringComparison.OrdinalIgnoreCase))
                return Encoding.GetEncoding(936).GetString(bytes).TrimStart('\uFEFF');
            if (encodingName.Equals("utf8", StringComparison.OrdinalIgnoreCase) || encodingName.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                return StrictUtf8.GetString(bytes).TrimStart('\uFEFF');
            if (!encodingName.Equals("auto", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Unsupported --encoding value " + encodingName + ". Use auto, utf8 or gbk.");
            try { return StrictUtf8.GetString(bytes).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(936).GetString(bytes).TrimStart('\uFEFF'); }
        }

        private static string Cell(CsvRecord row, int index)
        {
            return row != null && index >= 0 && index < row.Cells.Count ? row.Cells[index] : String.Empty;
        }

        private static bool IsTruthy(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim();
            return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                   v.Equals("c", StringComparison.OrdinalIgnoreCase) || v.Equals("y", StringComparison.OrdinalIgnoreCase) ||
                   v.Equals("cs", StringComparison.OrdinalIgnoreCase) || v.Equals("sc", StringComparison.OrdinalIgnoreCase);
        }

        private static string Identifier(string value, bool upperFirst)
        {
            var sb = new StringBuilder();
            bool makeUpper = upperFirst;
            foreach (char ch in value)
            {
                if (Char.IsLetterOrDigit(ch) || ch == '_')
                {
                    if (sb.Length == 0 && Char.IsDigit(ch)) sb.Append('_');
                    sb.Append(makeUpper ? Char.ToUpperInvariant(ch) : ch);
                    makeUpper = false;
                }
                else makeUpper = true;
            }
            if (sb.Length == 0) throw new InvalidDataException("Cannot create a C# identifier from '" + value + "'.");
            string result = sb.ToString();
            if (IsKeyword(result)) result = "@" + result;
            return result;
        }

        private static bool IsKeyword(string value)
        {
            string[] words = { "class", "namespace", "public", "private", "protected", "internal", "string", "int", "float", "double", "bool", "byte", "short", "long", "uint", "ulong", "object", "base", "this", "new", "return", "void", "static", "event", "delegate", "enum", "struct", "interface", "using", "out", "ref", "in", "params", "null", "true", "false" };
            return words.Contains(value, StringComparer.Ordinal);
        }

        private static string JsonEscape(string value)
        {
            var sb = new StringBuilder();
            foreach (char ch in value)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string XmlEscape(string value)
        {
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        private static Exception Error(TableDefinition table, CsvRecord row, Column column, string message)
        {
            return new InvalidDataException(table.SourcePath + ":line " + (row == null ? "?" : row.Line.ToString(CultureInfo.InvariantCulture)) + ", field '" + column.SourceName + "': " + message);
        }

        private static void ValidateNamespace(string value)
        {
            foreach (string part in value.Split('.'))
            {
                if (Identifier(part, false) != part)
                    throw new ArgumentException("Invalid C# namespace '" + value + "'.");
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("NovaDataTool.exe " + GenerateCommand + " (--input <表文件或CSV目录> | --list-file <表清单>) --code-out <代码输出目录> --data-out <数据输出目录> [选项]");
            Console.WriteLine("选项：--namespace Nova.Generated.Config --filter c --encoding auto|utf8|gbk --recursive --validate-only --unique-index --unique-index-tables TableA,TableB");
            Console.WriteLine("表头标记支持 {name}、{type}、{desc}、{filter}、{array}、{arraytype}、{index}。");
            Console.WriteLine("输入支持 CSV、XLS 和 XLSX 工作簿。数组元素使用“#”分隔。旧命令 generate 仍可用。");
        }
    }
}
