using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PsPad.Protocol;

namespace PsPad.App.Services
{
    public sealed class PowerShellWorkerClient : IDisposable
    {
        private readonly string _executablePath;
        private readonly bool _loadProfile;
        private readonly string _initialDirectory;
        private readonly string _assemblyDir;
        private readonly string _pipeName;
        private readonly NamedPipeServerStream _pipe;
        private PipeJsonTransport? _transport;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<RpcEnvelope>> _pending =
            new ConcurrentDictionary<string, TaskCompletionSource<RpcEnvelope>>();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly TaskCompletionSource<ReadyEvent> _readyTcs =
            new TaskCompletionSource<ReadyEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly StringBuilder _stderrBuffer = new StringBuilder();

        private Process? _process;
        private Task? _readLoopTask;
        private bool _disposed;

        public event Action<ReadyEvent>? Ready;
        public event Action<OutputEvent>? OutputReceived;
        public event Action<ProgressEvent>? ProgressReceived;
        public event Action<ExecutionStateEvent>? ExecutionStateChanged;
        public event Action<PromptRequestEvent>? PromptRequested;
        public event Action<string>? WorkerExited;

        public bool IsReady { get; private set; }
        public ReadyEvent? ReadyInfo { get; private set; }

        public PowerShellWorkerClient(
            string executablePath,
            bool loadProfile = false,
            string? initialDirectory = null,
            string? assemblyDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                throw new ArgumentException("PowerShell executable path is required.", nameof(executablePath));
            }

