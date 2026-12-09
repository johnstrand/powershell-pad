using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PsPad.Protocol
{
    public static class JsonCodec
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string Serialize<T>(T value)
        {
            if (value == null)
            {
                return "null";
            }

            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var ms = new MemoryStream())
            {
                serializer.WriteObject(ms, value);
                var json = Utf8NoBom.GetString(ms.ToArray());
                // Ensure single-line framing by replacing unescaped CR/LF if any ever occur
                return json.Replace("\r", "\\r").Replace("\n", "\\n");
            }
        }

        public static T? Deserialize<T>(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || json == "null")
            {
                return default;
            }

            var serializer = new DataContractJsonSerializer(typeof(T));
            var bytes = Utf8NoBom.GetBytes(json);
            using (var ms = new MemoryStream(bytes))
            {
                return (T?)serializer.ReadObject(ms);
            }
        }
    }

    public sealed class PipeJsonTransport : IDisposable
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly Stream _stream;
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);
        private bool _disposed;

        public PipeJsonTransport(Stream stream)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
            _writer = new StreamWriter(stream, Utf8NoBom, bufferSize: 8192, leaveOpen: true)
            {
                AutoFlush = true,
                NewLine = "\n"
            };
        }

        public async Task<RpcEnvelope?> ReadEnvelopeAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await _reader.ReadLineAsync().ConfigureAwait(false);
                }
                catch (IOException)
                {
                    return null;
                }
                catch (ObjectDisposedException)
                {
                    return null;
                }

                if (line == null)
                {
                    return null;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                return JsonCodec.Deserialize<RpcEnvelope>(line);
            }

            return null;
        }

        public async Task SendEnvelopeAsync(RpcEnvelope envelope, CancellationToken cancellationToken = default)
        {
            if (_disposed)
            {
                return;
            }

            var json = JsonCodec.Serialize(envelope);
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_disposed)
                {
                    return;
                }

                await _writer.WriteLineAsync(json).ConfigureAwait(false);
                await _writer.FlushAsync().ConfigureAwait(false);
            }
            catch (IOException)
            {
                // Pipe closed
            }
            catch (ObjectDisposedException)
            {
                // Pipe disposed
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public Task SendRequestAsync<T>(string id, string method, T payload, CancellationToken cancellationToken = default)
            => SendEnvelopeAsync(new RpcEnvelope
            {
                Kind = "request",
                Id = id,
                Method = method,
                PayloadJson = JsonCodec.Serialize(payload)
            }, cancellationToken);

        public Task SendResponseAsync<T>(string? id, string method, T payload, CancellationToken cancellationToken = default)
            => SendEnvelopeAsync(new RpcEnvelope
            {
                Kind = "response",
                Id = id,
                Method = method,
                PayloadJson = JsonCodec.Serialize(payload)
            }, cancellationToken);

        public Task SendErrorResponseAsync(string? id, string method, string error, CancellationToken cancellationToken = default)
            => SendEnvelopeAsync(new RpcEnvelope
            {
                Kind = "response",
                Id = id,
                Method = method,
                Error = error
            }, cancellationToken);

        public Task SendEventAsync<T>(string method, T payload, CancellationToken cancellationToken = default)
            => SendEnvelopeAsync(new RpcEnvelope
            {
                Kind = "event",
                Method = method,
                PayloadJson = JsonCodec.Serialize(payload)
            }, cancellationToken);

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try { _writer.Dispose(); } catch { }
            try { _reader.Dispose(); } catch { }
            try { _stream.Dispose(); } catch { }
            _writeLock.Dispose();
        }
    }
}
