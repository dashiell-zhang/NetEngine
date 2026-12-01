using Application.Interface.Site;
using Application.Model.Shared;
using Application.Model.Site.Article;
using Application.Interface.Basic;
using Common;
using DistributedLock;
using IdentifierGenerator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Repository;
using Repository.Database;
using SourceGenerator.Runtime.Attributes;
using System.Data;

namespace Application.Service.Site;

/// <summary>
/// 提供栏目和文章业务管理能力
/// </summary>
[RegisterService(typeof(IArticleService), Lifetime = ServiceLifetime.Scoped)]
public class ArticleService(DatabaseContext db, IdService idService, IFileService fileService, IDistributedLock distLock) : IArticleService
{

    /// <summary>
    /// 获取栏目列表
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    public async Task<PageListDto<CategoryDto>> GetCategoryListAsync(PageRequestDto request)
    {

        PageListDto<CategoryDto> result = new();

        var query = db.Category.AsQueryable();

        result.Total = await query.CountAsync();

        if (result.Total != 0)
        {
            var skip = request.Skip();
            if (skip >= result.Total)
            {
                result.List = [];
                return result;
            }

            result.List = await query.OrderBy(t => t.Sort).ThenBy(t => t.Id).Select(t => new CategoryDto
            {
                Id = t.Id,
                RowVersion = t.RowVersion,
                Name = t.Name,
                Remark = t.Remark,
                Sort = t.Sort,
                ParentId = t.ParentId,
                ParentName = t.Parent!.Name,
                CreateTime = t.CreateTime
            }).Skip(skip).Take(request.PageSize).ToListAsync();
        }

        return result;
    }


    /// <summary>
    /// 获取栏目选择列表
    /// </summary>
    /// <returns></returns>
    public async Task<List<CategorySelectDto>> GetCategorySelectListAsync()
    {

        var rows = await db.Category.OrderBy(t => t.Sort).ThenBy(t => t.Id)
            .Select(t => new { t.Id, t.Name, t.ParentId }).ToListAsync();
        var children = rows.ToLookup(t => t.ParentId);
        return BuildChildren(null);

        List<CategorySelectDto> BuildChildren(long? parentId)
        {

            return children[parentId].Select(t => new CategorySelectDto
            {
                Id = t.Id,
                Name = t.Name,
                ChildList = BuildChildren(t.Id)
            }).ToList();

        }

    }



    /// <summary>
    /// 通过栏目Id 获取栏目信息 
    /// </summary>
    /// <param name="categoryId">栏目ID</param>
    /// <returns></returns>
    public Task<CategoryDto?> GetCategoryAsync(long categoryId)
    {
        var category = db.Category.Where(t => t.Id == categoryId).Select(t => new CategoryDto
        {
            Id = t.Id,
            RowVersion = t.RowVersion,
            Name = t.Name,
            Remark = t.Remark,
            Sort = t.Sort,
            ParentId = t.ParentId,
            ParentName = t.Parent!.Name,
            CreateTime = t.CreateTime
        }).FirstOrDefaultAsync();

        return category;
    }


    /// <summary>
    /// 创建栏目
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="createCategory"></param>
    /// <returns></returns>
    public async Task<long> CreateCategoryAsync(long actorUserId, EditCategoryDto createCategory)
    {

        await using var parentLock = createCategory.ParentId is long parentId ? await LockCategoryAsync(parentId) : null;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await EnsureParentCategoryExistsAsync(createCategory.ParentId);

        Category category = new()
        {
            Id = idService.GetId(),
            CreateUserId = actorUserId,
            Name = createCategory.Name,
            ParentId = createCategory.ParentId,
            Remark = createCategory.Remark,
            Sort = createCategory.Sort
        };

        db.Category.Add(category);

        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        return category.Id;

    }


    /// <summary>
    /// 更新栏目信息
    /// </summary>
    /// <param name="categoryId"></param>
    /// <param name="updateCategory"></param>
    /// <returns></returns>
    public async Task<bool> UpdateCategoryAsync(long categoryId, EditCategoryDto updateCategory)
    {

        await using var parentLock = updateCategory.ParentId is long parentId ? await LockCategoryAsync(parentId) : null;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var category = await db.Category.FirstOrDefaultAsync(t => t.Id == categoryId);

        if (category != null)
        {
            category.EnsureRowVersion(updateCategory.RowVersion);

            await EnsureParentCategoryExistsAsync(updateCategory.ParentId);

            if (updateCategory.ParentId == categoryId || await IsDescendantCategoryAsync(updateCategory.ParentId, categoryId))
            {
                throw new CustomException("父级栏目不能选择自身或子栏目");
            }

            category.Name = updateCategory.Name;
            category.ParentId = updateCategory.ParentId;
            category.Remark = updateCategory.Remark;
            category.Sort = updateCategory.Sort;

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return true;
        }

        throw new CustomException("无效的 categoryId");

    }


