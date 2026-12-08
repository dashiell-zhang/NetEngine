using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

#if !BROWSER
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
#endif

namespace Common;

/// <summary>
/// 提供DataTable、实体集合和Excel之间的数据转换能力
/// </summary>
public partial class DataHelper
{

    // 保留跳过空行前的工作表行号，随 DataRow 一起回收
    private static readonly ConditionalWeakTable<DataRow, StrongBox<int>> excelRowNumbers = new();

    /// <summary>
    /// 将datatable 转换成 实体List
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="table"></param>
    /// <returns></returns>
    public static List<T> DataTableToList<T>(DataTable table) where T : class, new()
    {
        if (table.Rows.Count == 0)
        {
            return [];
        }
        else
        {

            List<T> list = [];
            foreach (DataRow dr in table.Rows)
            {
                T model = Activator.CreateInstance<T>();

                foreach (DataColumn dc in dr.Table.Columns)
                {
                    PropertyInfo? pi = model.GetType().GetProperty(dc.ColumnName);

                    if (pi != null && pi.CanWrite && !dr.IsNull(dc))
                    {
                        SetPropertyValue(model, pi, dr, dc);
                    }
                }

                list.Add(model);
            }
            return list;
        }

    }


    /// <summary>
    /// 按属性名优先、显示名次之的顺序匹配表头，将数据行转换为实体列表
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="table"></param>
    /// <returns></returns>
    public static List<T> DataTableToListDisplayName<T>(DataTable table) where T : class, new()
    {

        if (table.Rows.Count == 0)
        {
            return [];
        }

        var modelType = typeof(T);
        var propertiesByDisplayName = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
        foreach (var property in modelType.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            propertiesByDisplayName.TryAdd(PropertyHelper.GetColumnDisplayName(property), property);
        }

        var mappedColumns = new List<(DataColumn Column, PropertyInfo Property)>(table.Columns.Count);
        foreach (DataColumn column in table.Columns)
        {
            var property = modelType.GetProperty(column.ColumnName) ?? propertiesByDisplayName.GetValueOrDefault(column.ColumnName);
            if (property is { CanWrite: true })
            {
                mappedColumns.Add((column, property));
            }
        }

        var list = new List<T>(table.Rows.Count);
        foreach (DataRow row in table.Rows)
        {
            var model = new T();
            foreach (var (column, property) in mappedColumns)
            {
                if (!row.IsNull(column))
                {
                    SetPropertyValue(model, property, row, column);
                }
            }
            list.Add(model);
        }

        return list;

    }


    /// <summary>
    /// 通过枚举的描述获取枚举值
    /// </summary>
    /// <param name="enumType"></param>
    /// <param name="description"></param>
    /// <returns></returns>
    private static object? GetEnumValueFromDescription(Type enumType, string description)
    {
        foreach (var field in enumType.GetFields())
        {
            if (Attribute.GetCustomAttribute(field, typeof(DescriptionAttribute)) is DescriptionAttribute attribute && attribute.Description == description)
                return Enum.Parse(enumType, field.Name);
        }

        return null;
    }


