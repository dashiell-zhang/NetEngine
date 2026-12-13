namespace Observability.Models;

/// <summary>
/// 单个采集项的配置
/// </summary>
public class CollectionOptions
{

    /// <summary>
    /// 是否启用本项
    /// </summary>
    public bool Enabled { get; set; } = true;

}