    /// <summary>
    /// 保存栏目引用和删除同一栏目时使用同一把业务锁
    /// </summary>
    private Task<IDistributedLockHandle> LockCategoryAsync(long categoryId) => distLock.LockAsync($"Site:Category:{categoryId}");


    /// <summary>
    /// 校验指定的父栏目存在且未被软删除
    /// </summary>
    private async Task EnsureParentCategoryExistsAsync(long? parentId)
    {

        if (parentId.HasValue && !await db.Category.AnyAsync(t => t.Id == parentId.Value))
        {
            throw new CustomException("父栏目不存在或已删除，请重新选择");
        }

    }


    /// <summary>
    /// 判断目标父级是否为当前栏目的子孙栏目
    /// </summary>
    /// <param name="targetParentId">目标父级栏目ID</param>
    /// <param name="categoryId">当前栏目ID</param>
    /// <returns></returns>
    private async Task<bool> IsDescendantCategoryAsync(long? targetParentId, long categoryId)
    {

        while (targetParentId != null)
        {
            if (targetParentId.Value == categoryId)
            {
                return true;
            }

            targetParentId = await db.Category.Where(t => t.Id == targetParentId.Value).Select(t => t.ParentId).FirstOrDefaultAsync();
        }

        return false;

    }


    /// <summary>
    /// 删除栏目
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="id"></param>
    /// <returns></returns>
    public async Task<bool> DeleteCategoryAsync(long actorUserId, long id)
    {

        await using var categoryLock = await LockCategoryAsync(id);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var category = await db.Category.FirstOrDefaultAsync(t => t.Id == id);

        if (category != null)
        {
            var isHaveChild = await db.Category.Where(t => t.ParentId == id).AnyAsync();
            if (isHaveChild)
            {
                throw new CustomException("当前栏目下存在子栏目，无法删除");
            }

            var isHaveArticle = await db.Article.Where(t => t.CategoryId == id).AnyAsync();
            if (isHaveArticle)
            {
                throw new CustomException("当前栏目下存在文章，无法删除");
            }

            category.DeleteTime = DateTimeOffset.UtcNow;
            category.DeleteUserId = actorUserId;

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return true;
        }
        else
        {
            return false;
        }

    }


    /// <summary>
    /// 获取文章列表
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    public async Task<PageListDto<ArticleDto>> GetArticleListAsync(PageRequestDto request)
    {
        PageListDto<ArticleDto> result = new();

        var query = db.Article.AsQueryable();

        result.Total = await query.CountAsync();

        if (result.Total != 0)
        {
            var skip = request.Skip();
            if (skip >= result.Total)
            {
                result.List = [];
                return result;
            }

            result.List = await query.OrderBy(t => t.Sort).ThenByDescending(t => t.Id).Select(t => new ArticleDto
            {
                Id = t.Id,
                RowVersion = t.RowVersion,
                CategoryId = t.CategoryId,
                CategoryName = t.Category.Name,
                Title = t.Title,
                Content = t.Content,
                Digest = t.Digest,
                IsRecommend = t.IsRecommend,
                IsDisplay = t.IsDisplay,
                Sort = t.Sort,
                ClickCount = t.ClickCount,
                CreateTime = t.CreateTime,
            }).Skip(skip).Take(request.PageSize).ToListAsync();

            var covers = await fileService.GetFileListsAsync("Article", "cover", result.List.Select(t => t.Id).ToArray());
            foreach (var article in result.List)
            {
                article.CoverImageList = covers.GetValueOrDefault(article.Id) ?? [];
            }
        }

        return result;
    }


    /// <summary>
    /// 通过文章ID 获取文章信息
    /// </summary>
    /// <param name="articleId">文章ID</param>
    /// <returns></returns>
    public async Task<ArticleDto?> GetArticleAsync(long articleId)
    {
        var article = await db.Article.Where(t => t.Id == articleId).Select(t => new ArticleDto
        {
            Id = t.Id,
            RowVersion = t.RowVersion,
            CategoryId = t.CategoryId,
            CategoryName = t.Category.Name,
            Title = t.Title,
            Content = t.Content,
            Digest = t.Digest,
            IsRecommend = t.IsRecommend,
            IsDisplay = t.IsDisplay,
            Sort = t.Sort,
            ClickCount = t.ClickCount,
            CreateTime = t.CreateTime,
        }).FirstOrDefaultAsync();

        if (article != null)
        {
            article.CoverImageList = await fileService.GetFileListAsync("Article", "cover", article.Id, true);
        }

        return article;
    }


