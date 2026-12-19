using Google.Protobuf;
using Code = Google.Rpc.Code;
using Microsoft.EntityFrameworkCore;
using Observability.Database.Persistence;
using Observability.Database.Writers;
using Observability.Server.Libraries;
using Observability.Server.Models;
using Observability.Server.Processors;
using StackExchange.Redis;
using System.Buffers;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Observability.Server.Services;

/// <summary>共享接收容量和认证配置，每次请求使用独立作用域的写入器</summary>
internal sealed class OtlpReceiver(ReceiverOptions options, ILogger<OtlpReceiver> logger) : IDisposable
{

    private readonly byte[] keyHash = SHA256.HashData(Encoding.UTF8.GetBytes(options.ApiKey));
    private readonly SemaphoreSlim capacity = new(options.MaxConcurrentWrites, options.MaxConcurrentWrites);


    /// <summary>先鉴权和限流，批次中存在有效记录时才解析写入器并提交</summary>
    public async Task<OtlpResult> ExportAsync<TRequest, TRecord>(HttpRequest request, MessageParser<TRequest> parser, Func<TRequest, ReceiverOptions, TelemetryBatch<TRecord>> map, Func<TelemetryBatch<TRecord>, IMessage> response, CancellationToken cancellationToken) where TRequest : IMessage<TRequest>, new() where TRecord : TelemetryRecord
    {

        var keys = request.Headers["X-Api-Key"];
        if (keys.Count != 1 || !CryptographicOperations.FixedTimeEquals(keyHash, SHA256.HashData(Encoding.UTF8.GetBytes(keys[0]!))))
            return OtlpResult.Error(401, Code.Unauthenticated, "Invalid API key");

        var encoding = request.Headers.ContentEncoding.ToString();
        var gzip = string.Equals(encoding, "gzip", StringComparison.OrdinalIgnoreCase);
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) || !string.Equals(type.MediaType, OtlpResult.ContentType, StringComparison.OrdinalIgnoreCase) ||
            (!gzip && encoding.Length != 0 && !string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase)))
            return OtlpResult.Error(415, Code.InvalidArgument, "Expected OTLP binary protobuf with identity or gzip encoding");

        if (!await capacity.WaitAsync(0, cancellationToken))
            return OtlpResult.Error(429, Code.ResourceExhausted, "Receiver busy");

        try
        {
            TelemetryBatch<TRecord> batch;
            try
            {
                var body = await ReadAsync(request, gzip, cancellationToken);
                OtlpBatchGuard.Check(body, new TRequest().Descriptor, options.MaxRecordsPerRequest, cancellationToken);
                batch = map(parser.WithDiscardUnknownFields(true).ParseFrom(body.Span), options);
            }
            catch (BadHttpRequestException exception) when (exception.StatusCode == 413)
            {
                return OtlpResult.Error(413, Code.ResourceExhausted, "Request or batch too large");
            }
            catch (Exception exception) when (exception is InvalidDataException or InvalidProtocolBufferException or BadHttpRequestException)
            {
                return OtlpResult.Error(400, Code.InvalidArgument, "Invalid OTLP payload");
            }

            if (batch.Records.Count > 0)
            {
                var writer = request.HttpContext.RequestServices.GetRequiredService<TelemetryWriter>();
                await writer.WriteAsync(batch.Records, cancellationToken);
            }
            return new OtlpResult(200, response(batch));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is DbUpdateException or System.Data.Common.DbException or RedisException or TimeoutException or InvalidOperationException)
        {
            logger.LogError("观测存储未能确认提交，错误类型 {ErrorType}", exception.GetBaseException().GetType().Name);
            return OtlpResult.Error(503, Code.Unavailable, "Storage unavailable");
        }
        catch (Exception exception)
        {
            logger.LogError("观测接收失败，错误类型 {ErrorType}", exception.GetType().Name);
            return OtlpResult.Error(500, Code.Internal, "Export failed");
        }
        finally
        {
            capacity.Release();
        }

    }


    /// <summary>由 Kestrel 限制线上字节数，逐块限制解压后大小</summary>
    private async Task<ReadOnlyMemory<byte>> ReadAsync(HttpRequest request, bool gzip, CancellationToken cancellationToken)
    {

        if (request.ContentLength > options.MaxRequestBodySize)
            throw new BadHttpRequestException("请求体过大", 413);

        if (gzip)
        {
            var prefix = await request.BodyReader.ReadAtLeastAsync(20, cancellationToken);
            var incomplete = prefix.Buffer.Length < 20;
            request.BodyReader.AdvanceTo(prefix.Buffer.Start, prefix.Buffer.Start);
            if (incomplete)
                throw new InvalidDataException("gzip 消息不完整");
        }

        await using var decompressor = gzip ? new GZipStream(request.BodyReader.AsStream(leaveOpen: true), CompressionMode.Decompress) : null;
        var input = decompressor ?? request.Body;
        var buffer = new ArrayBufferWriter<byte>();
        while (true)
        {
            var count = await input.ReadAsync(buffer.GetMemory(8192), cancellationToken);
            if (count == 0)
                return buffer.WrittenMemory;
            if (count > options.MaxRequestBodySize - buffer.WrittenCount)
                throw new BadHttpRequestException("解压后请求体过大", 413);
            buffer.Advance(count);
        }

    }


    /// <summary>释放并发配额</summary>
    public void Dispose() => capacity.Dispose();

}