    /// <summary>
    /// 将单元格赋给实体属性，整数属性拒绝带小数部分的数值
    /// </summary>
    private static void SetPropertyValue<T>(T model, PropertyInfo pi, DataRow row, DataColumn column) where T : class
    {

        object drValue = row[column];
        Type propertyType = pi.PropertyType;
        Type targetType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
        if (drValue is TimeOnly or DateTimeOffset && drValue.GetType() == targetType)
        {
            pi.SetValue(model, drValue);
            return;
        }

        bool isNullable = Nullable.GetUnderlyingType(propertyType) != null || !propertyType.IsValueType;
        string drValueStr = $"{drValue}".Trim();

        if (string.IsNullOrWhiteSpace(drValueStr))
        {
            if (isNullable)
            {
                pi.SetValue(model, null, null);
            }

            return;
        }

        object? value;

        if (targetType == typeof(string))
        {
            value = drValueStr;
        }
        else if (targetType.IsEnum)
        {
            value = GetEnumValue(targetType, drValueStr);
        }
        else if (targetType == typeof(Guid))
        {
            value = Guid.Parse(drValueStr);
        }
        else if (targetType == typeof(DateOnly))
        {
            value = drValue is DateTime dateTime ? DateOnly.FromDateTime(dateTime) : DateOnly.Parse(drValueStr, CultureInfo.CurrentCulture);
        }
        else if (targetType == typeof(TimeOnly))
        {
            value = drValue is DateTime dateTime ? TimeOnly.FromDateTime(dateTime) : TimeOnly.Parse(drValueStr, CultureInfo.CurrentCulture);
        }
        else if (targetType == typeof(DateTimeOffset))
        {
            value = drValue is DateTime dateTime ? new DateTimeOffset(dateTime) : DateTimeOffset.Parse(drValueStr, CultureInfo.CurrentCulture);
        }
        else
        {
            if (Type.GetTypeCode(targetType) is >= TypeCode.SByte and <= TypeCode.UInt64 && drValue switch
            {
                double number => !double.IsInteger(number),
                float number => !float.IsInteger(number),
                decimal number => !decimal.IsInteger(number),
                _ => false
            })
            {
                int rowNumber = excelRowNumbers.TryGetValue(row, out var sourceRow) ? sourceRow.Value : row.Table.Rows.IndexOf(row) + 1;
                throw new CustomException($"第 {rowNumber} 行，列“{column.ColumnName}”的值“{drValueStr}”必须是整数");
            }
            value = Convert.ChangeType(drValue, targetType, CultureInfo.CurrentCulture);
        }

        pi.SetValue(model, value, null);

        static object GetEnumValue(Type enumType, string value)
        {
            if (int.TryParse(value, out int drValueInt))
            {
                return Enum.ToObject(enumType, drValueInt);
            }

            if (Enum.TryParse(enumType, value, out object? enumValueTemp))
            {
                return enumValueTemp!;
            }

            var enumValue = GetEnumValueFromDescription(enumType, value);

            if (enumValue != null)
            {
                return enumValue;
            }

            throw new Exception($"无法转换枚举：{value} => {enumType.FullName}");
        }

    }


    /// <summary>
    /// 实体List 转 datatable
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="list"></param>
    /// <returns></returns>
    public static DataTable? ListToDataTable<T>(IList<T> list)
        where T : class
    {
        if (list == null || list.Count <= 0)
        {
            return null;
        }
        DataTable dt = new(typeof(T).Name);
        DataColumn column;
        DataRow row;

        PropertyInfo[] myPropertyInfo = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance);

        int length = myPropertyInfo.Length;
        bool createColumn = true;

        foreach (T t in list)
        {
            if (t == null)
            {
                continue;
            }

            row = dt.NewRow();
            for (int i = 0; i < length; i++)
            {
                PropertyInfo pi = myPropertyInfo[i];
                string name = pi.Name;
                if (createColumn)
                {
                    column = new(name, Nullable.GetUnderlyingType(pi.PropertyType) ?? pi.PropertyType);
                    dt.Columns.Add(column);
                }

                row[name] = pi.GetValue(t, null) ?? DBNull.Value;
            }

            if (createColumn)
            {
                createColumn = false;
            }

            dt.Rows.Add(row);
        }
        return dt;

    }

