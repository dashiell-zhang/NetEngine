using Google.Protobuf;
using Google.Protobuf.Reflection;
using OpenTelemetry.Proto.Metrics.V1;
using System.Runtime.InteropServices;

namespace Observability.Server.Processors;

/// <summary>在生成完整消息对象前按官方描述检查记录数和嵌套消息总量</summary>
internal static class OtlpBatchGuard
{

    private const int MaxMessages = 524288;


    /// <summary>直接扫描解压缓冲区，仅进入已知的消息字段，字符串和二进制内容直接跳过</summary>
    internal static void Check(ReadOnlyMemory<byte> body, MessageDescriptor descriptor, int maxRecords, CancellationToken cancellationToken)
    {

        if (!MemoryMarshal.TryGetArray(body, out var bytes))
            bytes = body.ToArray();
        using var input = new CodedInputStream(bytes.Array!, bytes.Offset, bytes.Count);
        var remainingMessages = MaxMessages;
        Scan(descriptor, bytes.Offset + bytes.Count, 0);


        // 子消息必须在父消息内结束，无类型指标单独占一个记录名额
        void Scan(MessageDescriptor message, int end, int depth)
        {

            cancellationToken.ThrowIfCancellationRequested();
            if (depth > input.RecursionLimit) throw new InvalidDataException("消息嵌套过深");
            var untyped = message == Metric.Descriptor;
            while (input.Position < end)
            {
                var tag = input.ReadTag();
                if (tag == 0) throw new InvalidDataException("消息提前结束");
                var field = WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited
                    ? message.FindFieldByNumber(WireFormat.GetTagFieldNumber(tag)) : null;
                if (field?.FieldType != FieldType.Message)
                {
                    input.SkipLastField();
                    continue;
                }

                var length = input.ReadLength();
                if (length < 0 || length > end - input.Position) throw new InvalidDataException("子消息长度无效");
                if (--remainingMessages < 0) throw new BadHttpRequestException("嵌套消息过多", StatusCodes.Status413PayloadTooLarge);
                if (field.ContainingOneof != null) untyped = false;
                if (field.Name is "log_records" or "spans" or "data_points") CountRecord();
                Scan(field.MessageType, (int)input.Position + length, depth + 1);
            }
            if (input.Position != end) throw new InvalidDataException("字段超出消息范围");
            if (untyped) CountRecord();

        }


        // 按请求累计各资源和采集范围内的记录
        void CountRecord()
        {

            if (--maxRecords < 0) throw new BadHttpRequestException("导出批次过大", StatusCodes.Status413PayloadTooLarge);

        }

    }

}