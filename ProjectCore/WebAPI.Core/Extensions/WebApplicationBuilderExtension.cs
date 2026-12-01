using Application.Model.AppSetting;
using Common;
using Common.JsonConverters;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using WebAPI.Core.Filters;
using WebAPI.Core.Interfaces;
using WebAPI.Core.Libraries.HealthCheck;
using WebAPI.Core.Libraries.JsonConverters;
using WebAPI.Core.Libraries.Swagger;
using WebAPI.Core.Libraries.Validators;
using IPNetwork = System.Net.IPNetwork;

namespace WebAPI.Core.Extensions;
public static class WebApplicationBuilderExtension
{

    /// <summary>
    /// 设置 Kestrel 配置
    /// </summary>
    /// <param name="builder"></param>
    public static void SetKestrelConfig(this WebApplicationBuilder builder)
    {
        builder.WebHost.UseKestrel((context, options) =>
        {
            options.ConfigureHttpsDefaults(options =>
            {
                var certConf = context.Configuration.GetSection("Kestrel:Certificates:Default");

                if (certConf.Value != null)
                {
                    X509Certificate2Collection x509Certificate2s = [];

                    var sslPath = certConf.GetValue<string>("Path")!;

                    if (sslPath.EndsWith("pfx", StringComparison.OrdinalIgnoreCase))
                    {
                        string password = certConf.GetValue<string>("Password")!;

                        x509Certificate2s = X509CertificateLoader.LoadPkcs12CollectionFromFile(sslPath, password);
                    }
                    else if (sslPath.EndsWith("pem", StringComparison.OrdinalIgnoreCase) || sslPath.EndsWith("crt", StringComparison.OrdinalIgnoreCase))
                    {
                        x509Certificate2s.ImportFromPemFile(sslPath);
                    }
                    options.ServerCertificateChain = x509Certificate2s;
                }
            });
        });
    }

