namespace Application.Model.Observability;

/// <summary>选中节点的完整操作名称、实例信息、状态描述及结构化观测数据</summary>
public sealed record TraceSpanDetail(string Name, string? Instance, string? Environment, string? MachineName, string? StatusMessage, string Attributes, string Events, string Resource, string Scope, string Links);