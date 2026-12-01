using System.ComponentModel.DataAnnotations;


namespace Application.Model.User.User;


public class EditUserDto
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
    /// 用户名
    /// </summary>
    [Required(ErrorMessage = "用户名不可以空")]
    public string UserName { get; set; }


    /// <summary>
    /// 手机号
    /// </summary>
    [Required(ErrorMessage = "手机号不可以空")]
    public string Phone { get; set; }


    /// <summary>
    /// 邮箱
    /// </summary>
    public string? Email { get; set; }


    /// <summary>
    /// 新增时必填的密码，编辑时留空保留原密码
    /// </summary>
    public string? Password { get; set; }



    /// <summary>
    /// 角色ID集合
    /// </summary>
    [MinLength(1, ErrorMessage = "至少选择一个角色")]
    public string[] RoleIds { get; set; } = [];

}
