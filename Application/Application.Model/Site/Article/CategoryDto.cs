using System.ComponentModel.DataAnnotations;

namespace Application.Model.Site.Article;

/// <summary>
/// 栏目信息
/// </summary>
public class CategoryDto
{

    /// <summary>
    /// 读取记录时的行版本
    /// </summary>
    public uint RowVersion { get; set; }


    /// <summary>
    /// 标识ID
    /// </summary>
    public long Id { get; set; }



    /// <summary>
    /// 名称
    /// </summary>
    [Required(ErrorMessage = "名称不可以空")]
    public string Name { get; set; }



    /// <summary>
    /// 备注
    /// </summary>
    public string? Remark { get; set; }



    /// <summary>
    /// 排序
    /// </summary>
    public int Sort { get; set; }



    /// <summary>
    /// 父级信息
    /// </summary>
    public long? ParentId { get; set; }
    public string? ParentName { get; set; }



    /// <summary>
    /// 创建时间
    /// </summary>
    public DateTimeOffset CreateTime { get; set; }
}
