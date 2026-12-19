using Application.Interface;
using global::QueueTask.Database;
using Application.Model.AppSetting;
using Application.Model.Authorize;
using Application.Model.Message;
using Application.Service.TaskCenter;
using Application.Service.User;
using Common;
using DistributedLock;
using IdentifierGenerator;
using Microsoft.AspNetCore.Cryptography.KeyDerivation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Repository;
using Repository.Database;
using SourceGenerator.Runtime.Attributes;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace Application.Service;

/// <summary>
/// 提供登录、Token、密码和功能授权能力
/// </summary>
[RegisterService(typeof(IAuthorizeService), Lifetime = ServiceLifetime.Scoped)]
public class AuthorizeService(DatabaseContext db, IDistributedCache distributedCache, IdService idService, IConfiguration configuration, IHttpClientFactory httpClientFactory, IDistributedLock distLock, QueueTaskProducer<DatabaseContext> queueTaskService) : IAuthorizeService
{


    private readonly HttpClient httpClient = httpClientFactory.CreateClient();


    /// <summary>
    /// 获取公钥
    /// </summary>
    /// <returns></returns>
    public string? GetPublicKey()
    {
        try
        {
            var rsaSetting = configuration.GetRequiredSection("RSA").Get<RSASetting>();

            return rsaSetting?.PublicKey;
        }
        catch
        {
            throw new CustomException("RSA公钥加载异常");
        }
    }


    /// <summary>
    /// 获取Token认证信息
    /// </summary>
    /// <param name="login"></param>
    /// <returns></returns>
    public async Task<string?> GetTokenAsync(GetTokenDto login)
    {
        var userList = await db.User.Where(t => t.UserName == login.UserName).Select(t => new { t.Id, t.Password }).ToListAsync();

        var user = userList.Where(t => t.Password == Convert.ToBase64String(KeyDerivation.Pbkdf2(login.Password, Encoding.UTF8.GetBytes(t.Id.ToString()), KeyDerivationPrf.HMACSHA256, 1000, 32))).FirstOrDefault();

        if (user != null)
        {
            return await GetTokenByUserIdAsync(user.Id);
        }
        else
        {
            throw new CustomException("用户名或密码错误");
        }
    }


    /// <summary>
    /// 通过微信小程序Code获取Token认证信息
    /// </summary>
    /// <param name="login"></param>
    /// <returns></returns>
    public async Task<string?> GetTokenByWeiXinMiniAppAsync(GetTokenByWeiXinAppDto login)
    {
        var (openId, sessionKey) = await GetWeiXinMiniAppOpenIdAndSessionKeyAsync(login.AppId, login.Code);

        var userIdQuery = db.UserBindExternal.Where(t => t.AppName == "WeiXinMiniApp" && t.AppId == login.AppId && t.OpenId == openId).Select(t => t.User.Id);

        var userId = await userIdQuery.FirstOrDefaultAsync();

        if (userId == default)
        {

            await using (await distLock.LockAsync("GetTokenByWeiXinMiniAppCode" + openId))
            {

                userId = await userIdQuery.FirstOrDefaultAsync();

                if (userId == default)
                {
                    string userName = DateTime.UtcNow.ToString() + "微信小程序新用户";

                    //注册一个只有基本信息的账户出来
                    Repository.Database.User user = new()
                    {
                        Id = idService.GetId(),
                        Name = userName,
                        UserName = Guid.NewGuid().ToString(),
                        Phone = ""
                    };
                    user.Password = Convert.ToBase64String(KeyDerivation.Pbkdf2(Guid.NewGuid().ToString(), Encoding.UTF8.GetBytes(user.Id.ToString()), KeyDerivationPrf.HMACSHA256, 1000, 32));

                    db.User.Add(user);

                    UserBindExternal userBind = new()
                    {
                        Id = idService.GetId(),
                        UserId = user.Id,
                        AppName = "WeiXinMiniApp",
                        AppId = login.AppId,
                        OpenId = openId
                    };

                    db.UserBindExternal.Add(userBind);

                    await db.SaveChangesAsync();

                    userId = user.Id;
                }

            }

        }

        if (userId != default)
        {
            return await GetTokenByUserIdAsync(userId);

        }
        else
        {
            throw new CustomException("获取Token失败");
        }
    }


