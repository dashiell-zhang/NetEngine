using System.Reflection;

namespace Common;

/// <summary>
/// 提供对象属性读取和比较能力
/// </summary>
public class PropertyHelper
{

    /// <summary>
    /// 反射得到实体类的字段名称和值
    /// </summary>
    public static Dictionary<object, object?> GetProperties<T>(T t) where T : notnull, new()
    {

        return GetColumnProperties(t.GetType()).ToDictionary(property => (object)property.Name, property => GetColumnValue(property, t));

    }


    /// <summary>
    /// 反射得到实体类的字段显示名称和值
    /// </summary>
    public static Dictionary<object, object?> GetPropertiesDisplayName<T>(T t) where T : notnull
    {

        return GetColumnProperties(t.GetType()).ToDictionary(property => (object)GetColumnDisplayName(property), property => GetColumnValue(property, t));

    }


    /// <summary>
    /// 按指定类型的属性顺序选取可导出的非索引属性
    /// </summary>
    internal static IEnumerable<PropertyInfo> GetColumnProperties(Type type)
    {

        return type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(property => property.CanRead && property.GetIndexParameters().Length == 0
                && (property.PropertyType.IsValueType || property.PropertyType.Name.StartsWith("String")));

    }


    /// <summary>
    /// 获取列的显示名称，未指定时使用属性名
    /// </summary>
    internal static string GetColumnDisplayName(PropertyInfo property)
    {

        var attribute = property.CustomAttributes.FirstOrDefault(attribute => attribute.AttributeType.Name == "DisplayNameAttribute");
        return attribute?.ConstructorArguments.FirstOrDefault().Value?.ToString() ?? property.Name;

    }


    /// <summary>
    /// 读取指定属性的值，保留日期时间列的毫秒格式
    /// </summary>
    internal static object? GetColumnValue(PropertyInfo property, object item)
    {

        var value = property.GetValue(item);
        return value is DateTime time
            ? time.ToString("yyyy/MM/dd HH:mm:ss.fff")
            : value;

    }


    /// <summary>
    /// 比较两个实体的值输出差异结果
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="original">原始值</param>
    /// <param name="after">修改后的值</param>
    /// <returns></returns>
    public static string ComparisonEntity<T>(T original, T after) where T : new()
    {
        var retValue = "";

        var fields = typeof(T).GetProperties().Where(t => t.CanRead && t.GetIndexParameters().Length == 0).ToArray();

        for (int i = 0; i < fields.Length; i++)
        {
            var pi = fields[i];

            object? oldObject = pi.GetValue(original);
            object? newObject = pi.GetValue(after);
            Type propertyType = Nullable.GetUnderlyingType(pi.PropertyType) ?? pi.PropertyType;

            if (!IsValueEquals(oldObject, newObject, propertyType))
            {

                retValue += pi.Name + ":";

                if (propertyType == typeof(bool))
                {
                    retValue += FormatBool(oldObject) + " -> ";
                    retValue += FormatBool(newObject) + "； \n";
                }
                else if (propertyType == typeof(DateTime))
                {
                    retValue += (oldObject is DateTime oldDateTime ? oldDateTime.ToString("yyyy-MM-dd") : "") + " ->";
                    retValue += (newObject is DateTime newDateTime ? newDateTime.ToString("yyyy-MM-dd") : "") + "； \n";
                }
                else
                {
                    retValue += (oldObject?.ToString() ?? "") + " -> ";
                    retValue += (newObject?.ToString() ?? "") + "； \n";
                }
            }
        }

        return retValue;

        static bool IsValueEquals(object? oldObject, object? newObject, Type propertyType)
        {
            if (oldObject == null || newObject == null)
            {
                return oldObject == null && newObject == null;
            }

            if (propertyType == typeof(decimal))
            {
                return Convert.ToDecimal(oldObject) == Convert.ToDecimal(newObject);
            }

            return oldObject.Equals(newObject);
        }

        static string FormatBool(object? value)
        {
            return value is bool boolValue ? (boolValue ? "是" : "否") : "";
        }
    }


    /// <summary>
    /// 判断一个类型是否是枚举或可为空的枚举
    /// </summary>
    /// <param name="type"></param>
    /// <returns></returns>
    public static bool IsEnumOrNullableEnum(Type type)
    {
        if (type.IsEnum)
        {
            return true;
        }
        else
        {
            Type underlyingType = Nullable.GetUnderlyingType(type)!;
            return underlyingType != null && underlyingType.IsEnum;
        }
    }

}
