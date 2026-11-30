using Common;
using DistributedLock;
using Microsoft.EntityFrameworkCore;
using Repository;

namespace Application.Service.User;

/// <summary>
/// 统一账户手机号的输入、绑定锁和占用检查
/// </summary>
internal static class UserPhoneBinding
{

    /// <summary>
    /// 获取必填手机号并去除首尾空白
    /// </summary>
    internal static string RequirePhone(string phone)
    {

        if (string.IsNullOrWhiteSpace(phone))
            throw new CustomException("手机号不可以空");

        return phone.Trim();

    }


    /// <summary>
    /// 串行处理同一目标手机号的绑定与自动注册
    /// </summary>
    internal static Task<IDistributedLockHandle> LockAsync(IDistributedLock distributedLock, string phone)
        => distributedLock.LockAsync("User:Phone:" + phone);


    /// <summary>
    /// 在持锁期间检查手机号是否属于其他有效账户
    /// </summary>
    internal static async Task EnsureAvailableAsync(DatabaseContext db, string phone, long? currentUserId = null)
    {

        if (await db.User.AnyAsync(user => user.Phone == phone && user.Id != currentUserId))
            throw new CustomException("手机号已被其他账户绑定");

    }

}