    /// <summary>
    /// 利用手机号和短信验证码获取Token认证信息
    /// </summary>
    /// <param name="login"></param>
    /// <returns></returns>
    public async Task<string?> GetTokenBySMSAsync(GetTokenBySMSDto login)
    {

        var phone = UserPhoneBinding.RequirePhone(login.Phone);
        string key = "VerifyPhone_" + phone;

        var code = await distributedCache.GetStringAsync(key);

        if (string.IsNullOrEmpty(code) || code != login.VerifyCode)
            throw new CustomException("短信验证码错误");

        var userIds = db.User.Where(t => t.Phone == phone).Select(t => t.Id);
        var userId = await userIds.FirstOrDefaultAsync();
        if (userId == default)
        {
            await using var phoneLock = await UserPhoneBinding.LockAsync(distLock, phone);
            userId = await userIds.FirstOrDefaultAsync();
            if (userId == default)
            {
                //注册一个只有基本信息的账户出来
                string userName = DateTime.UtcNow.ToString() + "手机短信新用户";

                Repository.Database.User user = new()
                {
                    Id = idService.GetId(),
                    Name = userName,
                    UserName = Guid.NewGuid().ToString(),
                    Phone = phone
                };
                user.Password = Convert.ToBase64String(KeyDerivation.Pbkdf2(Guid.NewGuid().ToString(), Encoding.UTF8.GetBytes(user.Id.ToString()), KeyDerivationPrf.HMACSHA256, 1000, 32));

                db.User.Add(user);

                await db.SaveChangesAsync();

                userId = user.Id;
            }
        }

        return await GetTokenByUserIdAsync(userId);

    }


    /// <summary>
    /// 获取授权功能列表
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="sign">模块标记</param>
    /// <returns></returns>
    public async Task<Dictionary<string, string>> GetFunctionListAsync(long actorUserId, string? sign)
    {

        var roleIds = await db.UserRole.AsNoTracking().Where(t => t.UserId == actorUserId).Select(t => t.RoleId).ToListAsync();

        var query = db.FunctionAuthorize.Where(t => roleIds.Contains(t.RoleId!.Value) || t.UserId == actorUserId);

        if (sign != null)
        {
            query = query.Where(t => t.Function.Sign == sign);
        }

        var kvList = (await query.Select(t => new
        {
            Key = t.Function.Sign,
            Value = t.Function.Name
        }).ToListAsync()).DistinctBy(t => t.Key).ToList();

        var keyValues = kvList.ToDictionary(item => item.Key, item => item.Value);

        return keyValues;
    }


    /// <summary>
    /// 保存手机验证码后提交短信任务，入队失败时撤销本次验证码
    /// </summary>
    /// <param name="sendVerifyCode">验证码申请</param>
    /// <returns>短信任务已入队</returns>
    public async Task<bool> SendSMSVerifyCodeAsync(SendSMSVerifyCodeDto sendVerifyCode)
    {

        var phone = UserPhoneBinding.RequirePhone(sendVerifyCode.Phone);
        string key = "VerifyPhone_" + phone;
        var validity = TimeSpan.FromMinutes(5);
        await using var sendLock = await distLock.LockAsync(key, validity);

        if (await distributedCache.GetStringAsync(key) != null)
        {
            throw new CustomException("请勿频繁获取验证码！");
        }

        string code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        SendSMSDto sendSMS = new()
        {
            SignName = "",
            Phone = phone,
            TemplateCode = "",
            TemplateParams = new() { ["code"] = code },
            VerifyCodeExpiresAt = DateTimeOffset.UtcNow.Add(validity)
        };

        await distributedCache.SetStringAsync(key, code, new DistributedCacheEntryOptions { AbsoluteExpiration = sendSMS.VerifyCodeExpiresAt });
        try
        {
            await queueTaskService.CreateSingleAsync("MessageTask.SendSMS", sendSMS);
        }
        catch (Exception enqueueError)
        {
            try
            {
                // 确认仍持有锁，避免慢请求删除后续申请的验证码
                if (!await distLock.RenewAsync(sendLock, validity))
                    throw new InvalidOperationException("无法确认短信发送锁仍归当前请求持有，已跳过验证码清理");

                await distributedCache.RemoveAsync(key);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException("短信任务入队失败，撤销验证码时也发生错误", enqueueError, cleanupError);
            }
            throw;
        }

        return true;

    }


