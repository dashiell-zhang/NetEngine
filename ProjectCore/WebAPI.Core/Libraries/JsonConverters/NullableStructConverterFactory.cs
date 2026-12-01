using System.Text.Json;
using System.Text.Json.Serialization;

namespace WebAPI.Core.Libraries.JsonConverters;

/// <summary>
/// 为可空值类型创建支持空白字符串输入的 JSON 转换器
/// </summary>
public class NullableStructConverterFactory : JsonConverterFactory
{

    /// <summary>
    /// 判断目标类型是否为可空值类型
    /// </summary>
    public override bool CanConvert(Type typeToConvert) => Nullable.GetUnderlyingType(typeToConvert) is not null;


    /// <summary>
    /// 根据可空值类型的底层类型创建转换器
    /// </summary>
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {

        var underlyingType = Nullable.GetUnderlyingType(typeToConvert)
            ?? throw new ArgumentException("目标类型必须是可空值类型", nameof(typeToConvert));

        var converterType = typeof(NullableStructConverter<>).MakeGenericType(underlyingType);
        return (JsonConverter)Activator.CreateInstance(converterType)!;

    }


    private class NullableStructConverter<T> : JsonConverter<T?> where T : struct
    {


        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                if (string.IsNullOrEmpty(reader.GetString()) || string.IsNullOrWhiteSpace(reader.GetString()))
                {
                    return null;
                }
            }
            return JsonSerializer.Deserialize<T>(ref reader, options);
        }


        /// <summary>
        /// 按当前配置写入底层值或 JSON 空值
        /// </summary>
        public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
        {

            if (value.HasValue)
            {
                JsonSerializer.Serialize(writer, value.Value, options);
            }
            else
            {
                writer.WriteNullValue();
            }

        }


    }
}
