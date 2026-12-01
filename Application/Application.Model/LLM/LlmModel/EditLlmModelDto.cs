using System.ComponentModel.DataAnnotations;

namespace Application.Model.LLM.LlmModel;

/// <summary>
/// 编辑 LLM 模型配置
/// </summary>
public class EditLlmModelDto
{

    /// <summary>
    /// 打开表单时的行版本，更新时必传
    /// </summary>
    public uint? RowVersion { get; set; }


    /// <summary>
    /// 模型显示名称
    /// </summary>
    [Required(ErrorMessage = "名称不可以空")]
    public string Name { get; set; } = string.Empty;


    /// <summary>
    /// 模型标识
    /// </summary>
    [Required(ErrorMessage = "模型标识不可以空")]
    public string ModelId { get; set; } = string.Empty;


    /// <summary>
    /// API 端点地址
    /// </summary>
    [Required(ErrorMessage = "端点地址不可以空")]
    public string Endpoint { get; set; } = string.Empty;


    /// <summary>
    /// 接口密钥（为空则不修改）
    /// </summary>
    public string? ApiKey { get; set; }


    /// <summary>
    /// 协议类型（0=Chat, 1=Responses, 2=Anthropic）
    /// </summary>
    public int ProtocolType { get; set; }


    /// <summary>
    /// 是否启用
    /// </summary>
    public bool IsEnable { get; set; } = true;


    /// <summary>
    /// 备注
    /// </summary>
    public string? Remark { get; set; }

}