    /// <summary>
    /// 核对当前验证码，并在缓存读取结束后再次检查发送期限
    /// </summary>
    public async Task<bool> CanSendSMSVerifyCodeAsync(SendSMSDto sms)
    {

        if (sms.IsVerifyCodeExpired(DateTimeOffset.UtcNow) || !sms.TemplateParams.TryGetValue("code", out var queuedCode))
        {
            return false;
        }

        var currentCode = await distributedCache.GetStringAsync("VerifyPhone_" + sms.Phone);
        return !string.IsNullOrEmpty(currentCode) && currentCode == queuedCode && !sms.IsVerifyCodeExpired(DateTimeOffset.UtcNow);

    }


    /// <summary>
    /// 通过微信App Code获取Token认证信息
    /// </summary>
    /// <param name="login"></param>
    /// <returns></returns>
    public async Task<string?> GetTokenByWeiXinAppAsync(GetTokenByWeiXinAppDto login)
    {
        var (accessToken, openId) = await GetWeiXinAppAccessTokenAndOpenIdAsync(login.AppId, login.Code);

        var userInfo = await GetWeiXinAppUserInfoAsync(accessToken, openId);

        if (userInfo.NickName != null)
        {
            var user = await db.UserBindExternal.AsNoTracking().Where(t => t.AppName == "WeiXinApp" && t.AppId == login.AppId && t.OpenId == userInfo.OpenId).Select(t => t.User).FirstOrDefaultAsync();

            if (user == null)
            {

                user = new()
                {
                    Id = idService.GetId(),
                    Name = userInfo.NickName,
                    UserName = Guid.NewGuid().ToString(),
                    Phone = ""
                };
                user.Password = Convert.ToBase64String(KeyDerivation.Pbkdf2(Guid.NewGuid().ToString(), Encoding.UTF8.GetBytes(user.Id.ToString()), KeyDerivationPrf.HMACSHA256, 1000, 32));

                db.User.Add(user);

                UserBindExternal bind = new()
                {
                    Id = idService.GetId(),
                    AppName = "WeiXinApp",
                    AppId = login.AppId,
                    OpenId = openId,

                    UserId = user.Id
                };

                db.UserBindExternal.Add(bind);

                await db.SaveChangesAsync();
            }

            return await GetTokenByUserIdAsync(user.Id);
        }

        throw new CustomException("微信授权失败");

    }


    /// <summary>
    /// 通过老密码修改密码
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="updatePassword"></param>
    /// <returns></returns>
    public async Task<bool> UpdatePasswordByOldPasswordAsync(long actorUserId, UpdatePasswordByOldPasswordDto updatePassword)
    {

        var user = await db.User.Where(t => t.Id == actorUserId).FirstOrDefaultAsync();

        if (user != null)
        {
            if (user.Password == Convert.ToBase64String(KeyDerivation.Pbkdf2(updatePassword.OldPassword, Encoding.UTF8.GetBytes(user.Id.ToString()), KeyDerivationPrf.HMACSHA256, 1000, 32)))
            {
                user.Password = Convert.ToBase64String(KeyDerivation.Pbkdf2(updatePassword.NewPassword, Encoding.UTF8.GetBytes(user.Id.ToString()), KeyDerivationPrf.HMACSHA256, 1000, 32));
                user.UpdateUserId = user.Id;

                await db.SaveChangesAsync();

                return true;
            }
            else
            {
                throw new CustomException("原始密码验证失败");
            }
        }
        else
        {
            throw new CustomException("账户异常，请联系后台工作人员");
        }
    }


    /// <summary>
    /// 通过短信验证码修改账户密码</summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="updatePassword"></param>
    /// <returns></returns>
    public async Task<bool> UpdatePasswordBySMSAsync(long actorUserId, UpdatePasswordBySMSDto updatePassword)
    {

        string phone = await db.User.Where(t => t.Id == actorUserId).Select(t => t.Phone).FirstAsync();

        string key = "VerifyPhone_" + phone;

        var code = await distributedCache.GetStringAsync(key);


        if (string.IsNullOrEmpty(code) == false && code == updatePassword.SmsCode)
        {
            var user = await db.User.Where(t => t.Id == actorUserId).FirstOrDefaultAsync();

            if (user != null)
            {
                user.Password = Convert.ToBase64String(KeyDerivation.Pbkdf2(updatePassword.NewPassword, Encoding.UTF8.GetBytes(user.Id.ToString()), KeyDerivationPrf.HMACSHA256, 1000, 32));
                user.UpdateUserId = actorUserId;

                var tokenList = await db.UserToken.Where(t => t.UserId == actorUserId).ToListAsync();

                db.UserToken.RemoveRange(tokenList);

                await db.SaveChangesAsync();

                return true;
            }
            else
            {
                throw new CustomException("账户不存在");
            }
        }
        else
        {
            throw new CustomException("短信验证码错误");
        }

    }