#if !BROWSER
    /// <summary>
    /// 将首个工作表导入 DataTable，有表头时按表头建列，无表头时按全表最右侧非空单元格建列
    /// </summary>
    /// <param name="filePath">excel路径</param>
    /// <param name="isHaveColumnName">是否包含列名</param>
    /// <returns>返回datatable</returns>
    public static DataTable? ExcelToDataTable(string filePath, bool isHaveColumnName)
    {

        string extension = Path.GetExtension(filePath);

        using var fs = File.OpenRead(filePath);
        using IWorkbook workbook = extension.ToLowerInvariant() switch
        {
            ".xlsx" => new XSSFWorkbook(fs),
            ".xls" => new HSSFWorkbook(fs),
            _ => throw new ArgumentException("文件格式不支持，仅支持.xls和.xlsx格式", nameof(filePath))
        };

        if (workbook.NumberOfSheets == 0)
        {
            return null;
        }

        ISheet sheet = workbook.GetSheetAt(0);
        IRow? headerRow = isHaveColumnName ? sheet.GetRow(0) : null;

        int cellCount = 0;
        if (isHaveColumnName)
        {
            if (headerRow == null)
            {
                return new DataTable();
            }
            cellCount = GetEffectiveColumnCount(headerRow, 0);
        }
        else
        {
            foreach (IRow row in sheet)
            {
                cellCount = GetEffectiveColumnCount(row, cellCount);
            }
        }

        DataTable dataTable = new();
        List<int> sourceColumnIndexes = [];
        DataFormatter formatter = new(CultureInfo.CurrentCulture);

        for (int cellIndex = 0; cellIndex < cellCount; cellIndex++)
        {
            string columnName;

            if (headerRow != null)
            {
                var headerCell = headerRow.GetCell(cellIndex);
                columnName = headerCell == null ? string.Empty : formatter.FormatCellValue(headerCell).Trim();

                if (string.IsNullOrWhiteSpace(columnName))
                {
                    continue;
                }
            }
            else
            {
                columnName = $"column{cellIndex + 1}";
            }

            if (dataTable.Columns.Contains(columnName))
            {
                throw new InvalidDataException($"Excel表头存在重复列：{columnName}");
            }

            dataTable.Columns.Add(new DataColumn(columnName, typeof(object)));
            sourceColumnIndexes.Add(cellIndex);
        }

        int startRow = isHaveColumnName ? 1 : 0;

        for (int rowIndex = startRow; rowIndex <= sheet.LastRowNum; rowIndex++)
        {
            IRow? row = sheet.GetRow(rowIndex);

            if (row == null || !sourceColumnIndexes.Any(t => IsCellHasValue(row.GetCell(t))))
            {
                continue;
            }

            DataRow dataRow = dataTable.NewRow();

            for (int dataColumnIndex = 0; dataColumnIndex < sourceColumnIndexes.Count; dataColumnIndex++)
            {
                var cell = row.GetCell(sourceColumnIndexes[dataColumnIndex]);
                dataRow[dataColumnIndex] = GetCellValue(cell);
            }

            dataTable.Rows.Add(dataRow);
            excelRowNumbers.Add(dataRow, new StrongBox<int>(rowIndex + 1));
        }

        return dataTable;

        // 只检查已知列宽右侧的单元格，忽略尾部空白和仅设置了格式的单元格
        static int GetEffectiveColumnCount(IRow row, int knownColumnCount)
        {

            for (int count = row.LastCellNum; count > knownColumnCount; count--)
            {
                if (IsCellHasValue(row.GetCell(count - 1)))
                {
                    return count;
                }
            }
            return knownColumnCount;

        }

        //判断单元格是否包含有效值
        static bool IsCellHasValue(ICell? cell)
        {
            if (cell == null)
            {
                return false;
            }

            return cell.CellType switch
            {
                CellType.Blank => false,
                CellType.String => !string.IsNullOrWhiteSpace(cell.StringCellValue),
                CellType.Formula => !string.IsNullOrWhiteSpace(cell.ToString()),
                _ => true
            };
        }


        static object GetCellValue(ICell? cell)
        {
            if (cell == null)
            {
                return string.Empty;
            }

            return cell.CellType switch
            {
                CellType.Boolean => cell.BooleanCellValue,
                CellType.Blank => string.Empty,
                CellType.Numeric => DateUtil.IsCellDateFormatted(cell) ? cell.DateCellValue.HasValue ? cell.DateCellValue.Value : string.Empty : cell.NumericCellValue,
                CellType.Formula => GetFormulaCellValue(cell),
                CellType.String => cell.StringCellValue,
                CellType.Error => string.Empty,
                _ => cell.ToString() ?? string.Empty
            };
        }


        /// <summary>
        /// 获取公式单元格缓存结果
        /// </summary>
        static object GetFormulaCellValue(ICell cell)
        {
            return cell.CachedFormulaResultType switch
            {
                CellType.Boolean => cell.BooleanCellValue,
                CellType.Numeric => DateUtil.IsCellDateFormatted(cell) ? cell.DateCellValue.HasValue ? cell.DateCellValue.Value : "" : cell.NumericCellValue,
                CellType.String => cell.StringCellValue,
                CellType.Blank => "",
                CellType.Error => "",
                _ => cell.ToString() ?? ""
            };
        }

    }


    /// <summary>
    /// 按声明类型的属性名导出 Excel
    /// </summary>
    public static byte[] ListToExcel<T>(List<T> list) where T : notnull, new()
        => ExportList(list, useDisplayNames: false);


    /// <summary>
    /// 按声明类型的属性显示名称导出 Excel
    /// </summary>
    public static byte[] ListToExcelDisplayName<T>(List<T> list) where T : notnull, new()
        => ExportList(list, useDisplayNames: true);


    /// <summary>
    /// 从声明类型确定一次列名和属性，按同一顺序写入表头及各行数据
    /// </summary>
    private static byte[] ExportList<T>(List<T> list, bool useDisplayNames) where T : notnull
    {

        var columns = PropertyHelper.GetColumnProperties(typeof(T))
            .ToDictionary(property => useDisplayNames ? PropertyHelper.GetColumnDisplayName(property) : property.Name);
        using XSSFWorkbook book = new();
        var sheet = book.CreateSheet("Sheet1");
        var header = sheet.CreateRow(0);
        int columnIndex = 0;
        foreach (var name in columns.Keys)
        {
            header.CreateCell(columnIndex++).SetCellValue(name);
        }

        int rowIndex = 1;
        foreach (var item in list)
        {
            var row = sheet.CreateRow(rowIndex++);
            columnIndex = 0;
            foreach (var property in columns.Values)
            {
                ToExcelSetValue(row, columnIndex++, PropertyHelper.GetColumnValue(property, item));
            }
        }

        using MemoryStream stream = new();
        book.Write(stream);
        return stream.ToArray();

    }


    /// <summary>
    /// 按模板列顺序导出 Excel，字段支持按实际对象类型读取嵌套属性
    /// </summary>
    public static byte[] ListToExcel<T>(List<T> list, ExcelTemplate excelTemplate) where T : notnull, new()
    {

        using XSSFWorkbook book = new();
        ISheet sheet = book.CreateSheet("Sheet1");
        IRow headerRow = sheet.CreateRow(0);
        var columnReaders = new List<Func<T, object?>>(excelTemplate.ColumnList.Count);
        var propertiesByType = new Dictionary<Type, Dictionary<string, PropertyInfo>>();

        for (int columnIndex = 0; columnIndex < excelTemplate.ColumnList.Count; columnIndex++)
        {
            var column = excelTemplate.ColumnList[columnIndex];
            headerRow.CreateCell(columnIndex).SetCellValue(column.Title);
            if (list.Count == 0) continue;

            var field = column.Field;
            if (field.Contains('.'))
            {
                var path = field.Split('.');
                columnReaders.Add(item =>
                {
                    object? value = item;
                    foreach (var segment in path)
                    {
                        if (value == null) return null;
                        var property = FindProperty(value.GetType(), segment) ?? throw new Exception(field + "字段不存在");
                        value = property.GetValue(value);
                    }
                    return value;
                });
            }
            else
            {
                var property = FindProperty(typeof(T), field);
                columnReaders.Add(item => (property ?? throw new Exception(field + "字段不存在")).GetValue(item));
            }
        }

        int rowIndex = 1;
        foreach (var item in list)
        {
            IRow dataRow = sheet.CreateRow(rowIndex++);
            for (int cellIndex = 0; cellIndex < columnReaders.Count; cellIndex++)
            {
                ToExcelSetValue(dataRow, cellIndex, columnReaders[cellIndex](item));
            }
        }

        using MemoryStream ms = new();
        book.Write(ms);
        return ms.ToArray();


        // 每种类型只枚举一次公开属性，忽略大小写重名时取首个属性
        PropertyInfo? FindProperty(Type type, string name)
        {

            if (!propertiesByType.TryGetValue(type, out var properties))
            {
                properties = new Dictionary<string, PropertyInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in type.GetProperties())
                {
                    properties.TryAdd(property.Name, property);
                }
                propertiesByType.Add(type, properties);
            }
            return properties.GetValueOrDefault(name);

        }

    }


    /// <summary>
    /// 表示Excel导出模板
    /// </summary>
    public class ExcelTemplate
    {

        /// <summary>
        /// 列的集合
        /// </summary>
        public List<ColumnProperty> ColumnList { get; set; } = [];


        /// <summary>
        /// 表示Excel模板列
        /// </summary>
        public class ColumnProperty
        {

            /// <summary>
            /// 标题
            /// </summary>
            public string Title { get; set; } = string.Empty;


            /// <summary>
            /// 字段名
            /// </summary>
            public string Field { get; set; } = string.Empty;

        }
    }


    /// <summary>
    /// 将属性值写入Excel单元格
    /// </summary>
    /// <param name="dataRow">目标数据行</param>
    /// <param name="cellIndex">目标单元格索引</param>
    /// <param name="propertyValue">待写入的属性值</param>
    private static void ToExcelSetValue(IRow dataRow, int cellIndex, object? propertyValue)
    {
        if (propertyValue != null)
        {
            var cell = dataRow.CreateCell(cellIndex);

            if (propertyValue.GetType() == typeof(double))
            {
                cell.SetCellValue((double)propertyValue);
            }
            else if (propertyValue.GetType() == typeof(int))
            {
                cell.SetCellValue((int)propertyValue);
            }
            else if (propertyValue.GetType() == typeof(uint))
            {
                cell.SetCellValue((uint)propertyValue);
            }
            else if (propertyValue.GetType() == typeof(long))
            {
                long value = (long)propertyValue;

                if (value is >= -999999999999999 and <= 999999999999999)
                {
                    cell.SetCellValue((double)value);
                }
                else
                {
                    cell.SetCellValue(value.ToString(CultureInfo.InvariantCulture));
                }
            }
            else if (propertyValue.GetType() == typeof(ulong))
            {
                ulong value = (ulong)propertyValue;

                if (value <= 999999999999999)
                {
                    cell.SetCellValue((double)value);
                }
                else
                {
                    cell.SetCellValue(value.ToString(CultureInfo.InvariantCulture));
                }
            }
            else if (propertyValue.GetType() == typeof(decimal))
            {
                decimal value = (decimal)propertyValue;
                string decimalText = value.ToString(CultureInfo.InvariantCulture);
                string significantDigits = decimalText.TrimStart('-').Replace(".", "").TrimStart('0').TrimEnd('0');

                if (significantDigits.Length <= 15)
                {
                    cell.SetCellValue((double)value);
                }
                else
                {
                    cell.SetCellValue(decimalText);
                }
            }
            else if (propertyValue.GetType() == typeof(float))
            {
                cell.SetCellValue((float)propertyValue);
            }
            else if (propertyValue.GetType() == typeof(DateTimeOffset))
            {
                DateTimeOffset chinaTime = TimeZoneInfo.ConvertTime(((DateTimeOffset)propertyValue).ToUniversalTime(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai"));
                cell.SetCellValue(chinaTime.ToString("yyyy/MM/dd HH:mm:ss"));
            }
            else if (propertyValue.GetType() == typeof(DateTime))
            {
                cell.SetCellValue(((DateTime)propertyValue).ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture));
            }
            else if (propertyValue.GetType() == typeof(bool))
            {
                cell.SetCellValue((bool)propertyValue);
            }
            else
            {
                cell.SetCellValue(propertyValue.ToString());
            }
        }
        else
        {
            dataRow.CreateCell(cellIndex).SetCellValue("");
        }
    }
#endif
}
