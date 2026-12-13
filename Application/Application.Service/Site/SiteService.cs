using Application.Interface.Site;
using Application.Model.Site.Site;
using Common;
using IdentifierGenerator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Repository;
using SourceGenerator.Runtime.Attributes;

namespace Application.Service.Site;
/// <summary>
/// 提供站点信息查询与编辑能力
/// </summary>
[AutoProxy]
[RegisterService(typeof(ISiteService), Lifetime = ServiceLifetime.Scoped)]
public class SiteService(DatabaseContext db, IdService idService) : ISiteService
{

    /// <summary>
    /// 获取站点信息
    /// </summary>
    /// <returns></returns>
    public async Task<SiteDto> GetSiteAsync()
    {
        var kvList = await db.AppSetting.Where(t => t.Module == "Site").Select(t => new
        {
            t.Key,
            t.Value
        }).ToListAsync();

        SiteDto site = new()
        {
            WebUrl = kvList.Where(t => t.Key == "WebUrl").Select(t => t.Value).FirstOrDefault(),
            ManagerName = kvList.Where(t => t.Key == "ManagerName").Select(t => t.Value).FirstOrDefault(),
            ManagerAddress = kvList.Where(t => t.Key == "ManagerAddress").Select(t => t.Value).FirstOrDefault(),
            ManagerPhone = kvList.Where(t => t.Key == "ManagerPhone").Select(t => t.Value).FirstOrDefault(),
            ManagerEmail = kvList.Where(t => t.Key == "ManagerEmail").Select(t => t.Value).FirstOrDefault(),
            RecordNumber = kvList.Where(t => t.Key == "RecordNumber").Select(t => t.Value).FirstOrDefault(),
            SeoTitle = kvList.Where(t => t.Key == "SeoTitle").Select(t => t.Value).FirstOrDefault(),
            SeoKeywords = kvList.Where(t => t.Key == "SeoKeywords").Select(t => t.Value).FirstOrDefault()
                ?? kvList.Where(t => t.Key == "SeoKeyWords").Select(t => t.Value).FirstOrDefault(),
            SeoDescription = kvList.Where(t => t.Key == "SeoDescription").Select(t => t.Value).FirstOrDefault(),
            FootCode = kvList.Where(t => t.Key == "FootCode").Select(t => t.Value).FirstOrDefault()
        };

        return site;
    }


    /// <summary>
    /// 串行保存完整的站点信息
    /// </summary>
    /// <param name="editSite"></param>
    /// <returns></returns>
    [Trace(Name = "Site.Update")]
    [ConcurrencyLimit]
    public virtual async Task<bool> EditSiteAsync(SiteDto editSite)
    {

        await SetSiteInfoAsync("WebUrl", editSite.WebUrl);
        await SetSiteInfoAsync("ManagerName", editSite.ManagerName);
        await SetSiteInfoAsync("ManagerAddress", editSite.ManagerAddress);
        await SetSiteInfoAsync("ManagerPhone", editSite.ManagerPhone);
        await SetSiteInfoAsync("ManagerEmail", editSite.ManagerEmail);
        await SetSiteInfoAsync("RecordNumber", editSite.RecordNumber);
        await SetSiteInfoAsync("SeoTitle", editSite.SeoTitle);
        await SetSiteInfoAsync("SeoKeywords", editSite.SeoKeywords);
        await SetSiteInfoAsync("SeoDescription", editSite.SeoDescription);
        await SetSiteInfoAsync("FootCode", editSite.FootCode);

        await db.SaveChangesAsync();
        return true;

    }


    /// <summary>
    /// 在当前上下文中准备单项站点配置的变更
    /// </summary>
    /// <param name="key">站点配置键</param>
    /// <param name="value">待保存的值，为 null 时写入空字符串</param>
    private async Task SetSiteInfoAsync(string key, string? value)
    {

        value ??= string.Empty;
        var appSetting = await db.AppSetting.FirstOrDefaultAsync(t => t.Module == "Site" && t.Key == key);

        if (appSetting == null)
        {
            db.AppSetting.Add(new()
            {
                Id = idService.GetId(),
                Module = "Site",
                Key = key,
                Value = value
            });
        }
        else
        {
            appSetting.Value = value;
        }

    }

}
