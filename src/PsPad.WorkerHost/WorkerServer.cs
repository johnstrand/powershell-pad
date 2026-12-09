using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PsPad.Protocol;

namespace PsPad.WorkerHost
{
    public sealed class WorkerServer : IDisposable
    {
        private static readonly HashSet<string> AutomaticVariableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "$", "?", "^", "_", "args", "ConfirmPreference", "ConsoleFileName", "DebugPreference",
            "EnabledExperimentalFeatures", "Error", "ErrorActionPreference", "ErrorView",
            "ExecutionContext", "false", "FormatEnumerationLimit", "HOME", "Host",
            "InformationPreference", "input", "IsCoreCLR", "IsLinux", "IsMacOS", "IsWindows",
            "LASTEXITCODE", "Matches", "MaximumAliasCount", "MaximumDriveCount",
            "MaximumErrorCount", "MaximumFunctionCount", "MaximumHistoryCount",
            "MaximumVariableCount", "MyInvocation", "NestedPromptLevel", "null", "OFS",
            "OutputEncoding", "PID", "PROFILE", "ProgressPreference", "PSBoundParameters",
            "PSCommandPath", "PSCulture", "PSDefaultParameterValues", "PSEdition",
            "PSEmailServer", "PSHOME", "PSItem", "PSScriptRoot", "PSSessionApplicationName",
            "PSSessionConfigurationName", "PSSessionOption", "PSUICulture", "PSVersionTable",
            "PWD", "ReportErrorShowExceptionClass", "ReportErrorShowInnerException",
            "ReportErrorShowSource", "ReportErrorShowStackTrace", "Sender", "ShellId",
            "StackTrace", "this", "true", "VerbosePreference", "WarningPreference",
            "WhatIfPreference"
        };

        private readonly PipeJsonTransport _transport;
        private readonly PsPadHostUI _ui;
        private readonly PsPadHost _host;
        private readonly Runspace _runspace;
        private readonly SemaphoreSlim _runspaceLock = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _shutdownCts = new CancellationTokenSource();
        private readonly ConcurrentDictionary<string, CommandDetailCacheEntry> _commandDetailCache =
            new ConcurrentDictionary<string, CommandDetailCacheEntry>(StringComparer.OrdinalIgnoreCase);

        private volatile PowerShell? _activePowerShell;
        private volatile bool _isExecuting;
        private bool _hasScriptAnalyzer;
        private List<CommandDto>? _cachedCommands;
        private List<string>? _cachedModules;
        private bool _disposed;

        private sealed class CommandDetailCacheEntry
        {
            public string Name { get; set; } = string.Empty;
            public string ModuleName { get; set; } = string.Empty;
            public string Synopsis { get; set; } = string.Empty;
            public string Syntax { get; set; } = string.Empty;
            public List<CommandParameterDto> Parameters { get; set; } = new List<CommandParameterDto>();
            public List<SignatureDto> Signatures { get; set; } = new List<SignatureDto>();
        }

        private WorkerServer(PipeJsonTransport transport)
        {
            _transport = transport;
            _ui = new PsPadHostUI(EmitEventFireAndForget);
            _host = new PsPadHost(_ui, () => _shutdownCts.Cancel());
            _runspace = RunspaceFactory.CreateRunspace(_host);
            _runspace.Open();
        }

        public static void Run(string pipeName, bool loadProfile, string initialDirectory)
        {
            if (string.IsNullOrWhiteSpace(pipeName))
            {
                throw new ArgumentException("Pipe name is required.", nameof(pipeName));
            }

            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(15000);
            using var transport = new PipeJsonTransport(pipe);
            using var server = new WorkerServer(transport);
            server.InitializeAndRunAsync(loadProfile, initialDirectory).GetAwaiter().GetResult();
        }

