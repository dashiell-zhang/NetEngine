using System.ComponentModel.DataAnnotations;

namespace Application.Model.Site.Article;

/// <summary>
/// 新增或编辑文章
/// </summary>
public class EditArticleDto
{

    /// <summary>
    /// 打开表单时的行版本，更新时必传
    /// </summary>
    public uint? RowVersion { get; set; }


    /// <summary>
    /// 类别ID
    /// </summary>
    [Required(ErrorMessage = "所属栏目不可以空")]
    public string CategoryId { get; set; }



    /// <summary>
    /// 标题
    /// </summary>
    [Required(ErrorMessage = "标题不可以空")]
    public string Title { get; set; }



    /// <summary>
    /// 内容
    /// </summary>
    public string? Content { get; set; }



    /// <summary>
    /// 正文当前引用的统一文件标识列表
    /// </summary>
    public List<long> ContentFileIdList { get; set; } = [];


    /// <summary>
    /// 本次编辑中明确移除的已保存封面文件标识
    /// </summary>
    public List<long> RemovedCoverFileIds { get; set; } = [];



    /// <summary>
    /// 是否推荐
    /// </summary>
    public bool IsRecommend { get; set; }



    /// <summary>
    /// 是否显示
    /// </summary>
    public bool IsDisplay { get; set; }



    /// <summary>
    /// 排序
    /// </summary>
    public int Sort { get; set; }



    /// <summary>
    /// 点击数
    /// </summary>
    public int ClickCount { get; set; }



    /// <summary>
    /// 摘要
    /// </summary>
    public string? Digest { get; set; }


}