    /// <summary>
    /// 注册 WebAPI 公共服务
    /// </summary>
    /// <param name="builder"></param>
    public static void AddCommonServices(this WebApplicationBuilder builder)
    {

        var allowedCorsHostList = builder.Configuration.GetSection("Cors:AllowedOriginList").Get<List<string>>() ?? ["*.xxx.com"];

        #region 基础 Server 配置

        builder.Services.Configure<FormOptions>(options =>
        {
            options.MultipartBodyLengthLimit = long.MaxValue;
        });

        builder.Services.Configure<KestrelServerOptions>(options =>
        {
            options.AllowSynchronousIO = true;
        });

        builder.Services.Configure<IISServerOptions>(options =>
        {
            options.AllowSynchronousIO = true;
        });

        builder.Services.AddHsts(options =>
        {
            options.MaxAge = TimeSpan.FromDays(365);
        });

        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.KnownIPNetworks.Add(new IPNetwork(IPAddress.Parse("0.0.0.0"), 0));
        });

        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
        });

        #endregion


        builder.Services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();


        builder.Services.AddMvc(options =>
        {
            options.ModelValidatorProviders.Add(new EnumValidationProvider());
            options.Filters.Add(new ExceptionFilter());
        });


        //注册跨域信息
        builder.Services.AddCors(options =>
        {
            options.AddPolicy("cors", policy =>
            {
                policy.SetIsOriginAllowed(origin => IsAllowedCorsOrigin(origin, allowedCorsHostList))
                   .AllowAnyHeader()
                   .AllowAnyMethod()
                   .AllowCredentials()
                   .SetPreflightMaxAge(TimeSpan.FromSeconds(7200));
            });
        });

        #region 注册 JWT 认证机制

        builder.Services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        }).AddJwtBearer(options =>
        {
            var jwtSetting = builder.Configuration.GetRequiredSection("JWT").Get<JWTSetting>()!;
            var issuerSigningKey = ECDsa.Create();
            issuerSigningKey.ImportSubjectPublicKeyInfo(Convert.FromBase64String(jwtSetting.PublicKey), out int i);

            options.TokenValidationParameters = new()
            {
                ValidIssuer = jwtSetting.Issuer,
                ValidAudience = jwtSetting.Audience,
                IssuerSigningKey = new ECDsaSecurityKey(issuerSigningKey)
            };
        });


        builder.Services.AddAuthorizationBuilder()
            .SetDefaultPolicy(new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireAssertion(async context =>
                {
                    if (context.Resource is HttpContext httpContext)
                    {
                        var permissionService = httpContext.RequestServices.GetService<IPermissionService>();

                        return permissionService != null && await permissionService.VerifyAuthorizationAsync(context);
                    }
                    else
                    {
                        return false;
                    }
                })
                .Build());
        #endregion


        #region 注册 Json 序列化配置
        builder.Services.AddControllers().AddJsonOptions(options =>
        {
            //options.JsonSerializerOptions.Converters.Add(new DateTimeConverter());
            //options.JsonSerializerOptions.Converters.Add(new DateTimeOffsetConverter());
            options.JsonSerializerOptions.Converters.Add(new LongConverter());
            options.JsonSerializerOptions.Converters.Add(new StringConverter());
            options.JsonSerializerOptions.Converters.Add(new NullableStructConverterFactory());
        });

        #endregion


        #region 注册 Swagger
        builder.Services.AddSwaggerGen(options =>
        {
            const string documentVersion = "v1";
            options.SwaggerDoc(documentVersion, new OpenApiInfo
            {
                Title = builder.Environment.ApplicationName,
                Version = documentVersion
            });

            options.CustomSchemaIds(type => GetSwaggerSchemaId(type));

            options.MapType<long>(() => new OpenApiSchema { Type = JsonSchemaType.String, Format = "long" });

            var xmlPaths = IOHelper.GetFolderAllFiles(AppContext.BaseDirectory).Where(t => t.EndsWith(".xml")).ToList();
            foreach (var xmlPath in xmlPaths)
            {
                options.IncludeXmlComments(xmlPath, true);
            }

            options.AddSecurityDefinition("bearerAuth", new OpenApiSecurityScheme()
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT"
            });

            options.OperationFilter<SecurityRequirementsOperationFilter>();
            options.OperationFilter<EnumParameterDescriptionOperationFilter>();
            options.SchemaFilter<EnumSchemaFilter>();
        });
        #endregion


        //注册统一模型验证
        builder.Services.Configure<ApiBehaviorOptions>(options =>
        {
            options.InvalidModelStateResponseFactory = actionContext =>
            {
                //获取验证失败的模型字段 
                var errors = actionContext.ModelState.Where(e => e.Value?.Errors.Count > 0).Select(e => e.Key + " : " + e.Value?.Errors.First().ErrorMessage).ToList();

                var dataStr = string.Join(" | ", errors);

                //设置返回内容
                var result = new
                {
                    errMsg = dataStr
                };

                return new BadRequestObjectResult(result);
            };
        });


        #region 注册健康检测服务
        builder.Services.AddHealthChecks();


        builder.Services.Configure<HealthCheckPublisherOptions>(options =>
        {
            options.Delay = TimeSpan.FromSeconds(10);
            options.Period = TimeSpan.FromSeconds(60);
        });

        builder.Services.AddSingleton<IHealthCheckPublisher, HealthCheckPublisher>();
        #endregion

    }


    /// <summary>
    /// 根据模型类型及其实参生成 Swagger 组件名称
    /// </summary>
    private static string GetSwaggerSchemaId(Type type, bool qualifyName = false)
    {

        if (type.IsArray)
        {
            return $"{GetSwaggerSchemaId(type.GetElementType()!, true)}-Array{type.GetArrayRank()}";
        }

        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        var name = definition.FullName ?? definition.Name;
        const string modelsToken = "Models.";
        var modelsIndex = name.IndexOf(modelsToken, StringComparison.Ordinal);
        if (!qualifyName && !type.IsGenericType && modelsIndex >= 0)
        {
            name = name[(modelsIndex + modelsToken.Length)..];
        }

        name = name.Replace('+', '.');
        if (type.IsGenericType)
        {
            name = Regex.Replace(name, @"`[0-9]+", "");
            name += "-Of-" + string.Join("-And-", type.GetGenericArguments().Select(argument => GetSwaggerSchemaId(argument, true))) + "-End";
        }

        return Regex.Replace(name, @"[^a-zA-Z0-9._-]", match => $"-{(int)match.Value[0]:X4}-");

    }


    /// <summary>
    /// 判断是否允许当前跨域来源
    /// </summary>
    /// <param name="origin"></param>
    /// <param name="allowedCorsHostList"></param>
    /// <returns></returns>
    private static bool IsAllowedCorsOrigin(string? origin, List<string> allowedCorsHostList)
    {
        if (string.IsNullOrWhiteSpace(origin) || Uri.TryCreate(origin, UriKind.Absolute, out var originUri) == false)
        {
            return false;
        }

        var host = originUri.Host;
        foreach (var allowedHost in allowedCorsHostList)
        {
            if (string.Equals(allowedHost, "*", StringComparison.Ordinal))
            {
                return true;
            }

            if (IsCorsHostMatch(originUri.Scheme, host, originUri.Port, allowedHost))
            {
                return true;
            }
        }

        return false;
    }


    /// <summary>
    /// 判断是否匹配允许的跨域主机配置
    /// </summary>
    /// <param name="originScheme"></param>
    /// <param name="originHost"></param>
    /// <param name="originPort"></param>
    /// <param name="allowedHost"></param>
    /// <returns></returns>
    private static bool IsCorsHostMatch(string originScheme, string originHost, int originPort, string allowedHost)
    {
        if (string.IsNullOrWhiteSpace(allowedHost))
        {
            return false;
        }

        string allowedHostPattern = allowedHost.Trim();
        string? allowedScheme = null;
        int? allowedPort = null;

        if (allowedHostPattern.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            allowedScheme = Uri.UriSchemeHttps;
            allowedHostPattern = allowedHostPattern["https://".Length..];
        }
        else if (allowedHostPattern.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            allowedScheme = Uri.UriSchemeHttp;
            allowedHostPattern = allowedHostPattern["http://".Length..];
        }

        if (allowedScheme != null && string.Equals(originScheme, allowedScheme, StringComparison.OrdinalIgnoreCase) == false)
        {
            return false;
        }

        var portSeparatorIndex = allowedHostPattern.LastIndexOf(':');
        if (portSeparatorIndex > 0 && int.TryParse(allowedHostPattern[(portSeparatorIndex + 1)..], out var parsedPort))
        {
            allowedHostPattern = allowedHostPattern[..portSeparatorIndex];
            allowedPort = parsedPort;
        }

        if (allowedPort.HasValue && allowedPort.Value != originPort)
        {
            return false;
        }

        if (allowedHostPattern.StartsWith("*.", StringComparison.Ordinal))
        {
            var domainSuffix = allowedHostPattern[1..];
            return originHost.EndsWith(domainSuffix, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(originHost, allowedHostPattern, StringComparison.OrdinalIgnoreCase);
    }


}