    /// <summary>
    /// 通过用户id获取 token
    /// </summary>
    /// <param name="userId">用户Id</param>
    /// <param name="lastTokenId">上一次的TokenId</param>
    /// <returns></returns>
    public async Task<string> GetTokenByUserIdAsync(long userId, long? lastTokenId = null)
    {

        UserToken userToken = new()
        {
            Id = idService.GetId(),
            UserId = userId,
            LastId = lastTokenId
        };

        db.UserToken.Add(userToken);

        await db.SaveChangesAsync();

        var claims = new Claim[]
        {
            new("tokenId",userToken.Id.ToString()),
            new("userId",userId.ToString())
        };

        var jwtSetting = configuration.GetRequiredSection("JWT").Get<JWTSetting>()!;

        var jwtPrivateKey = ECDsa.Create();
        jwtPrivateKey.ImportECPrivateKey(Convert.FromBase64String(jwtSetting.PrivateKey), out _);

        SigningCredentials signingCredentials = new(new ECDsaSecurityKey(jwtPrivateKey), SecurityAlgorithms.EcdsaSha256);

        var nowTime = DateTime.UtcNow;

        SecurityTokenDescriptor tokenDescriptor = new()
        {
            IssuedAt = nowTime,
            Issuer = jwtSetting.Issuer,
            Audience = jwtSetting.Audience,
            NotBefore = nowTime,
            Subject = new ClaimsIdentity(claims),
            Expires = nowTime + jwtSetting.Expiry,
            SigningCredentials = signingCredentials
        };

        JsonWebTokenHandler jwtTokenHandler = new();

        var jwtToken = jwtTokenHandler.CreateToken(tokenDescriptor);

        return jwtToken;
    }


    /// <summary>
    /// 获取微信小程序用户OpenId 和 SessionKey
    /// </summary>
    /// <param name="appId"></param>
    /// <param name="code">登录时获取的 code，可通过wx.login获取</param>
    /// <returns></returns>
    public async Task<(string openId, string sessionKey)> GetWeiXinMiniAppOpenIdAndSessionKeyAsync(string appId, string code)
    {
        var settingGroupId = await db.AppSetting.AsNoTracking().Where(t => t.Module == "WeiXinMiniApp" && t.Key == "AppId" && t.Value == appId).Select(t => t.GroupId).FirstOrDefaultAsync();

        var appSecret = await db.AppSetting.AsNoTracking().Where(t => t.Module == "WeiXinMiniApp" && t.GroupId == settingGroupId && t.Key == "AppSecret").Select(t => t.Value).FirstOrDefaultAsync();

        if (appSecret != null)
        {

            string url = "https://api.weixin.qq.com/sns/jscode2session?appid=" + appId + "&secret=" + appSecret + "&js_code=" + code + "&grant_type=authorization_code";

            var httpResponseMessage = await httpClient.GetAsync(url);

            if (httpResponseMessage.IsSuccessStatusCode)
            {
                string httpRet = await httpResponseMessage.Content.ReadAsStringAsync();

                var openId = JsonHelper.GetValueByKey(httpRet, "openid");
                var sessionKey = JsonHelper.GetValueByKey(httpRet, "session_key");

                if (openId != null && sessionKey != null)
                {
                    return (openId, sessionKey);
                }
            }
        }

        throw new Exception("GetWeiXinMiniAppOpenIdAndSessionKey 获取失败");
    }


    /// <summary>
    /// 获取微信App AccessToken和OpenId
    /// </summary>
    /// <returns></returns>
    public async Task<(string accessToken, string openId)> GetWeiXinAppAccessTokenAndOpenIdAsync(string appId, string code)
    {
        var settingGroupId = await db.AppSetting.AsNoTracking().Where(t => t.Module == "WeiXinApp" && t.Key == "AppId" && t.Value == appId).Select(t => t.GroupId).FirstOrDefaultAsync();

        var appSecret = await db.AppSetting.AsNoTracking().Where(t => t.Module == "WeiXinApp" && t.GroupId == settingGroupId && t.Key == "AppSecret").Select(t => t.Value).FirstOrDefaultAsync();

        if (appSecret != null)
        {
            string url = "https://api.weixin.qq.com/sns/oauth2/access_token?appid=" + appId + "&secret=" + appSecret + "&code=" + code + "&grant_type=authorization_code";

            var httpResponseMessage = await httpClient.GetAsync(url);

            if (httpResponseMessage.IsSuccessStatusCode)
            {
                var returnJson = await httpResponseMessage.Content.ReadAsStringAsync();

                var accessToken = JsonHelper.GetValueByKey(returnJson, "access_token");
                var openId = JsonHelper.GetValueByKey(returnJson, "openid");

                if (accessToken != null && openId != null)
                {
                    return (accessToken, openId);
                }
            }


        }
        throw new Exception("获取 AccessToken 失败");
    }


