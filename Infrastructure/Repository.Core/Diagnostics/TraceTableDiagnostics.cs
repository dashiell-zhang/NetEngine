using Npgsql;

namespace Repository.Core.Diagnostics;

/// <summary>
/// 识别独立追踪附表操作中可恢复的错误，按组件限频报告错误代码
/// </summary>
public sealed class TraceTableDiagnostics(string component)
{

    private long nextReport;


    /// <summary>
    /// 仅用于已与主表操作隔离的命令，排除连接中断、事务冲突和查询取消
    /// </summary>
    public static bool IsTraceError(PostgresException error)
    {

        // 数据异常、约束、对象或权限、触发器异常及锁不可用
        return error.SqlState[..2] is "22" or "23" or "42" or "P0" || error.SqlState == PostgresErrorCodes.LockNotAvailable;

    }


    /// <summary>
    /// 每三十秒最多报告一次，不输出 SQL、业务数据或连接信息
    /// </summary>
    public void ReportFailure(PostgresException error)
    {

        long now = Environment.TickCount64;
        long next = Volatile.Read(ref nextReport);
        if (now < next || Interlocked.CompareExchange(ref nextReport, now + 30000, next) != next)
        {
            return;
        }

        try
        {
            Console.Error.WriteLine($"{component}追踪附表访问失败，已跳过本次传播，SQLSTATE={error.SqlState}");
        }
        catch (Exception)
        {
            // 诊断输出流不可用时仍允许业务事务继续
        }

    }

}