            _executablePath = executablePath;
            _loadProfile = loadProfile;
            _initialDirectory = !string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory)
                ? initialDirectory!
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _assemblyDir = !string.IsNullOrWhiteSpace(assemblyDirectory)
                ? assemblyDirectory!
                : AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _pipeName = "pspad-" + Guid.NewGuid().ToString("N");
            _pipe = new NamedPipeServerStream(
                _pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);
        }

        public async Task<ReadyEvent> StartAsync(CancellationToken cancellationToken = default)
        {
            var protocolDll = Path.Combine(_assemblyDir, "PsPad.Protocol.dll");
            var workerDll = Path.Combine(_assemblyDir, "PsPad.WorkerHost.dll");

            if (!File.Exists(protocolDll) || !File.Exists(workerDll))
            {
                throw new FileNotFoundException($"Missing worker assemblies in '{_assemblyDir}'.");
            }

            var bootstrapScript = BuildBootstrapScript(
                _pipeName,
                _loadProfile,
                _initialDirectory,
                protocolDll,
                workerDll);
            var encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(bootstrapScript));

            var psi = new ProcessStartInfo
            {
                FileName = _executablePath,
                Arguments = $"-NoLogo -NoProfile -NonInteractive -OutputFormat Text -ExecutionPolicy Bypass -STA -EncodedCommand {encodedCommand}",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = _initialDirectory
            };

            _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _process.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    OutputReceived?.Invoke(new OutputEvent
                    {
                        Stream = "output",
                        Text = e.Data,
                        AppendNewLine = true
                    });
                }
            };
            _process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data) && !string.Equals(e.Data.Trim(), "#< CLIXML", StringComparison.Ordinal))
                {
                    lock (_stderrBuffer)
                    {
                        _stderrBuffer.AppendLine(e.Data);
                    }
                    OutputReceived?.Invoke(new OutputEvent
                    {
                        Stream = "error",
                        Text = e.Data,
                        AppendNewLine = true
                    });
                }
            };
            _process.Exited += (_, _) =>
            {
                var exitMsg = $"PowerShell worker process exited (code {_process?.ExitCode ?? -1}).";
                if (!_readyTcs.Task.IsCompleted)
                {
                    string errText;
                    lock (_stderrBuffer)
                    {
                        errText = _stderrBuffer.ToString().Trim();
                    }
                    _readyTcs.TrySetException(new InvalidOperationException(
                        string.IsNullOrEmpty(errText) ? exitMsg : $"{exitMsg}\n{errText}"));
                }

                FailAllPending(exitMsg);
                WorkerExited?.Invoke(exitMsg);
            };

            if (!_process.Start())
            {
                throw new InvalidOperationException($"Failed to start '{_executablePath}'.");
            }

            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
            linkedCts.CancelAfter(TimeSpan.FromSeconds(20));

            // Wait for pipe connection OR early process exit
            var connectTask = _pipe.WaitForConnectionAsync(linkedCts.Token);
            var completed = await Task.WhenAny(connectTask, _readyTcs.Task).ConfigureAwait(false);
            if (completed == _readyTcs.Task)
            {
                // Process failed before connecting
                return await _readyTcs.Task.ConfigureAwait(false);
            }

            await connectTask.ConfigureAwait(false);
            _transport = new PipeJsonTransport(_pipe);
            _readLoopTask = Task.Run(ReadLoopAsync);

            using (linkedCts.Token.Register(() => _readyTcs.TrySetCanceled(linkedCts.Token)))
            {
                return await _readyTcs.Task.ConfigureAwait(false);
            }
        }

        private static string BuildBootstrapScript(
            string pipeName,
            bool loadProfile,
            string initialDirectory,
            string protocolDll,
            string workerDll)
        {
            static string Esc(string s) => s.Replace("'", "''");
            var loadBool = loadProfile ? "$true" : "$false";

            return
                "$ErrorActionPreference = 'Stop'\n" +
                "try {\n" +
                "  Add-Type -AssemblyName System.Runtime.Serialization -ErrorAction SilentlyContinue\n" +
                $"  Add-Type -Path '{Esc(protocolDll)}'\n" +
                $"  Add-Type -Path '{Esc(workerDll)}'\n" +
                $"  [PsPad.WorkerHost.WorkerServer]::Run('{Esc(pipeName)}', {loadBool}, '{Esc(initialDirectory)}')\n" +
                "} catch {\n" +
                "  [Console]::Error.WriteLine($_.Exception.ToString())\n" +
                "  exit 1\n" +
                "}\n";
        }

        private async Task ReadLoopAsync()
        {
            try
            {
                if (_transport == null)
                {
                    return;
                }
                while (!_cts.IsCancellationRequested)
                {
                    var env = await _transport.ReadEnvelopeAsync(_cts.Token).ConfigureAwait(false);
                    if (env == null)
                    {
                        break;
                    }

                    if (string.Equals(env.Kind, "response", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrEmpty(env.Id) && _pending.TryRemove(env.Id!, out var tcs))
                        {
                            tcs.TrySetResult(env);
                        }
                    }
                    else if (string.Equals(env.Kind, "event", StringComparison.OrdinalIgnoreCase))
                    {
                        DispatchEvent(env);
                    }
                }
            }
            catch
            {
                // Pipe closed
            }
        }

        private void DispatchEvent(RpcEnvelope env)
        {
            switch (env.Method)
            {
                case RpcMethods.Ready:
                {
                    var evt = JsonCodec.Deserialize<ReadyEvent>(env.PayloadJson) ?? new ReadyEvent();
                    IsReady = true;
                    ReadyInfo = evt;
                    _readyTcs.TrySetResult(evt);
                    Ready?.Invoke(evt);
                    break;
                }
                case RpcMethods.Output:
                {
                    var evt = JsonCodec.Deserialize<OutputEvent>(env.PayloadJson);
                    if (evt != null)
                    {
                        OutputReceived?.Invoke(evt);
                    }
                    break;
                }
                case RpcMethods.Progress:
                {
                    var evt = JsonCodec.Deserialize<ProgressEvent>(env.PayloadJson);
                    if (evt != null)
                    {
                        ProgressReceived?.Invoke(evt);
                    }
                    break;
                }
                case RpcMethods.ExecutionState:
                {
                    var evt = JsonCodec.Deserialize<ExecutionStateEvent>(env.PayloadJson);
                    if (evt != null)
                    {
                        ExecutionStateChanged?.Invoke(evt);
                    }
                    break;
                }
                case RpcMethods.PromptRequest:
                {
                    var evt = JsonCodec.Deserialize<PromptRequestEvent>(env.PayloadJson);
                    if (evt != null)
                    {
                        PromptRequested?.Invoke(evt);
                    }
                    break;
                }
            }
        }

        private async Task<TResp?> SendRpcAsync<TReq, TResp>(string method, TReq payload, int timeoutMs = 8000, CancellationToken cancellationToken = default)
            where TResp : class
        {
            if (_disposed || _transport == null)
            {
                return null;
            }

            var id = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<RpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;

            try
            {
                await _transport.SendRequestAsync(id, method, payload, cancellationToken).ConfigureAwait(false);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
                timeoutCts.CancelAfter(timeoutMs);
                using (timeoutCts.Token.Register(() => tcs.TrySetCanceled()))
                {
                    var respEnv = await tcs.Task.ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(respEnv.Error))
                    {
                        throw new InvalidOperationException(respEnv.Error);
                    }
                    return JsonCodec.Deserialize<TResp>(respEnv.PayloadJson);
                }
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        private void FailAllPending(string reason)
        {
            foreach (var key in _pending.Keys)
            {
                if (_pending.TryRemove(key, out var tcs))
                {
                    tcs.TrySetException(new IOException(reason));
                }
            }
        }

        public Task<ExecuteAckResponse?> ExecuteAsync(string script, int consoleWidth = 120, bool isConsoleCommand = false, CancellationToken ct = default)
            => SendRpcAsync<ExecuteRequest, ExecuteAckResponse>(
                RpcMethods.Execute,
                new ExecuteRequest
                {
                    Script = script,
                    ConsoleWidth = consoleWidth,
                    IsConsoleCommand = isConsoleCommand
                },
                timeoutMs: 5000,
                cancellationToken: ct);

        public Task<AckResponse?> StopAsync(CancellationToken ct = default)
            => SendRpcAsync<StopRequest, AckResponse>(RpcMethods.Stop, new StopRequest(), timeoutMs: 3000, cancellationToken: ct);

        public Task<AckResponse?> SetSizeAsync(int width, int height, CancellationToken ct = default)
            => SendRpcAsync<SetSizeRequest, AckResponse>(RpcMethods.SetSize, new SetSizeRequest { Width = width, Height = height }, timeoutMs: 2000, cancellationToken: ct);

        public Task<CompleteResponse?> CompleteAsync(string script, int cursorOffset, CancellationToken ct = default)
            => SendRpcAsync<CompleteRequest, CompleteResponse>(
                RpcMethods.Complete,
                new CompleteRequest { Script = script, CursorOffset = cursorOffset },
                timeoutMs: 15000,
                cancellationToken: ct);

        public Task<DiagnosticsResponse?> GetDiagnosticsAsync(string script, bool runScriptAnalyzer, CancellationToken ct = default)
            => SendRpcAsync<DiagnosticsRequest, DiagnosticsResponse>(
                RpcMethods.Diagnostics,
                new DiagnosticsRequest { Script = script, RunScriptAnalyzer = runScriptAnalyzer },
                timeoutMs: 15000,
                cancellationToken: ct);

        public Task<HoverResponse?> GetHoverAsync(string script, int line, int column, int cursorOffset, CancellationToken ct = default)
            => SendRpcAsync<HoverRequest, HoverResponse>(
                RpcMethods.Hover,
                new HoverRequest { Script = script, Line = line, Column = column, CursorOffset = cursorOffset },
                timeoutMs: 15000,
                cancellationToken: ct);

        public Task<SignatureHelpResponse?> GetSignatureHelpAsync(string script, int cursorOffset, CancellationToken ct = default)
            => SendRpcAsync<SignatureHelpRequest, SignatureHelpResponse>(
                RpcMethods.SignatureHelp,
                new SignatureHelpRequest { Script = script, CursorOffset = cursorOffset },
                timeoutMs: 15000,
                cancellationToken: ct);

        public Task<FormatResponse?> FormatAsync(string script, CancellationToken ct = default)
            => SendRpcAsync<FormatRequest, FormatResponse>(
                RpcMethods.Format,
                new FormatRequest { Script = script },
                timeoutMs: 20000,
                cancellationToken: ct);

        public Task<GetVariablesResponse?> GetVariablesAsync(bool includeAutomatic, CancellationToken ct = default)
            => SendRpcAsync<GetVariablesRequest, GetVariablesResponse>(
                RpcMethods.GetVariables,
                new GetVariablesRequest { IncludeAutomatic = includeAutomatic },
                timeoutMs: 15000,
                cancellationToken: ct);

        public Task<GetCommandsResponse?> GetCommandsAsync(string? filter = null, string? moduleName = null, bool forceRefresh = false, CancellationToken ct = default)
            => SendRpcAsync<GetCommandsRequest, GetCommandsResponse>(
                RpcMethods.GetCommands,
                new GetCommandsRequest { Filter = filter, ModuleName = moduleName, ForceRefresh = forceRefresh },
                timeoutMs: 45000,
                cancellationToken: ct);

        public Task<GetCommandDetailResponse?> GetCommandDetailAsync(string name, CancellationToken ct = default)
            => SendRpcAsync<GetCommandDetailRequest, GetCommandDetailResponse>(
                RpcMethods.GetCommandDetail,
                new GetCommandDetailRequest { Name = name },
                timeoutMs: 15000,
                cancellationToken: ct);

        public Task<AckResponse?> SendPromptResponseAsync(PromptResponseMessage response, CancellationToken ct = default)
            => SendRpcAsync<PromptResponseMessage, AckResponse>(
                RpcMethods.PromptResponse,
                response,
                timeoutMs: 3000,
                cancellationToken: ct);

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                if (_pipe.IsConnected && _transport != null)
                {
                    _ = _transport.SendRequestAsync(Guid.NewGuid().ToString("N"), RpcMethods.Shutdown, new ShutdownRequest());
                }
            }
            catch { }

            _cts.Cancel();
            try { _transport?.Dispose(); } catch { }
            try { _pipe.Dispose(); } catch { }

            if (_process != null)
            {
                try
                {
                    if (!_process.HasExited)
                    {
                        if (!_process.WaitForExit(350))
                        {
                            _process.Kill(entireProcessTree: true);
                        }
                    }
                }
                catch { }
                finally
                {
                    _process.Dispose();
                    _process = null;
                }
            }

            _cts.Dispose();
        }
    }
}