        private async Task InitializeAndRunAsync(bool loadProfile, string initialDirectory)
        {
            string psVersion = string.Empty;
            string edition = string.Empty;
            string currentDir = Environment.CurrentDirectory;
            bool profileLoaded = false;
            string? profileError = null;

            await _runspaceLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
                {
                    try
                    {
                        _runspace.SessionStateProxy.Path.SetLocation(initialDirectory);
                    }
                    catch
                    {
                        // Keep default location if inaccessible
                    }
                }

                if (loadProfile)
                {
                    try
                    {
                        using var ps = CreateAttachedPowerShell();
                        ps.AddScript(@"
                            foreach ($p in @($PROFILE.CurrentUserAllHosts, $PROFILE.CurrentUserCurrentHost)) {
                                if ($p -and (Test-Path -LiteralPath $p)) {
                                    . $p
                                }
                            }
                        ", useLocalScope: false);
                        ps.Invoke();
                        profileLoaded = true;
                    }
                    catch (Exception ex)
                    {
                        profileError = ex.Message;
                    }
                }

                using (var ps = CreateAttachedPowerShell())
                {
                    ps.AddScript(@"
                        $v = $PSVersionTable.PSVersion.ToString()
                        $e = if ($PSVersionTable.PSEdition) { $PSVersionTable.PSEdition.ToString() } else { 'Desktop' }
                        $d = $PWD.Path
                        $sa = $null -ne (Get-Module -ListAvailable -Name PSScriptAnalyzer | Select-Object -First 1)
                        [PSCustomObject]@{ Version = $v; Edition = $e; Dir = $d; HasSA = $sa }
                    ");
                    var results = ps.Invoke();
                    if (results.Count > 0 && results[0] != null)
                    {
                        psVersion = results[0].Properties["Version"]?.Value?.ToString() ?? string.Empty;
                        edition = results[0].Properties["Edition"]?.Value?.ToString() ?? "Core";
                        currentDir = results[0].Properties["Dir"]?.Value?.ToString() ?? currentDir;
                        _hasScriptAnalyzer = Convert.ToBoolean(results[0].Properties["HasSA"]?.Value ?? false);
                    }
                }
            }
            finally
            {
                _runspaceLock.Release();
            }

            await _transport.SendEventAsync(RpcMethods.Ready, new ReadyEvent
            {
                PSVersion = psVersion,
                Edition = edition,
                CurrentDirectory = currentDir,
                HasScriptAnalyzer = _hasScriptAnalyzer,
                ProfileLoaded = profileLoaded,
                ProfileError = profileError
            }).ConfigureAwait(false);

            await ReadLoopAsync().ConfigureAwait(false);
        }

        private PowerShell CreateAttachedPowerShell()
        {
            var ps = PowerShell.Create();
            ps.Runspace = _runspace;
            return ps;
        }

        private void EmitEventFireAndForget(string method, object payload)
        {
            if (_disposed || _shutdownCts.IsCancellationRequested)
            {
                return;
            }

            // Send synchronously in strict FIFO order so output events never arrive after ExecutionState(IsRunning=false).
            try
            {
                switch (payload)
                {
                    case OutputEvent oe:
                        _transport.SendEventAsync(method, oe).GetAwaiter().GetResult();
                        break;
                    case ProgressEvent pe:
                        _transport.SendEventAsync(method, pe).GetAwaiter().GetResult();
                        break;
                    case PromptRequestEvent pre:
                        _transport.SendEventAsync(method, pre).GetAwaiter().GetResult();
                        break;
                    case ExecutionStateEvent ese:
                        _transport.SendEventAsync(method, ese).GetAwaiter().GetResult();
                        break;
                }
            }
            catch
            {
                // Ignore send failures during shutdown
            }
        }

        private async Task ReadLoopAsync()
        {
            while (!_shutdownCts.IsCancellationRequested)
            {
                var envelope = await _transport.ReadEnvelopeAsync(_shutdownCts.Token).ConfigureAwait(false);
                if (envelope == null)
                {
                    break;
                }

                if (!string.Equals(envelope.Kind, "request", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Dispatch each request so reader loop NEVER blocks (critical for Stop & PromptResponse!)
                _ = Task.Run(() => HandleRequestAsync(envelope));
            }
        }

        private async Task HandleRequestAsync(RpcEnvelope req)
        {
            try
            {
                switch (req.Method)
                {
                    case RpcMethods.Execute:
                    {
                        var payload = JsonCodec.Deserialize<ExecuteRequest>(req.PayloadJson) ?? new ExecuteRequest();
                        var accepted = StartExecution(payload);
                        await _transport.SendResponseAsync(req.Id, req.Method, new ExecuteAckResponse { Accepted = accepted }).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.Stop:
                    {
                        StopExecution();
                        await _transport.SendResponseAsync(req.Id, req.Method, new AckResponse { Ok = true }).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.SetSize:
                    {
                        var payload = JsonCodec.Deserialize<SetSizeRequest>(req.PayloadJson) ?? new SetSizeRequest();
                        _ui.UpdateSize(payload.Width, payload.Height);
                        await _transport.SendResponseAsync(req.Id, req.Method, new AckResponse { Ok = true }).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.PromptResponse:
                    {
                        var payload = JsonCodec.Deserialize<PromptResponseMessage>(req.PayloadJson);
                        if (payload != null)
                        {
                            _ui.CompletePrompt(payload);
                        }
                        await _transport.SendResponseAsync(req.Id, req.Method, new AckResponse { Ok = true }).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.Diagnostics:
                    {
                        var payload = JsonCodec.Deserialize<DiagnosticsRequest>(req.PayloadJson) ?? new DiagnosticsRequest();
                        var resp = await GetDiagnosticsAsync(payload).ConfigureAwait(false);
                        await _transport.SendResponseAsync(req.Id, req.Method, resp).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.Complete:
                    {
                        var payload = JsonCodec.Deserialize<CompleteRequest>(req.PayloadJson) ?? new CompleteRequest();
                        var resp = await GetCompletionsAsync(payload).ConfigureAwait(false);
                        await _transport.SendResponseAsync(req.Id, req.Method, resp).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.Hover:
                    {
                        var payload = JsonCodec.Deserialize<HoverRequest>(req.PayloadJson) ?? new HoverRequest();
                        var resp = await GetHoverAsync(payload).ConfigureAwait(false);
                        await _transport.SendResponseAsync(req.Id, req.Method, resp).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.SignatureHelp:
                    {
                        var payload = JsonCodec.Deserialize<SignatureHelpRequest>(req.PayloadJson) ?? new SignatureHelpRequest();
                        var resp = await GetSignatureHelpAsync(payload).ConfigureAwait(false);
                        await _transport.SendResponseAsync(req.Id, req.Method, resp).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.Format:
                    {
                        var payload = JsonCodec.Deserialize<FormatRequest>(req.PayloadJson) ?? new FormatRequest();
                        var resp = await FormatScriptAsync(payload).ConfigureAwait(false);
                        await _transport.SendResponseAsync(req.Id, req.Method, resp).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.GetVariables:
                    {
                        var payload = JsonCodec.Deserialize<GetVariablesRequest>(req.PayloadJson) ?? new GetVariablesRequest();
                        var resp = await GetVariablesAsync(payload).ConfigureAwait(false);
                        await _transport.SendResponseAsync(req.Id, req.Method, resp).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.GetCommands:
                    {
                        var payload = JsonCodec.Deserialize<GetCommandsRequest>(req.PayloadJson) ?? new GetCommandsRequest();
                        var resp = await GetCommandsAsync(payload).ConfigureAwait(false);
                        await _transport.SendResponseAsync(req.Id, req.Method, resp).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.GetCommandDetail:
                    {
                        var payload = JsonCodec.Deserialize<GetCommandDetailRequest>(req.PayloadJson) ?? new GetCommandDetailRequest();
                        var resp = await GetCommandDetailAsync(payload).ConfigureAwait(false);
                        await _transport.SendResponseAsync(req.Id, req.Method, resp).ConfigureAwait(false);
                        break;
                    }
                    case RpcMethods.Shutdown:
                    {
                        StopExecution();
                        await _transport.SendResponseAsync(req.Id, req.Method, new AckResponse { Ok = true }).ConfigureAwait(false);
                        _shutdownCts.Cancel();
                        break;
                    }
                    default:
                    {
                        await _transport.SendErrorResponseAsync(req.Id, req.Method, $"Unknown method: {req.Method}").ConfigureAwait(false);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                await _transport.SendErrorResponseAsync(req.Id, req.Method, ex.Message).ConfigureAwait(false);
            }
        }

        private bool StartExecution(ExecuteRequest request)
        {
            if (_isExecuting)
            {
                return false;
            }

            _isExecuting = true;
            var thread = new Thread(() => ExecuteOnThread(request))
            {
                IsBackground = true,
                Name = "PsPad.Execution"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return true;
        }

        private void ExecuteOnThread(ExecuteRequest request)
        {
            var sw = Stopwatch.StartNew();
            bool exitSuccess = true;
            string currentDir = string.Empty;

            EmitEventFireAndForget(RpcMethods.ExecutionState, new ExecutionStateEvent
            {
                IsRunning = true,
                CurrentDirectory = GetCurrentDirectorySafe(),
                ExitSuccess = true,
                DurationMs = 0
            });

            _runspaceLock.Wait();
            try
            {
                if (request.ConsoleWidth > 0)
                {
                    _ui.UpdateSize(request.ConsoleWidth, 40);
                }

                if (!string.IsNullOrWhiteSpace(request.WorkingDirectory) && Directory.Exists(request.WorkingDirectory))
                {
                    try
                    {
                        _runspace.SessionStateProxy.Path.SetLocation(request.WorkingDirectory);
                    }
                    catch
                    {
                        // Ignore invalid directory change
                    }
                }

                using var ps = CreateAttachedPowerShell();
                _activePowerShell = ps;
                var emittedErrors = new HashSet<ErrorRecord>();
                ps.Streams.Error.DataAdded += (_, args) =>
                {
                    if (args.Index >= 0 && args.Index < ps.Streams.Error.Count)
                    {
                        var record = ps.Streams.Error[args.Index];
                        if (record != null)
                        {
                            bool shouldEmit;
                            lock (emittedErrors)
                            {
                                shouldEmit = emittedErrors.Add(record);
                            }
                            if (shouldEmit)
                            {
                                _ui.WriteErrorLine(FormatErrorRecord(record, record.ToString()));
                            }
                        }
                    }
                };

                try
                {
                    if (!string.IsNullOrWhiteSpace(request.Script))
                    {
                        ps.AddScript(request.Script, useLocalScope: false);
                        ps.AddCommand("Out-Default");
                        ps.Invoke();
                        if (ps.HadErrors)
                        {
                            exitSuccess = false;
                        }
                    }
                }
                catch (PipelineStoppedException)
                {
                    exitSuccess = false;
                    _ui.WriteWarningLine("Execution stopped.");
                }
                catch (RuntimeException rex)
                {
                    exitSuccess = false;
                    bool shouldEmit = true;
                    if (rex.ErrorRecord != null)
                    {
                        lock (emittedErrors)
                        {
                            shouldEmit = emittedErrors.Add(rex.ErrorRecord);
                        }
                    }
                    if (shouldEmit)
                    {
                        _ui.WriteErrorLine(FormatErrorRecord(rex.ErrorRecord, rex.Message));
                    }
                }
                catch (Exception ex)
                {
                    exitSuccess = false;
                    _ui.WriteErrorLine(ex.Message);
                }
                finally
                {
                    _activePowerShell = null;
                    // Clear any leftover progress bar (PS 5.1 requires a non-empty activity string)
                    try
                    {
                        _ui.WriteProgress(0, new ProgressRecord(0, "Done", "Completed")
                        {
                            RecordType = ProgressRecordType.Completed
                        });
                    }
                    catch
                    {
                        // Ignore host progress errors
                    }
                    currentDir = GetCurrentDirectorySafe();
                }
            }
            finally
            {
                _isExecuting = false;
                _runspaceLock.Release();
                sw.Stop();

                EmitEventFireAndForget(RpcMethods.ExecutionState, new ExecutionStateEvent
                {
                    IsRunning = false,
                    CurrentDirectory = currentDir,
                    ExitSuccess = exitSuccess,
                    DurationMs = sw.ElapsedMilliseconds
                });
            }
        }

        private void StopExecution()
        {
            _ui.CancelAllPrompts();
            var ps = _activePowerShell;
            if (ps != null)
            {
                try
                {
                    ps.Stop();
                }
                catch
                {
                    // Ignore race during completion
                }
            }
        }

        private string GetCurrentDirectorySafe()
        {
            try
            {
                return _runspace.SessionStateProxy.Path.CurrentLocation.Path;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string FormatErrorRecord(ErrorRecord? record, string fallback)
        {
            if (record == null)
            {
                return fallback;
            }

            var sb = new StringBuilder();
            sb.Append(record.Exception?.Message ?? fallback);
            if (record.InvocationInfo != null && !string.IsNullOrWhiteSpace(record.InvocationInfo.PositionMessage))
            {
                sb.AppendLine();
                sb.Append(record.InvocationInfo.PositionMessage);
            }
            return sb.ToString();
        }

        private async Task<DiagnosticsResponse> GetDiagnosticsAsync(DiagnosticsRequest request)
        {
            var items = new List<DiagnosticDto>();
            var script = request.Script ?? string.Empty;

            // AST syntax parsing does NOT need the runspace at all
            Parser.ParseInput(script, out _, out ParseError[] parseErrors);
            if (parseErrors != null)
            {
                foreach (var err in parseErrors)
                {
                    var startLine = Math.Max(1, err.Extent.StartLineNumber);
                    var startCol = Math.Max(1, err.Extent.StartColumnNumber);
                    var endLine = Math.Max(startLine, err.Extent.EndLineNumber);
                    var endCol = Math.Max(1, err.Extent.EndColumnNumber);
                    if (endLine == startLine && endCol <= startCol)
                    {
                        endCol = startCol + 1;
                    }

                    items.Add(new DiagnosticDto
                    {
                        StartLine = startLine,
                        StartColumn = startCol,
                        EndLine = endLine,
                        EndColumn = endCol,
                        Message = err.Message,
                        Severity = "Error",
                        RuleName = err.ErrorId
                    });
                }
            }

            if (request.RunScriptAnalyzer && _hasScriptAnalyzer && !string.IsNullOrWhiteSpace(script))
            {
                if (await _runspaceLock.WaitAsync(0).ConfigureAwait(false))
                {
                    try
                    {
                        using var ps = CreateAttachedPowerShell();
                        ps.AddCommand("Invoke-ScriptAnalyzer")
                          .AddParameter("ScriptDefinition", script);
                        var records = ps.Invoke();
                        foreach (var r in records)
                        {
                            if (r == null) continue;
                            var severityStr = r.Properties["Severity"]?.Value?.ToString() ?? "Warning";
                            var mappedSeverity = severityStr switch
                            {
                                "Error" or "ParseError" => "Error",
                                "Information" => "Information",
                                _ => "Warning"
                            };

                            var extent = r.Properties["Extent"]?.Value as IScriptExtent;
                            int sl = extent != null ? Math.Max(1, extent.StartLineNumber) : Math.Max(1, Convert.ToInt32(r.Properties["Line"]?.Value ?? 1));
                            int sc = extent != null ? Math.Max(1, extent.StartColumnNumber) : Math.Max(1, Convert.ToInt32(r.Properties["Column"]?.Value ?? 1));
                            int el = extent != null ? Math.Max(sl, extent.EndLineNumber) : sl;
                            int ec = extent != null ? Math.Max(1, extent.EndColumnNumber) : sc + 1;
                            if (el == sl && ec <= sc) ec = sc + 1;

                            items.Add(new DiagnosticDto
                            {
                                StartLine = sl,
                                StartColumn = sc,
                                EndLine = el,
                                EndColumn = ec,
                                Message = r.Properties["Message"]?.Value?.ToString() ?? string.Empty,
                                Severity = mappedSeverity,
                                RuleName = r.Properties["RuleName"]?.Value?.ToString()
                            });
                        }
                    }
                    catch
                    {
                        // Ignore ScriptAnalyzer runtime errors during live typing
                    }
                    finally
                    {
                        _runspaceLock.Release();
                    }
                }
            }

            return new DiagnosticsResponse
            {
                Items = items,
                HasScriptAnalyzer = _hasScriptAnalyzer
            };
        }

        private async Task<CompleteResponse> GetCompletionsAsync(CompleteRequest request)
        {
            var script = request.Script ?? string.Empty;
            var offset = Math.Max(0, Math.Min(request.CursorOffset, script.Length));

            if (!await _runspaceLock.WaitAsync(50).ConfigureAwait(false))
            {
                return new CompleteResponse();
            }

            try
            {
                using var ps = CreateAttachedPowerShell();
                var completion = CommandCompletion.CompleteInput(script, offset, null, ps);
                var items = new List<CompletionItemDto>();
                if (completion?.CompletionMatches != null)
                {
                    foreach (var match in completion.CompletionMatches)
                    {
                        items.Add(new CompletionItemDto
                        {
                            CompletionText = match.CompletionText ?? string.Empty,
                            ListItemText = string.IsNullOrEmpty(match.ListItemText) ? (match.CompletionText ?? string.Empty) : match.ListItemText,
                            ToolTip = match.ToolTip ?? string.Empty,
                            ResultType = match.ResultType.ToString()
                        });
                    }
                }

                if (items.Count == 0 && TryBuildVariableFallback(script, offset, ps, out var fallbackResponse))
                {
                    return fallbackResponse;
                }

                return new CompleteResponse
                {
                    ReplacementIndex = completion?.ReplacementIndex ?? offset,
                    ReplacementLength = completion?.ReplacementLength ?? 0,
                    Items = items
                };
            }
            catch
            {
                return new CompleteResponse();
            }
            finally
            {
                _runspaceLock.Release();
            }
        }

        private static bool TryBuildVariableFallback(string script, int offset, PowerShell ps, out CompleteResponse response)
        {
            response = new CompleteResponse();
            if (offset <= 0 || offset > script.Length)
            {
                return false;
            }

            int pos = offset - 1;
            while (pos >= 0 && (char.IsLetterOrDigit(script[pos]) || script[pos] == '_'))
            {
                pos--;
            }

            if (pos < 0 || script[pos] != '$')
            {
                return false;
            }

            int dollarIdx = pos;
            string prefix = script.Substring(dollarIdx + 1, offset - (dollarIdx + 1));
            var candidates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var ast = Parser.ParseInput(script, out _, out _);
            if (ast != null)
            {
                foreach (var paramAst in ast.FindAll(n => n is ParameterAst, searchNestedScriptBlocks: true).OfType<ParameterAst>())
                {
                    var name = paramAst.Name?.VariablePath?.UserPath;
                    if (!string.IsNullOrEmpty(name) && !candidates.ContainsKey(name!))
                    {
                        candidates[name!] = "Script/Function parameter";
                    }
                }

                foreach (var assignAst in ast.FindAll(n => n is AssignmentStatementAst, searchNestedScriptBlocks: true).OfType<AssignmentStatementAst>())
                {
                    if (assignAst.Left is VariableExpressionAst lhs)
                    {
                        var name = lhs.VariablePath?.UserPath;
                        if (!string.IsNullOrEmpty(name) && !candidates.ContainsKey(name!))
                        {
                            candidates[name!] = "Script variable";
                        }
                    }
                }

                foreach (var foreachAst in ast.FindAll(n => n is ForEachStatementAst, searchNestedScriptBlocks: true).OfType<ForEachStatementAst>())
                {
                    var name = foreachAst.Variable?.VariablePath?.UserPath;
                    if (!string.IsNullOrEmpty(name) && !candidates.ContainsKey(name!))
                    {
                        candidates[name!] = "Loop variable";
                    }
                }
            }

            try
            {
                ps.Commands.Clear();
                ps.AddCommand("Get-Variable");
                foreach (var item in ps.Invoke())
                {
                    if (item?.BaseObject is PSVariable v && !string.IsNullOrEmpty(v.Name) && !candidates.ContainsKey(v.Name))
                    {
                        var typeName = v.Value == null ? "null" : v.Value.GetType().Name;
                        candidates[v.Name] = $"[{typeName}] {FormatValuePreview(v.Value, 80)}";
                    }
                }
            }
            catch
            {
                // Ignore session variable read errors
            }

            var matched = candidates
                .Where(kv => string.IsNullOrEmpty(prefix) || kv.Key.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderByDescending(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new CompletionItemDto
                {
                    CompletionText = "$" + kv.Key,
                    ListItemText = kv.Key,
                    ToolTip = kv.Value,
                    ResultType = "Variable"
                })
                .ToList();

            if (matched.Count == 0)
            {
                return false;
            }

            response = new CompleteResponse
            {
                ReplacementIndex = dollarIdx,
                ReplacementLength = offset - dollarIdx,
                Items = matched
            };
            return true;
        }

        private async Task<HoverResponse> GetHoverAsync(HoverRequest request)
        {
            var script = request.Script ?? string.Empty;
            if (string.IsNullOrWhiteSpace(script))
            {
                return new HoverResponse();
            }

            var ast = Parser.ParseInput(script, out _, out _);
            var offset = Math.Max(0, Math.Min(request.CursorOffset, script.Length));

            var matchingAsts = ast.FindAll(
                node => node.Extent.StartOffset <= offset && offset <= node.Extent.EndOffset,
                searchNestedScriptBlocks: true).ToList();

            // Check innermost variable expression
            var varAst = matchingAsts.OfType<VariableExpressionAst>().LastOrDefault();
            if (varAst != null)
            {
                var name = varAst.VariablePath.UserPath;
                if (await _runspaceLock.WaitAsync(30).ConfigureAwait(false))
                {
                    try
                    {
                        var val = _runspace.SessionStateProxy.GetVariable(name);
                        var unwrapped = val is PSObject pso && pso.BaseObject != null ? pso.BaseObject : val;
                        var typeName = unwrapped == null ? "null" : unwrapped.GetType().FullName ?? unwrapped.GetType().Name;
                        var preview = FormatValuePreview(val, maxLength: 300);
                        return new HoverResponse
                        {
                            Markdown = $"**`${name}`** `[{typeName}]`\n\n```text\n{preview}\n```"
                        };
                    }
                    catch
                    {
                        return new HoverResponse { Markdown = $"**`${name}`** (PowerShell variable)" };
                    }
                    finally
                    {
                        _runspaceLock.Release();
                    }
                }

                return new HoverResponse { Markdown = $"**`${name}`** (session busy)" };
            }

            // Check command parameter
            var paramAst = matchingAsts.OfType<CommandParameterAst>().LastOrDefault();
            var cmdAst = matchingAsts.OfType<CommandAst>().LastOrDefault();
            if (paramAst != null && cmdAst != null)
            {
                var cmdName = cmdAst.GetCommandName();
                if (!string.IsNullOrEmpty(cmdName))
                {
                    var detail = await GetOrFetchCommandDetailAsync(cmdName!).ConfigureAwait(false);
                    if (detail != null)
                    {
                        var paramInfo = detail.Parameters.FirstOrDefault(p =>
                            p.Name.StartsWith(paramAst.ParameterName, StringComparison.OrdinalIgnoreCase));
                        if (paramInfo != null)
                        {
                            var reqLabel = paramInfo.IsMandatory ? " (Mandatory)" : string.Empty;
                            return new HoverResponse
                            {
                                Markdown = $"**`-{paramInfo.Name}`** `[{paramInfo.TypeName}]`{reqLabel}\n\nCommand: `{detail.Name}`"
                            };
                        }
                    }
                }
            }

            // Check command name
            if (cmdAst != null && cmdAst.CommandElements.Count > 0)
            {
                var firstElem = cmdAst.CommandElements[0];
                if (firstElem.Extent.StartOffset <= offset && offset <= firstElem.Extent.EndOffset)
                {
                    var cmdName = cmdAst.GetCommandName();
                    if (!string.IsNullOrEmpty(cmdName))
                    {
                        var detail = await GetOrFetchCommandDetailAsync(cmdName!).ConfigureAwait(false);
                        if (detail != null)
                        {
                            var sb = new StringBuilder();
                            sb.Append($"**`{detail.Name}`**");
                            if (!string.IsNullOrEmpty(detail.ModuleName))
                            {
                                sb.Append($" (`{detail.ModuleName}`)");
                            }
                            if (!string.IsNullOrEmpty(detail.Synopsis))
                            {
                                sb.Append($"\n\n{detail.Synopsis}");
                            }
                            if (!string.IsNullOrEmpty(detail.Syntax))
                            {
                                sb.Append($"\n\n```powershell\n{detail.Syntax.Trim()}\n```");
                            }
                            return new HoverResponse { Markdown = sb.ToString() };
                        }
                    }
                }
            }

            return new HoverResponse();
        }

        private async Task<SignatureHelpResponse> GetSignatureHelpAsync(SignatureHelpRequest request)
        {
            var script = request.Script ?? string.Empty;
            if (string.IsNullOrWhiteSpace(script))
            {
                return new SignatureHelpResponse();
            }

            var ast = Parser.ParseInput(script, out _, out _);
            var offset = Math.Max(0, Math.Min(request.CursorOffset, script.Length));

            var cmdAst = ast.FindAll(
                node => node is CommandAst && node.Extent.StartOffset <= offset && offset <= node.Extent.EndOffset + 1,
                searchNestedScriptBlocks: true)
                .OfType<CommandAst>()
                .LastOrDefault();

            if (cmdAst == null)
            {
                return new SignatureHelpResponse();
            }

            var cmdName = cmdAst.GetCommandName();
            if (string.IsNullOrEmpty(cmdName))
            {
                return new SignatureHelpResponse();
            }

            var detail = await GetOrFetchCommandDetailAsync(cmdName!).ConfigureAwait(false);
            if (detail == null || detail.Signatures.Count == 0)
            {
                return new SignatureHelpResponse();
            }

            // Detect last parameter before cursor to highlight active parameter
            int activeParam = 0;
            var lastParam = cmdAst.CommandElements
                .OfType<CommandParameterAst>()
                .LastOrDefault(p => p.Extent.StartOffset <= offset);
            if (lastParam != null && detail.Signatures[0].Parameters.Count > 0)
            {
                var idx = detail.Signatures[0].Parameters.FindIndex(p =>
                    p.Label.TrimStart('-').StartsWith(lastParam.ParameterName, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    activeParam = idx;
                }
            }

            return new SignatureHelpResponse
            {
                Signatures = detail.Signatures,
                ActiveSignature = 0,
                ActiveParameter = activeParam
            };
        }

        private async Task<FormatResponse> FormatScriptAsync(FormatRequest request)
        {
            var script = request.Script ?? string.Empty;
            if (_hasScriptAnalyzer && !string.IsNullOrWhiteSpace(script))
            {
                if (await _runspaceLock.WaitAsync(100).ConfigureAwait(false))
                {
                    try
                    {
                        using var ps = CreateAttachedPowerShell();
                        ps.AddCommand("Invoke-Formatter")
                          .AddParameter("ScriptDefinition", script);
                        var result = ps.Invoke();
                        if (result.Count > 0 && result[0]?.BaseObject is string formatted && !string.IsNullOrEmpty(formatted))
                        {
                            return new FormatResponse
                            {
                                FormattedScript = formatted,
                                UsedScriptAnalyzer = true
                            };
                        }
                    }
                    catch
                    {
                        // Fall through to built-in formatter
                    }
                    finally
                    {
                        _runspaceLock.Release();
                    }
                }
            }

            return new FormatResponse
            {
                FormattedScript = PowerShellFormatter.FormatFallback(script),
                UsedScriptAnalyzer = false
            };
        }

        private async Task<GetVariablesResponse> GetVariablesAsync(GetVariablesRequest request)
        {
            var list = new List<VariableDto>();
            if (!await _runspaceLock.WaitAsync(100).ConfigureAwait(false))
            {
                return new GetVariablesResponse { Variables = list };
            }

            try
            {
                using var ps = CreateAttachedPowerShell();
                ps.AddCommand("Get-Variable");
                var results = ps.Invoke();
                foreach (var item in results)
                {
                    if (item?.BaseObject is PSVariable v)
                    {
                        var isAuto = AutomaticVariableNames.Contains(v.Name) ||
                                     (v.Options & ScopedItemOptions.ReadOnly) != 0 && AutomaticVariableNames.Contains(v.Name);
                        if (!request.IncludeAutomatic && isAuto)
                        {
                            continue;
                        }

                        var typeName = v.Value == null ? "null" : v.Value.GetType().Name;
                        list.Add(new VariableDto
                        {
                            Name = v.Name,
                            TypeName = typeName,
                            ValuePreview = FormatValuePreview(v.Value, maxLength: 140),
                            Description = v.Description ?? string.Empty,
                            IsAutomatic = isAuto
                        });
                    }
                }
            }
            catch
            {
                // Ignore read error
            }
            finally
            {
                _runspaceLock.Release();
            }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return new GetVariablesResponse { Variables = list };
        }

        private async Task<GetCommandsResponse> GetCommandsAsync(GetCommandsRequest request)
        {
            if (_cachedCommands == null || request.ForceRefresh)
            {
                if (!await _runspaceLock.WaitAsync(200).ConfigureAwait(false))
                {
                    return new GetCommandsResponse();
                }

                try
                {
                    using var ps = CreateAttachedPowerShell();
                    ps.AddCommand("Get-Command")
                      .AddParameter("ListImported")
                      .AddParameter("CommandType", new[] { CommandTypes.Cmdlet, CommandTypes.Function, CommandTypes.Alias, CommandTypes.Filter });
                    var results = ps.Invoke();
                    var commands = new List<CommandDto>();
                    var modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var r in results)
                    {
                        if (r?.BaseObject is CommandInfo info)
                        {
                            var mod = info.ModuleName ?? string.Empty;
                            if (!string.IsNullOrEmpty(mod))
                            {
                                modules.Add(mod);
                            }

                            commands.Add(new CommandDto
                            {
                                Name = info.Name,
                                CommandType = info.CommandType.ToString(),
                                ModuleName = mod,
                                Definition = string.Empty
                            });
                        }
                    }

                    commands.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                    var modList = modules.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList();
                    _cachedCommands = commands;
                    _cachedModules = modList;
                }
                catch
                {
                    return new GetCommandsResponse();
                }
                finally
                {
                    _runspaceLock.Release();
                }
            }

            IEnumerable<CommandDto> filtered = _cachedCommands ?? new List<CommandDto>();
            if (!string.IsNullOrWhiteSpace(request.ModuleName) && !string.Equals(request.ModuleName, "(All)", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(c => string.Equals(c.ModuleName, request.ModuleName, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(request.Filter))
            {
                var f = request.Filter!.Trim();
                filtered = filtered.Where(c => c.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            return new GetCommandsResponse
            {
                Commands = filtered.Take(1000).ToList(),
                Modules = _cachedModules ?? new List<string>()
            };
        }

        private async Task<GetCommandDetailResponse> GetCommandDetailAsync(GetCommandDetailRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                return new GetCommandDetailResponse();
            }

            var detail = await GetOrFetchCommandDetailAsync(request.Name).ConfigureAwait(false);
            if (detail == null)
            {
                return new GetCommandDetailResponse { Name = request.Name };
            }

            return new GetCommandDetailResponse
            {
                Name = detail.Name,
                ModuleName = detail.ModuleName,
                Synopsis = detail.Synopsis,
                Syntax = detail.Syntax,
                Parameters = detail.Parameters
            };
        }

        private async Task<CommandDetailCacheEntry?> GetOrFetchCommandDetailAsync(string name)
        {
            if (_commandDetailCache.TryGetValue(name, out var cached))
            {
                return cached;
            }

            if (!await _runspaceLock.WaitAsync(80).ConfigureAwait(false))
            {
                return null;
            }

            try
            {
                using var ps = CreateAttachedPowerShell();
                ps.AddCommand("Get-Command").AddParameter("Name", name);
                var cmds = ps.Invoke();
                var cmdInfo = cmds.FirstOrDefault()?.BaseObject as CommandInfo;
                if (cmdInfo == null)
                {
                    return null;
                }

                // Resolve alias target for richer metadata
                if (cmdInfo is AliasInfo aliasInfo && aliasInfo.ResolvedCommand != null)
                {
                    cmdInfo = aliasInfo.ResolvedCommand;
                }

                string synopsis = string.Empty;
                try
                {
                    ps.Commands.Clear();
                    ps.AddCommand("Get-Help").AddParameter("Name", cmdInfo.Name);
                    var helpRes = ps.Invoke();
                    var helpObj = helpRes.FirstOrDefault();
                    if (helpObj != null)
                    {
                        synopsis = helpObj.Properties["Synopsis"]?.Value?.ToString()?.Trim() ?? string.Empty;
                    }
                }
                catch
                {
                    // Help may be unavailable
                }

                var parameters = new List<CommandParameterDto>();
                var signatures = new List<SignatureDto>();
                var syntaxSb = new StringBuilder();

                if (cmdInfo.ParameterSets != null)
                {
                    foreach (var pset in cmdInfo.ParameterSets)
                    {
                        var sigParams = new List<SignatureParameterDto>();
                        var sigLabelSb = new StringBuilder(cmdInfo.Name);

                        foreach (var p in pset.Parameters)
                        {
                            var typeName = p.ParameterType?.Name ?? "Object";
                            var paramLabel = p.IsMandatory ? $"-{p.Name} <{typeName}>" : $"[-{p.Name} <{typeName}>]";
                            sigLabelSb.Append(' ').Append(paramLabel);
                            sigParams.Add(new SignatureParameterDto
                            {
                                Label = $"-{p.Name}",
                                Documentation = $"Type: {p.ParameterType?.FullName ?? typeName}"
                            });

                            if (!parameters.Any(existing => string.Equals(existing.Name, p.Name, StringComparison.OrdinalIgnoreCase)))
                            {
                                parameters.Add(new CommandParameterDto
                                {
                                    Name = p.Name,
                                    TypeName = typeName,
                                    IsMandatory = p.IsMandatory,
                                    ParameterSetName = pset.Name ?? "__AllParameterSets"
                                });
                            }
                        }

                        var sigLabel = sigLabelSb.ToString();
                        syntaxSb.AppendLine(sigLabel);
                        signatures.Add(new SignatureDto
                        {
                            Label = sigLabel,
                            Documentation = synopsis,
                            Parameters = sigParams
                        });
                    }
                }

                var entry = new CommandDetailCacheEntry
                {
                    Name = cmdInfo.Name,
                    ModuleName = cmdInfo.ModuleName ?? string.Empty,
                    Synopsis = synopsis,
                    Syntax = syntaxSb.ToString().Trim(),
                    Parameters = parameters,
                    Signatures = signatures
                };

                _commandDetailCache[name] = entry;
                _commandDetailCache[cmdInfo.Name] = entry;
                return entry;
            }
            catch
            {
                return null;
            }
            finally
            {
                _runspaceLock.Release();
            }
        }

        private static string FormatValuePreview(object? value, int maxLength)
        {
            if (value == null)
            {
                return "$null";
            }

            if (value is PSObject pso)
            {
                value = pso.BaseObject;
                if (value == null)
                {
                    return "$null";
                }
            }

            if (value is string s)
            {
                var single = s.Replace("\r", "\\r").Replace("\n", "\\n");
                return single.Length > maxLength ? $"\"{single.Substring(0, maxLength)}...\"" : $"\"{single}\"";
            }

            if (value is IDictionary dict)
            {
                return $"@{dict.Count} entries";
            }

            if (value is ICollection col)
            {
                return $"[{col.Count} items]";
            }

            try
            {
                var str = value.ToString() ?? value.GetType().Name;
                str = str.Replace("\r", " ").Replace("\n", " ");
                return str.Length > maxLength ? str.Substring(0, maxLength) + "..." : str;
            }
            catch
            {
                return $"<{value.GetType().Name}>";
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _shutdownCts.Cancel();
            _ui.CancelAllPrompts();
            try { _activePowerShell?.Dispose(); } catch { }
            try { _runspace.Dispose(); } catch { }
            _runspaceLock.Dispose();
            _shutdownCts.Dispose();
        }
    }
}
