using System.ComponentModel.DataAnnotations;

namespace Application.Model.Site.Article;

/// <summary>
/// 创建栏目
/// </summary>
public class EditCategoryDto
{

    /// <summary>
    /// 打开表单时的行版本，更新时必传
    /// </summary>
    public uint? RowVersion { get; set; }


    /// <summary>
    /// 名称
    /// </summary>
    [Required(ErrorMessage = "名称不可以空")]
    public string Name { get; set; }



    /// <summary>
    /// 父级ID
    /// </summary>
    public long? ParentId { get; set; }



    /// <summary>
    /// 备注
    /// </summary>
    public string? Remark { get; set; }



    /// <summary>
    /// 排序
    /// </summary>
    public int Sort { get; set; }


}
