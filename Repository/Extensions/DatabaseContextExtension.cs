using IdentifierGenerator;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Repository.Database;
using System.Data;
using System.Data.Common;
using System.Reflection;

namespace Repository.Extensions;
public static class DatabaseContextExtension
{

    /// <summary>
    /// 针对数据库执行自定义的sql查询，返回DataTable（异步）
    /// </summary>
    /// <param name="db"></param>
    /// <param name="sql">自定义查询Sql</param>
    /// <param name="parameters">sql参数</param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public static async Task<DataTable> SelectFromSqlAsync(this DatabaseContext db, string sql, Dictionary<string, object>? parameters = default, CancellationToken cancellationToken = default)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            ConfigureCommand(db, command, sql, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            DataTable dataTable = new();
            dataTable.Load(reader);
            return dataTable;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }


    /// <summary>
    /// 针对数据库执行自定义的sql（异步）
    /// </summary>
    /// <param name="db"></param>
    /// <param name="sql">自定义查询Sql</param>
    /// <param name="parameters">sql参数</param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public static async Task ExecuteSqlAsync(this DatabaseContext db, string sql, Dictionary<string, object>? parameters = default, CancellationToken cancellationToken = default)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            ConfigureCommand(db, command, sql, parameters);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }


    /// <summary>
    /// 为自定义 SQL 设置当前事务、超时与参数
    /// </summary>
    private static void ConfigureCommand(DatabaseContext db, DbCommand command, string sql, Dictionary<string, object>? parameters)
    {

        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandTimeout = 600;
        command.CommandText = sql;
        if (parameters != null)
        {
            foreach (var item in parameters)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = item.Key;
                parameter.Value = item.Value;
                command.Parameters.Add(parameter);
            }
        }

    }


    /// <summary>
    /// 保存数据并记录更新日志（异步）
    /// </summary>
    /// <param name="db"></param>
    /// <param name="actionUserId">操作人ID，未传入时使用实体的更新人ID</param>
    /// <returns></returns>
    public static Task<int> SaveChangesWithUpdateLogAsync(this DatabaseContext db, long? actionUserId = null)
    {

        CreateUpdateLog(db, actionUserId);

        return db.SaveChangesAsync();

    }


    /// <summary>
    /// 根据跟踪实体的修改内容创建数据更新日志
    /// </summary>
    private static void CreateUpdateLog(this DatabaseContext db, long? actionUserId = null)
    {

        var idService = db.Database.GetService<IdService>();

        db.PreprocessingChangeTracker();

        var list = db.ChangeTracker.Entries().Where(t => t.State == EntityState.Modified).ToList();

        foreach (var item in list)
        {
            var type = item.Entity.GetType();

            var entityType = db.Model.FindEntityType(type)!;

            string tableName = entityType.GetTableName()!;

            var oldEntity = item.OriginalValues.ToObject();

            var newEntity = item.CurrentValues.ToObject();

            var isMappedToJson = entityType.IsMappedToJson();

            long entityId = 0;

            if (isMappedToJson)
            {
                string jsonPropertyName = "";

                var ownership = entityType.FindOwnership();

                if (ownership?.PrincipalEntityType?.IsMappedToJson() ?? false)
                {
                    jsonPropertyName = entityType.GetJsonPropertyName()!;
                }

                var navigations = ownership?.PrincipalEntityType.FindNavigation(entityType.GetJsonPropertyName()!)!;

                if (navigations.IsCollection)
                {
                    //如果当前是 List 子表集合直接跳过日志记录（因为数据无唯一ID日志无意义）
                    continue;
                }


                while (ownership?.PrincipalEntityType != null)
                {

                    if (ownership.PrincipalEntityType.IsMappedToJson())
                    {

                        if (ownership.PrincipalEntityType.FindOwnership()?.PrincipalEntityType?.IsMappedToJson() ?? false)
                        {
                            jsonPropertyName = ownership.PrincipalEntityType.GetJsonPropertyName() + "." + jsonPropertyName;
                        }
                    }
                    ownership = ownership.PrincipalEntityType.FindOwnership();

                }


                entityId = (long)item.Properties.Where(t => t.Metadata.IsPrimaryKey()).First().CurrentValue!;

                if (jsonPropertyName != "")
                {
                    tableName = tableName + "." + entityType.GetContainerColumnName() + "." + jsonPropertyName;
                }
                else
                {
                    tableName = tableName + "." + entityType.GetContainerColumnName();
                }

            }
            else
            {
                entityId = item.CurrentValues.GetValue<long>("Id");
            }


            if (actionUserId == null)
            {
                var isHaveUpdateUserId = item.Properties.Where(t => t.Metadata.Name == "UpdateUserId").Count();

                if (isHaveUpdateUserId > 0)
                {
                    actionUserId = item.CurrentValues.GetValue<long?>("UpdateUserId");
                }
            }

            object[] parameters = [db, oldEntity, newEntity];


            string result = typeof(DatabaseContextExtension).GetMethod("ComparisonEntity")!.MakeGenericMethod(type).Invoke(null, parameters)!.ToString()!;

            if (result != "")
            {
                DataUpdateLog osLog = new()
                {
                    Id = idService.GetId(),
                    Table = tableName,
                    Content = result,
                    TableId = entityId,
                    ActionUserId = actionUserId
                };

                db.DataUpdateLog.Add(osLog);
            }

        }

    }


    /// <summary>
    /// 比较两个实体获取修改内容
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="db"></param>
    /// <param name="original"></param>
    /// <param name="after"></param>
    /// <returns></returns>
    public static string ComparisonEntity<T>(this DatabaseContext db, T original, T after) where T : new()
    {
        var retValue = "";

        var fields = typeof(T).GetProperties();

        List<string> baseTypeNames = [];
        var baseType = original?.GetType().BaseType;
        while (baseType != null)
        {
            baseTypeNames.Add(baseType.FullName!);
            baseType = baseType.BaseType;
        }

        for (int i = 0; i < fields.Length; i++)
        {
            PropertyInfo pi = fields[i];

            if (pi.DeclaringType != null && pi.DeclaringType.FullName != null && pi.DeclaringType.FullName.StartsWith("Castle.Proxies."))
            {
                continue;
            }
            else
            {
                string? oldValue = pi.GetValue(original)?.ToString();
                string? newValue = pi.GetValue(after)?.ToString();

                string typename = pi.PropertyType.FullName!;

                if ((typename != "System.Decimal" && oldValue != newValue) || (typename == "System.Decimal" && decimal.Parse(oldValue!) != decimal.Parse(newValue!)))
                {

                    retValue += Repository.Core.Extensions.ModelDocumentation.GetComment(original!.GetType(), pi.Name) + ":";


                    if (pi.Name != "Id" && pi.Name.EndsWith("Id"))
                    {
                        var foreignTable = fields.FirstOrDefault(t => t.Name == pi.Name.Replace("Id", ""));

                        var foreignName = foreignTable?.PropertyType.GetProperties().Where(t => t.CustomAttributes.Where(c => c.AttributeType.Name == "ForeignNameAttribute").Any()).FirstOrDefault();

                        if (foreignName != null)
                        {

                            if (oldValue != null)
                            {
                                var oldForeignInfo = db.Find(foreignTable!.PropertyType, Guid.Parse(oldValue));
                                oldValue = foreignName.GetValue(oldForeignInfo)?.ToString();
                            }

                            if (newValue != null)
                            {
                                var newForeignInfo = db.Find(foreignTable!.PropertyType, Guid.Parse(newValue));
                                newValue = foreignName.GetValue(newForeignInfo)?.ToString();
                            }

                        }

                        retValue += (oldValue ?? "") + " -> ";
                        retValue += (newValue ?? "") + "； \n";

                    }
                    else if (typename == "System.Boolean")
                    {
                        retValue += (oldValue != null ? (bool.Parse(oldValue) ? "是" : "否") : "") + " -> ";
                        retValue += (newValue != null ? (bool.Parse(newValue) ? "是" : "否") : "") + "； \n";
                    }
                    else if (typename == "System.DateTime")
                    {
                        retValue += (oldValue != null ? DateTime.Parse(oldValue).ToString("yyyy-MM-dd") : "") + " ->";
                        retValue += (newValue != null ? DateTime.Parse(newValue).ToString("yyyy-MM-dd") : "") + "； \n";
                    }
                    else
                    {
                        retValue += (oldValue ?? "") + " -> ";
                        retValue += (newValue ?? "") + "； \n";
                    }

                }
            }

        }

        return retValue;
    }

}
