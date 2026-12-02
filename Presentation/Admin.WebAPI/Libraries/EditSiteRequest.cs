using Application.Model.Site.Site;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using WebAPI.Core.Libraries.JsonConverters;

namespace Admin.WebAPI.Libraries;

/// <summary>
/// 站点部分更新请求，空字符串清除原值，缺省或 null 跳过该字段
/// </summary>
public sealed class EditSiteRequest : SiteDto
{

    /// <summary>
    /// 仅为编辑请求的字符串字段保留显式空串
    /// </summary>
    internal static void ConfigureJson(JsonOptions options)
    {

        var json = options.JsonSerializerOptions;
        json.TypeInfoResolver = json.TypeInfoResolver!.WithAddedModifier(typeInfo =>
        {
            if (typeInfo.Type == typeof(EditSiteRequest))
            {
                var converter = new EditSiteStringConverter();
                foreach (var property in typeInfo.Properties.Where(property => property.PropertyType == typeof(string)))
                {
                    property.CustomConverter = converter;
                }
            }
        });

    }


    /// <summary>
    /// 接受清空字段的空串，其余输入沿用宿主规则
    /// </summary>
    private sealed class EditSiteStringConverter : StringConverter
    {

        /// <summary>
        /// 区分显式空串和仅由空白字符组成的字符串
        /// </summary>
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.TokenType == JsonTokenType.String && reader.ValueTextEquals(""u8) ? string.Empty : base.Read(ref reader, typeToConvert, options);

    }

}
