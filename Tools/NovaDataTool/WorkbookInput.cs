using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ExcelDataReader;

namespace NovaDataTool
{
    internal static class WorkbookInput
    {
        public static bool IsWorkbook(string path)
        {
            string extension = Path.GetExtension(path);
            return String.Equals(extension, ".xls", StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase);
        }

        // Each workbook contributes one table selected by its filename. Other sheets can
        // contain notes, translations or unrelated planning data.
        public static List<CsvRecord> Read(string path)
        {
            try
            {
                using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = ExcelReaderFactory.CreateReader(stream))
                {
                    do
                    {
                        if (!String.Equals(reader.VisibleState, "visible", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var records = new List<CsvRecord>();
                        int line = 0;
                        while (reader.Read())
                        {
                            var record = new CsvRecord { Line = ++line };
                            for (int i = 0; i < reader.FieldCount; i++)
                            {
                                var error = reader.GetCellError(i);
                                if (error != null)
                                    throw new InvalidDataException(reader.Name + " row " + line +
                                        ", column " + (i + 1) + ": Excel error " + error);
                                object value = reader.GetValue(i);
                                if (value is double)
                                    record.Cells.Add(((double)value).ToString("R", CultureInfo.InvariantCulture));
                                else
                                    record.Cells.Add(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
                            }
                            records.Add(record);
                        }
                        return records;
                    } while (reader.NextResult());
                    throw new InvalidDataException("No visible worksheet.");
                }
            }
            catch (Exception ex)
            {
                throw new InvalidDataException(path + ": failed to read workbook: " + ex.Message, ex);
            }
        }
    }
}
