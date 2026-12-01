using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace WebAPI.Core.Libraries.Validators;

/// <summary>
/// 校验请求模型中的枚举值和标志位组合
/// </summary>
public class EnumValidator : IModelValidator
{

    /// <summary>
    /// 对未定义的枚举值或含未知标志位的组合返回验证错误
    /// </summary>
    public IEnumerable<ModelValidationResult> Validate(ModelValidationContext context)
    {

        if (context.Model is null)
        {
            return [];
        }

        var value = (Enum)context.Model;
        var enumType = value.GetType();
        if (Enum.IsDefined(enumType, value) || IsValidFlagCombination(value))
        {
            return [];
        }

        var propertyName = context.ModelMetadata.PropertyName;
        var message = propertyName == null
            ? $"The value {value} is invalid."
            : $"The value {value} in field {propertyName} is invalid.";
        return [new ModelValidationResult("", message)];

    }


    /// <summary>
    /// 检查非零组合的所有位是否都出现在已声明的标志中
    /// </summary>
    private static bool IsValidFlagCombination(Enum value)
    {

        var enumType = value.GetType();
        if (!enumType.IsDefined(typeof(FlagsAttribute), false))
        {
            return false;
        }

        var bits = GetBits(value);
        ulong allowedBits = 0;
        foreach (Enum flag in Enum.GetValues(enumType))
        {
            allowedBits |= GetBits(flag);
        }

        return bits != 0 && (bits & ~allowedBits) == 0;

    }


    /// <summary>
    /// 保留有符号枚举的符号位和无符号枚举的全部高位
    /// </summary>
    private static ulong GetBits(Enum value)
    {

        return value.GetTypeCode() == TypeCode.UInt64
            ? Convert.ToUInt64(value)
            : unchecked((ulong)Convert.ToInt64(value));

    }

}
