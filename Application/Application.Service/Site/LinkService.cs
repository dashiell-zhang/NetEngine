using Application.Interface.Site;
using Application.Model.Shared;
using Application.Model.Site.Link;
using Common;
using IdentifierGenerator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Repository;
using SourceGenerator.Runtime.Attributes;

namespace Application.Service.Site;

/// <summary>
/// 提供友情链接查询和维护能力
/// </summary>
[RegisterService(typeof(ILinkService), Lifetime = ServiceLifetime.Scoped)]
public class LinkService(DatabaseContext db, IdService idService) : ILinkService
{


    /// <summary>
    /// 获取友情链接列表
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    public async Task<PageListDto<LinkDto>> GetLinkListAsync(PageRequestDto request)
    {
        PageListDto<LinkDto> result = new();

        var query = db.Link.AsQueryable();

        result.Total = await query.CountAsync();

        if (result.Total != 0)
        {
            var skip = request.Skip();
            if (skip >= result.Total)
            {
                result.List = [];
                return result;
            }

            result.List = await query.OrderBy(t => t.Sort).ThenByDescending(t => t.Id).Select(t => new LinkDto
            {
                Id = t.Id,
                RowVersion = t.RowVersion,
                Name = t.Name,
                Url = t.Url,
                Sort = t.Sort,
                CreateTime = t.CreateTime
            }).Skip(skip).Take(request.PageSize).ToListAsync();
        }

        return result;
    }


    /// <summary>
    /// 获取友情链接
    /// </summary>
    /// <param name="linkId">链接ID</param>
    /// <returns></returns>
    public Task<LinkDto?> GetLinkAsync(long linkId)
    {
        var link = db.Link.Where(t => t.Id == linkId).Select(t => new LinkDto
        {
            Id = t.Id,
            RowVersion = t.RowVersion,
            Name = t.Name,
            Url = t.Url,
            Sort = t.Sort,
            CreateTime = t.CreateTime
        }).FirstOrDefaultAsync();

        return link;
    }


    /// <summary>
    /// 创建友情链接
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="createLink"></param>
    /// <returns></returns>
    public async Task<long> CreateLinkAsync(long actorUserId, EditLinkDto createLink)
    {
        Repository.Database.Link link = new()
        {
            Id = idService.GetId(),
            Name = createLink.Name,
            Url = createLink.Url,
            CreateUserId = actorUserId,
            Sort = createLink.Sort
        };

        db.Link.Add(link);

        await db.SaveChangesAsync();

        return link.Id;
    }


    /// <summary>
    /// 更新友情链接
    /// </summary>
    /// <param name="linkId"></param>
    /// <param name="updateLink"></param>
    /// <returns></returns>
    public async Task<bool> UpdateLinkAsync(long linkId, EditLinkDto updateLink)
    {
        var link = await db.Link.Where(t => t.Id == linkId).FirstOrDefaultAsync();

        if (link != null)
        {
            link.EnsureRowVersion(updateLink.RowVersion);

            link.Name = updateLink.Name;
            link.Url = updateLink.Url;
            link.Sort = updateLink.Sort;

            await db.SaveChangesAsync();

            return true;
        }

        throw new CustomException("无效的 linkId");

    }


    /// <summary>
    /// 删除友情链接
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="id"></param>
    /// <returns></returns>
    public async Task<bool> DeleteLinkAsync(long actorUserId, long id)
    {
        var link = await db.Link.Where(t => t.Id == id).FirstOrDefaultAsync();

        if (link != null)
        {
            link.DeleteTime = DateTimeOffset.UtcNow;
            link.DeleteUserId = actorUserId;

            await db.SaveChangesAsync();

        }
        return true;
    }

}