    /// <summary>
    /// 获取微信App 用户信息
    /// </summary>
    /// <param name="accessToken"></param>
    /// <param name="openId"></param>
    /// <returns></returns>
    public async Task<GetWeiXinAppUserInfoDto> GetWeiXinAppUserInfoAsync(string accessToken, string openId)
    {
        string url = "https://api.weixin.qq.com/sns/userinfo?access_token=" + accessToken + "&openid=" + openId;

        var httpResponseMessage = await httpClient.GetAsync(url);

        if (httpResponseMessage.IsSuccessStatusCode)
        {
            var returnJson = await httpResponseMessage.Content.ReadAsStringAsync();

            var userInfo = JsonHelper.JsonToObject<GetWeiXinAppUserInfoDto>(returnJson);

            return userInfo;
        }
        else
        {
            throw new Exception("获取微信用户信息失败");
        }
    }


    /// <summary>
    /// 用户功能授权检测
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="module">模块名称</param>
    /// <param name="route">路由地址</param>
    /// <param name="requiredSign">必须明确绑定的功能标识</param>
    /// <returns></returns>
    public async Task<bool> CheckFunctionAuthorizeAsync(long actorUserId, string module, string route, string? requiredSign = null)
    {

        var routes = db.FunctionRoute.Where(item => item.Module == module && item.Route == route);
        if (requiredSign != null)
            routes = routes.Where(item => db.Function.Any(function => function.Id == item.FunctionId && function.Sign == requiredSign));
        var functionId = await routes.Select(item => item.FunctionId).FirstOrDefaultAsync();

        if (functionId != default)
        {
            var roleIds = await db.UserRole.Where(t => t.UserId == actorUserId).Select(t => t.RoleId).ToListAsync();

            var functionAuthorizeId = await db.FunctionAuthorize.Where(t => t.FunctionId == functionId && (roleIds.Contains(t.RoleId!.Value) || t.UserId == actorUserId)).Select(t => t.Id).FirstOrDefaultAsync();

            if (functionAuthorizeId != default)
            {
                return true;
            }
            else
            {
                return false;
            }
        }
        else
        {
            return requiredSign == null;
        }

    }


    /// <summary>
    /// 签发新的Token
    /// </summary>
    /// <param name="actorUserId">行为发起人用户ID</param>
    /// <param name="tokenId">当前Token ID</param>
    /// <param name="notBefore">当前Token生效时间戳</param>
    /// <param name="expiresAt">当前Token过期时间戳</param>
    /// <returns></returns>
    public async Task<string?> IssueNewTokenAsync(long actorUserId, long tokenId, long notBefore, long expiresAt)
    {
        var nbfTime = DateTimeOffset.FromUnixTimeSeconds(notBefore);
        var expTime = DateTimeOffset.FromUnixTimeSeconds(expiresAt);

        var lifeSpan = nbfTime + (expTime - nbfTime) * 0.5;

        //当前Token有效期不足一半时签发新的Token
        if (lifeSpan < DateTimeOffset.UtcNow)
        {

            string key = "IssueNewToken" + tokenId;

            await using var lockHandle = await distLock.TryLockAsync(key);
            if (lockHandle != null)
            {
                var newToken = await distributedCache.GetStringAsync(tokenId + "newToken");

                if (newToken == null)
                {
                    newToken = await GetTokenByUserIdAsync(actorUserId, tokenId);

                    await using var clearExpireTokenLockHandle = await distLock.TryLockAsync("ClearExpireToken");
                    if (clearExpireTokenLockHandle != null)
                    {
                        var clearTime = DateTime.UtcNow.AddDays(-7);
                        var clearList = await db.UserToken.Where(t => t.CreateTime < clearTime).ToListAsync();
                        db.UserToken.RemoveRange(clearList);

                        await db.SaveChangesAsync();
                    }

                    await distributedCache.SetAsync(tokenId + "newToken", newToken, TimeSpan.FromMinutes(10));
                }

                return newToken;
            }
        }

        return null;
    }
}
