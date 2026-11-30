using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using System.Collections.Immutable;

namespace SourceGenerator.Core.TaskService;

/// <summary>
/// 在编译时检查定时任务和队列任务的声明位置
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TaskDeclarationAnalyzer : DiagnosticAnalyzer
{

    private static readonly DiagnosticDescriptor InvalidMethod = new(
        "TaskDeclaration001", "任务方法声明位置无效",
        "{0} 只能标记公开方法，且方法必须声明在直接继承 TaskBase 的公开非抽象顶层类中",
        "TaskService", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor IndirectTaskClass = new(
        "TaskDeclaration002", "任务类必须直接继承 TaskBase",
        "任务类 {0} 通过 {1} 间接继承 TaskBase，请改为直接继承 TaskBase",
        "TaskService", DiagnosticSeverity.Error, isEnabledByDefault: true);


    /// <summary>
    /// 返回任务方法声明和任务类继承层级的诊断规则
    /// </summary>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [InvalidMethod, IndirectTaskClass];


    /// <summary>
    /// 在引用任务框架的编译中检查任务特性和宿主可发现的任务类
    /// </summary>
    public override void Initialize(AnalysisContext context)
    {

        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(start =>
        {
            var taskBase = start.Compilation.GetTypeByMetadataName("TaskService.Core.TaskBase");
            var schedule = start.Compilation.GetTypeByMetadataName("TaskService.Core.ScheduleTask.ScheduleTaskAttribute");
            var queue = start.Compilation.GetTypeByMetadataName("TaskService.Core.QueueTask.QueueTaskAttribute");
            if (taskBase is null || schedule is null || queue is null)
                return;

            start.RegisterSyntaxNodeAction(node => AnalyzeTaskAttribute(node, taskBase, schedule, queue), SyntaxKind.Attribute);
            start.RegisterSymbolAction(symbol => AnalyzeTaskClass(symbol, taskBase), SymbolKind.NamedType);
        });

    }


    /// <summary>
    /// 在错放的任务特性处报告诊断，任务类的继承层级由类型诊断统一检查
    /// </summary>
    private static void AnalyzeTaskAttribute(SyntaxNodeAnalysisContext context, INamedTypeSymbol taskBase, INamedTypeSymbol schedule, INamedTypeSymbol queue)
    {

        var attribute = (AttributeSyntax)context.Node;
        var model = context.SemanticModel;
        if (model.GetSymbolInfo(attribute, context.CancellationToken).Symbol is not IMethodSymbol constructor)
            return;

        var attributeType = constructor.ContainingType;
        if (!SymbolEqualityComparer.Default.Equals(attributeType, schedule) && !SymbolEqualityComparer.Default.Equals(attributeType, queue))
            return;

        var declaration = attribute.Parent!.Parent!;
        if (model.GetDeclaredSymbol(declaration, context.CancellationToken) is IMethodSymbol { DeclaredAccessibility: Accessibility.Public, ContainingSymbol: INamedTypeSymbol type }
            && IsDiscoverableTaskClass(type, taskBase))
            return;

        context.ReportDiagnostic(Diagnostic.Create(InvalidMethod, attribute.GetLocation(), attribute.Name.ToString()));

    }


    /// <summary>
    /// 在间接继承 TaskBase 的任务类上报告诊断，覆盖仅继承任务方法的子类
    /// </summary>
    private static void AnalyzeTaskClass(SymbolAnalysisContext context, INamedTypeSymbol taskBase)
    {

        var type = (INamedTypeSymbol)context.Symbol;
        if (type.BaseType is { } baseType && !SymbolEqualityComparer.Default.Equals(baseType, taskBase) && IsDiscoverableTaskClass(type, taskBase))
            context.ReportDiagnostic(Diagnostic.Create(IndirectTaskClass, type.Locations[0], type.Name, baseType.Name));

    }


    /// <summary>
    /// 判断类型是否属于宿主会选入注册范围的公开非抽象顶层任务类
    /// </summary>
    private static bool IsDiscoverableTaskClass(INamedTypeSymbol type, INamedTypeSymbol taskBase)
    {

        if (type.ContainingType is not null || type.DeclaredAccessibility != Accessibility.Public || type.IsAbstract)
            return false;

        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, taskBase))
                return true;
        }

        return false;

    }

}
