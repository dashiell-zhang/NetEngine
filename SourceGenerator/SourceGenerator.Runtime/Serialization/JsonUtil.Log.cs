using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace SourceGenerator.Runtime.Serialization;

public static partial class JsonUtil
{

    /// <summary>
    /// 延迟创建日志配置，确保公共 JSON 配置已完成初始化
    /// </summary>
    private static class LogDefaults
    {

        internal static LogOptions Options = CreateLogOptions([]);

    }


    [ThreadStatic]
    private static LogReadState? currentLogRead;


    /// <summary>
    /// 参数快照和日志载荷使用相同的序列策略，分别沿用各自的循环和引用处理方式
    /// </summary>
    private sealed record LogOptions(JsonSerializerOptions Snapshot, JsonSerializerOptions Payload,
        ImmutableHashSet<(Type Contract, Type Sequence)> Skipped);


    /// <summary>
    /// 新遇到的序列需要为其声明契约补充占位转换器
    /// </summary>
    private sealed class UnknownLogSequence(Type contract, Type sequence) : Exception
    {

        /// <summary>
        /// 需要跳过枚举的声明契约和实际序列类型
        /// </summary>
        public (Type Contract, Type Sequence) Types { get; } = (contract, sequence);

    }


    /// <summary>
    /// 首次发现隐藏在接口下的延迟序列时，重新写入日志会复用已读取的成员值
    /// </summary>
    private sealed class LogReadState
    {

        private readonly List<(object Owner, Type Contract, string Member, object? Value)> values = new();

        /// <summary>
        /// 当前写入位置，重新写入时回到首项
        /// </summary>
        public int Position { get; set; }


        /// <summary>
        /// 读取原对象的成员，源集合发生变化时丢弃不再对应的记录
        /// </summary>
        public object? Read(object owner, Type contract, string member, Func<object, object?> getter)
        {

            if (Position < values.Count)
            {
                var previous = values[Position];
                if (ReferenceEquals(previous.Owner, owner) && previous.Contract == contract && previous.Member == member)
                {
                    Position++;
                    return previous.Value;
                }

                values.RemoveRange(Position, values.Count - Position);
            }

            var value = getter(owner);
            values.Add((owner, contract, member, value));
            Position++;
            return value;

        }

    }


    /// <summary>
    /// 创建日志专用契约，只为需要跳过的具体序列配置派生类型，保留普通集合原有的元素声明
    /// </summary>
    private static LogOptions CreateLogOptions(ImmutableHashSet<(Type Contract, Type Sequence)> contracts)
    {

        var skipped = contracts.ToLookup(pair => pair.Contract, pair => pair.Sequence);
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            foreach (var property in info.Properties)
            {
                if (property.Get is { } getter)
                    property.Get = owner => currentLogRead is { } state
                        ? state.Read(owner, info.Type, property.Name, getter)
                        : getter(owner);
            }

            if (info.Kind is not (JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary))
                return;

            var before = info.OnSerializing;
            info.OnSerializing = value =>
            {
                if (IsUnenumeratedSequence(value.GetType()))
                    throw new UnknownLogSequence(info.Type, value.GetType());

                before?.Invoke(value);
            };

            if (!skipped.Contains(info.Type))
                return;

            info.PolymorphismOptions ??= new JsonPolymorphismOptions
            {
                UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType
            };
            foreach (var type in skipped[info.Type])
                if (!info.PolymorphismOptions.DerivedTypes.Any(derived => derived.DerivedType == type))
                    info.PolymorphismOptions.DerivedTypes.Add(new JsonDerivedType(type));
        });

        var payload = new JsonSerializerOptions(JsonOpts)
        {
            TypeInfoResolver = resolver,
            Converters = { new UnenumeratedSequenceConverter() }
        };
        return new LogOptions(new JsonSerializerOptions(payload) { ReferenceHandler = ReferenceHandler.IgnoreCycles }, payload, contracts);

    }


    /// <summary>
    /// 序列化一次日志快照或载荷，首次发现新组合时补全日志契约
    /// </summary>
    private static T SerializeLog<T>(Func<LogOptions, T> serialize)
    {

        var previous = currentLogRead;
        var state = currentLogRead = new LogReadState();
        try
        {
            var options = Volatile.Read(ref LogDefaults.Options);
            while (true)
            {
                try
                {
                    return serialize(options);
                }
                catch (UnknownLogSequence ex)
                {
                    // 一次发布完整的契约，后续同类型调用直接使用已配置的转换器
                    ImmutableInterlocked.Update(ref LogDefaults.Options, static (current, pair) =>
                        current.Skipped.Contains(pair) ? current : CreateLogOptions(current.Skipped.Add(pair)), ex.Types);
                    var updated = Volatile.Read(ref LogDefaults.Options);
                    if (ReferenceEquals(updated, options))
                        throw;

                    options = updated;
                    state.Position = 0;
                }
            }
        }
        finally
        {
            currentLogRead = previous;
        }

    }


    /// <summary>
    /// 为延迟序列写入固定标记，异步序列无需启动枚举
    /// </summary>
    private sealed class UnenumeratedSequenceConverter : JsonConverter<object>
    {

        /// <summary>
        /// 同步接口按现有元素契约分派到实际序列，具体延迟类型与异步序列直接使用占位
        /// </summary>
        public override bool CanConvert(Type type)
            => ImplementsGenericInterface(type, typeof(IAsyncEnumerable<>))
                || (!type.IsInterface && !type.IsAbstract && IsUnenumeratedSequence(type));


        /// <summary>
        /// 保留序列位置并跳过枚举
        /// </summary>
        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
            => writer.WriteStringValue("<sequence-not-enumerated>");


        /// <summary>
        /// 日志占位只用于写入
        /// </summary>
        public override object Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException();

    }


    /// <summary>
    /// 写入代理日志载荷，沿用载荷引用、事件字段和失败回退约定
    /// </summary>
    internal static string ToLogJson(object? value)
    {

        try
        {
            return SerializeLog(options => JsonSerializer.Serialize(value, options.Payload));
        }
        catch
        {
            return GetSerializationFallback(value);
        }

    }

}