    /// <summary>
    /// 解析文章表单中选择的栏目编号
    /// </summary>
    private static long ParseArticleCategoryId(string selectedCategoryId)
        => long.TryParse(selectedCategoryId, out var categoryId) ? categoryId : throw new CustomException("所选栏目不存在或已删除，请重新选择");


    /// <summary>
    /// 保存文章前确认所选栏目仍然有效
    /// </summary>
    private async Task EnsureArticleCategoryExistsAsync(long categoryId)
    {

        if (!await db.Category.AnyAsync(t => t.Id == categoryId))
        {
            throw new CustomException("所选栏目不存在或已删除，请重新选择");
        }

    }


    /// <summary>
    /// 创建文章
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="createArticle"></param>
    /// <param name="uploadKey">上传批次标识</param>
    /// <returns></returns>
    public async Task<long> CreateArticleAsync(long actorUserId, EditArticleDto createArticle, long uploadKey)
    {

        var categoryId = ParseArticleCategoryId(createArticle.CategoryId);
        await using var categoryLock = await LockCategoryAsync(categoryId);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await EnsureArticleCategoryExistsAsync(categoryId);
        Article article = new()
        {
            Id = idService.GetId(),
            CreateUserId = actorUserId,
            Title = createArticle.Title,
            Content = createArticle.Content,
            CategoryId = categoryId,
            IsRecommend = createArticle.IsRecommend,
            IsDisplay = createArticle.IsDisplay,
            Sort = createArticle.Sort,
            ClickCount = createArticle.ClickCount
        };

        if (string.IsNullOrEmpty(createArticle.Digest) && !string.IsNullOrEmpty(createArticle.Content))
        {
            string content = StringHelper.RemoveHtml(createArticle.Content);
            article.Digest = content.Length > 255 ? content[..255] : content;
        }
        else
        {
            article.Digest = createArticle.Digest!;
        }

        db.Article.Add(article);

        await fileService.SyncContentFilesAsync(actorUserId, "Article", uploadKey, article.Id, createArticle.ContentFileIdList ?? []);
        await fileService.SyncCoverFilesAsync(actorUserId, "Article", uploadKey, article.Id, []);

        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        return article.Id;

    }


    /// <summary>
    /// 更新文章信息
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="articleId"></param>
    /// <param name="updateArticle"></param>
    /// <param name="uploadKey">上传批次标识</param>
    /// <returns></returns>
    public async Task<bool> UpdateArticleAsync(long actorUserId, long articleId, EditArticleDto updateArticle, long uploadKey)
    {

        var categoryId = ParseArticleCategoryId(updateArticle.CategoryId);
        await using var categoryLock = await LockCategoryAsync(categoryId);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var article = await db.Article.Where(t => t.Id == articleId).FirstOrDefaultAsync();

        if (article != null)
        {
            article.EnsureRowVersion(updateArticle.RowVersion);

            await EnsureArticleCategoryExistsAsync(categoryId);
            article.CategoryId = categoryId;
            article.Title = updateArticle.Title;
            article.Content = updateArticle.Content;
            article.IsRecommend = updateArticle.IsRecommend;
            article.IsDisplay = updateArticle.IsDisplay;
            article.Sort = updateArticle.Sort;
            article.ClickCount = updateArticle.ClickCount;

            if (string.IsNullOrEmpty(updateArticle.Digest) && !string.IsNullOrEmpty(updateArticle.Content))
            {
                string content = StringHelper.RemoveHtml(updateArticle.Content);
                article.Digest = content.Length > 255 ? content[..255] : content;
            }
            else
            {
                article.Digest = updateArticle.Digest;
            }

            await fileService.SyncContentFilesAsync(actorUserId, "Article", uploadKey, article.Id, updateArticle.ContentFileIdList ?? []);
            await fileService.SyncCoverFilesAsync(actorUserId, "Article", uploadKey, article.Id, updateArticle.RemovedCoverFileIds);

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return true;
        }

        throw new CustomException("无效的 articleId");

    }


    /// <summary>
    /// 删除文章
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="id"></param>
    /// <returns></returns>
    public async Task<bool> DeleteArticleAsync(long actorUserId, long id)
    {
        var article = await db.Article.Where(t => t.Id == id).FirstOrDefaultAsync();

        if (article != null)
        {
            article.DeleteTime = DateTimeOffset.UtcNow;
            article.DeleteUserId = actorUserId;

            await fileService.SoftDeleteBusinessFilesAsync(actorUserId, "Article", article.Id);

            await db.SaveChangesAsync();
        }

        return true;
    }


}
