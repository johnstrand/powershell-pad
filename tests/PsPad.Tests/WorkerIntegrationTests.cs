using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using PsPad.App.Models;
using PsPad.App.Services;
using PsPad.Protocol;

namespace PsPad.Tests
{
    public class WorkerIntegrationTests
    {
        private static async Task<(PowerShellWorkerClient Client, ReadyEvent Ready)> StartClientAsync(PowerShellRuntimeKind kind)
        {
            var runtimes = PowerShellLocator.DiscoverRuntimes();
            var desc = runtimes.First(r => r.Kind == kind);
            Assert.True(desc.IsAvailable, $"Runtime {kind} not found.");

            var client = new PowerShellWorkerClient(desc.ExecutablePath, loadProfile: false);
            var ready = await client.StartAsync();
            return (client, ready);
        }

        private static async Task<(List<OutputEvent> Outputs, ExecutionStateEvent FinalState)> ExecuteAndWaitAsync(
            PowerShellWorkerClient client,
            string script,
            int timeoutMs = 15000,
            int consoleWidth = 120)
        {
            var outputs = new List<OutputEvent>();
            var tcs = new TaskCompletionSource<ExecutionStateEvent>(TaskCreationOptions.RunContinuationsAsynchronously);

            void OnOutput(OutputEvent oe)
            {
                lock (outputs)
                {
                    outputs.Add(oe);
                }
            }

            void OnState(ExecutionStateEvent ese)
            {
                if (!ese.IsRunning)
                {
                    tcs.TrySetResult(ese);
                }
            }

            client.OutputReceived += OnOutput;
            client.ExecutionStateChanged += OnState;
            try
            {
                var ack = await client.ExecuteAsync(script, consoleWidth: consoleWidth);
                Assert.NotNull(ack);
                Assert.True(ack!.Accepted);

                var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
                Assert.True(completed == tcs.Task, $"Script timed out after {timeoutMs}ms.");
                var state = await tcs.Task;
                // Allow brief window for final async output events queued right before ExecutionState
                await Task.Delay(80);
                return (outputs, state);
            }
            finally
            {
                client.OutputReceived -= OnOutput;
                client.ExecutionStateChanged -= OnState;
            }
        }

        private static string JoinOutputs(IEnumerable<OutputEvent> events, string? streamFilter = null)
        {
            var sb = new StringBuilder();
            foreach (var e in events)
            {
                if (streamFilter != null && e.Stream != streamFilter) continue;
                sb.Append(e.Text);
                if (e.AppendNewLine) sb.AppendLine();
            }
            return sb.ToString();
        }

        [Theory]
        [InlineData(PowerShellRuntimeKind.PowerShell7)]
        [InlineData(PowerShellRuntimeKind.WindowsPowerShell51)]
        public async Task Execute_PersistentSession_PreservesVariablesAcrossRuns(PowerShellRuntimeKind kind)
        {
            var (client, ready) = await StartClientAsync(kind);
            using (client)
            {
                Assert.False(string.IsNullOrEmpty(ready.PSVersion));

                var (_, s1) = await ExecuteAndWaitAsync(client, "$x = 41");
                Assert.True(s1.ExitSuccess);

                var (out2, s2) = await ExecuteAndWaitAsync(client, "$x + 1");
                Assert.True(s2.ExitSuccess);
                Assert.Contains("42", JoinOutputs(out2));
            }
        }

        [Theory]
        [InlineData(PowerShellRuntimeKind.PowerShell7)]
        [InlineData(PowerShellRuntimeKind.WindowsPowerShell51)]
        public async Task Execute_AllStreams_EmitWithoutDuplication(PowerShellRuntimeKind kind)
        {
            var (client, _) = await StartClientAsync(kind);
            using (client)
            {
                var script = @"
                    $WarningPreference = 'Continue'
                    $VerbosePreference = 'Continue'
                    Write-Output 'OUT_LINE'
                    Write-Host 'HOST_LINE' -ForegroundColor Cyan
                    Write-Warning 'WARN_LINE'
                    Write-Verbose 'VERB_LINE'
                    Write-Error 'ERR_LINE'
                ";
                var (outputs, state) = await ExecuteAndWaitAsync(client, script);
                Assert.False(state.ExitSuccess);

                Assert.Contains("OUT_LINE", JoinOutputs(outputs, "output"));

                var hostEvents = outputs.Where(o => o.Stream == "host" && o.Text.Contains("HOST_LINE")).ToList();
                Assert.Single(hostEvents);
                Assert.Equal("Cyan", hostEvents[0].ForegroundColor);

                Assert.Contains("WARN_LINE", JoinOutputs(outputs, "warning"));
                Assert.Contains("VERB_LINE", JoinOutputs(outputs, "verbose"));

                var errorText = JoinOutputs(outputs, "error");
                Assert.Contains("ERR_LINE", errorText);
                // Ensure Write-Error wasn't emitted twice
                Assert.Equal(1, errorText.Split(new[] { "ERR_LINE" }, StringSplitOptions.None).Length - 1);
            }
        }

        [Theory]
        [InlineData(PowerShellRuntimeKind.PowerShell7)]
        [InlineData(PowerShellRuntimeKind.WindowsPowerShell51)]
        public async Task Execute_Stop_CancelsSleepAndSessionRemainsUsable(PowerShellRuntimeKind kind)
        {
            var (client, _) = await StartClientAsync(kind);
            using (client)
            {
                var stoppedTcs = new TaskCompletionSource<ExecutionStateEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
                client.ExecutionStateChanged += s =>
                {
                    if (!s.IsRunning) stoppedTcs.TrySetResult(s);
                };

                var sw = Stopwatch.StartNew();
                await client.ExecuteAsync("Start-Sleep -Seconds 30");
                await Task.Delay(350);
                await client.StopAsync();

                var done = await Task.WhenAny(stoppedTcs.Task, Task.Delay(5000));
                sw.Stop();
                Assert.True(done == stoppedTcs.Task, "Stop did not cancel Start-Sleep within 5 seconds.");
                Assert.True(sw.ElapsedMilliseconds < 5000);

                // Session still usable afterward
                var (outs, state) = await ExecuteAndWaitAsync(client, "10 + 5");
                Assert.True(state.ExitSuccess);
                Assert.Contains("15", JoinOutputs(outs));
            }
        }

        [Theory]
        [InlineData(PowerShellRuntimeKind.PowerShell7)]
        [InlineData(PowerShellRuntimeKind.WindowsPowerShell51)]
        public async Task IntelliSense_CompletionHoverSignatureDiagnosticsFormatAndExplorers(PowerShellRuntimeKind kind)
        {
            var (client, _) = await StartClientAsync(kind);
            using (client)
            {
                await ExecuteAndWaitAsync(client, "$myObj = [PSCustomObject]@{ AlphaProp = 123; BetaProp = 'abc' }");

                // 1. Live object property completion
                var compProp = await client.CompleteAsync("$myObj.Alp", "$myObj.Alp".Length);
                Assert.NotNull(compProp);
                Assert.Contains(compProp!.Items, i => i.CompletionText == "AlphaProp");

                // 2. Cmdlet completion
                var compCmd = await client.CompleteAsync("Get-Chil", "Get-Chil".Length);
                Assert.NotNull(compCmd);
                Assert.Contains(compCmd!.Items, i => i.CompletionText == "Get-ChildItem");

                // 3. Syntax diagnostics
                var diag = await client.GetDiagnosticsAsync("if ($true {", runScriptAnalyzer: false);
                Assert.NotNull(diag);
                Assert.NotEmpty(diag!.Items);
                Assert.Contains(diag.Items, d => d.Severity == "Error");

                // 4. Hover on live variable
                var hoverVar = await client.GetHoverAsync("$myObj", 1, 3, 2);
                Assert.NotNull(hoverVar);
                Assert.Contains("PSCustomObject", hoverVar!.Markdown);

                // 5. Hover on cmdlet
                var hoverCmd = await client.GetHoverAsync("Get-ChildItem", 1, 3, 2);
                Assert.NotNull(hoverCmd);
                Assert.Contains("Get-ChildItem", hoverCmd!.Markdown);

                // 6. Signature help
                var sig = await client.GetSignatureHelpAsync("Get-ChildItem -", "Get-ChildItem -".Length);
                Assert.NotNull(sig);
                Assert.NotEmpty(sig!.Signatures);

                // 7. Variable & Command Explorer
                var vars = await client.GetVariablesAsync(includeAutomatic: false);
                Assert.NotNull(vars);
                Assert.Contains(vars!.Variables, v => v.Name == "myObj");

                var cmds = await client.GetCommandsAsync(filter: "Get-ChildItem");
                Assert.NotNull(cmds);
                Assert.Contains(cmds!.Commands, c => c.Name == "Get-ChildItem");

                // 8. Format
                var fmt = await client.FormatAsync("if ($true) {\nWrite-Output 'hi'\n}");
                Assert.NotNull(fmt);
                Assert.Contains("    Write-Output 'hi'", fmt!.FormattedScript);
            }
        }

        [Theory]
        [InlineData(PowerShellRuntimeKind.PowerShell7)]
        [InlineData(PowerShellRuntimeKind.WindowsPowerShell51)]
        public async Task InteractivePrompt_ReadHost_RoundTrips(PowerShellRuntimeKind kind)
        {
            var (client, _) = await StartClientAsync(kind);
            using (client)
            {
                client.PromptRequested += async req =>
                {
                    var resp = new PromptResponseMessage
                    {
                        PromptId = req.PromptId,
                        Cancelled = false,
                        Value = "PsPadUser",
                        Values = req.Fields?.Select(f => new PromptFieldValue { Name = f.Name, Value = "PsPadUser" }).ToList()
                    };
                    await client.SendPromptResponseAsync(resp);
                };

                var (outs, state) = await ExecuteAndWaitAsync(client, "$name = Read-Host 'Your name'; \"Hello $name\"");
                Assert.True(state.ExitSuccess);
                Assert.Contains("Hello PsPadUser", JoinOutputs(outs));
            }
        }

        [Theory]
        [InlineData(PowerShellRuntimeKind.PowerShell7)]
        [InlineData(PowerShellRuntimeKind.WindowsPowerShell51)]
        public async Task IntelliSense_VariablesAndDashParameters_CompleteCleanly(PowerShellRuntimeKind kind)
        {
            var (client, _) = await StartClientAsync(kind);
            using (client)
            {
                // 1. Dash-prefixed cmdlet parameters
                var cmdParamBare = await client.CompleteAsync("Get-ChildItem -", "Get-ChildItem -".Length);
                Assert.NotNull(cmdParamBare);
                Assert.Equal(14, cmdParamBare!.ReplacementIndex);
                Assert.Equal(1, cmdParamBare.ReplacementLength);
                Assert.Contains(cmdParamBare.Items, i => i.CompletionText == "-Path" && i.ResultType == "ParameterName");

                var cmdParamPrefix = await client.CompleteAsync("Get-ChildItem -Pa", "Get-ChildItem -Pa".Length);
                Assert.NotNull(cmdParamPrefix);
                Assert.Equal(14, cmdParamPrefix!.ReplacementIndex);
                Assert.Equal(3, cmdParamPrefix.ReplacementLength);
                Assert.Contains(cmdParamPrefix.Items, i => i.CompletionText == "-Path" && i.ResultType == "ParameterName");

                // 2. Dash-prefixed parameters on an unexecuted local function
                var fnCallScript = "function check {\n    param([string]$path, [int]$depth = 0)\n}\ncheck -";
                var fnParam = await client.CompleteAsync(fnCallScript, fnCallScript.Length);
                Assert.NotNull(fnParam);
                Assert.Contains(fnParam!.Items, i => i.CompletionText == "-path" && i.ResultType == "ParameterName");
                Assert.Contains(fnParam.Items, i => i.CompletionText == "-depth" && i.ResultType == "ParameterName");

                // 3. Variable completion after bare '$' and '$pa' inside unexecuted function
                var fnBareVar = "function check {\n    param([string]$path, [int]$depth = 0)\n    Write-Host $\n}";
                var bareDollarIdx = fnBareVar.LastIndexOf('$') + 1;
                var varBare = await client.CompleteAsync(fnBareVar, bareDollarIdx);
                Assert.NotNull(varBare);
                Assert.Contains(varBare!.Items, i => i.CompletionText == "$path" && i.ResultType == "Variable");
                Assert.Contains(varBare.Items, i => i.CompletionText == "$depth" && i.ResultType == "Variable");

                var fnStringVar = "function check {\n    param([string]$path, [int]$depth = 0)\n    Write-Host \"Running $pa\"\n}";
                var strOffset = fnStringVar.LastIndexOf("$pa", StringComparison.Ordinal) + 3;
                var varInString = await client.CompleteAsync(fnStringVar, strOffset);
                Assert.NotNull(varInString);
                Assert.Contains(varInString!.Items, i => i.CompletionText == "$path" && i.ResultType == "Variable");

                // 4. Variable completion fallback inside an unclosed double-quoted string
                var unclosedString = "function check {\n    param([string]$path, [int]$depth = 0)\n    Write-Host \"Running $pa";
                var varUnclosed = await client.CompleteAsync(unclosedString, unclosedString.Length);
                Assert.NotNull(varUnclosed);
                Assert.Equal(unclosedString.LastIndexOf("$pa", StringComparison.Ordinal), varUnclosed!.ReplacementIndex);
                Assert.Equal(3, varUnclosed.ReplacementLength);
                Assert.Contains(varUnclosed.Items, i => i.CompletionText == "$path" && i.ResultType == "Variable");
            }
        }

        [Theory]
        [InlineData(PowerShellRuntimeKind.PowerShell7)]
        [InlineData(PowerShellRuntimeKind.WindowsPowerShell51)]
        public async Task Execute_ProgressDebugInformationAndTerminatingError(PowerShellRuntimeKind kind)
        {
            var (client, _) = await StartClientAsync(kind);
            using (client)
            {
                var progressEvents = new List<ProgressEvent>();
                client.ProgressReceived += pe =>
                {
                    lock (progressEvents)
                    {
                        progressEvents.Add(pe);
                    }
                };

                var script = @"
                    $DebugPreference = 'Continue'
                    $InformationPreference = 'Continue'
                    Write-Progress -Activity 'Scanning' -Status 'Working' -PercentComplete 45
                    Write-Debug 'DBG_MSG'
                    Write-Information 'INFO_MSG'
                    throw 'BOOM_TERMINATING'
                ";
                var (outputs, state) = await ExecuteAndWaitAsync(client, script);
                Assert.False(state.ExitSuccess);

                Assert.Contains("DBG_MSG", JoinOutputs(outputs, "debug"));
                Assert.Contains("INFO_MSG", JoinOutputs(outputs, "information"));

                var errEvents = outputs.Where(o => o.Stream == "error").ToList();
                Assert.Single(errEvents);
                Assert.Contains("BOOM_TERMINATING", errEvents[0].Text);

                lock (progressEvents)
                {
                    Assert.Contains(progressEvents, p => p.Activity == "Scanning" && p.PercentComplete == 45 && !p.Completed);
                    Assert.Contains(progressEvents, p => p.Completed);
                }
            }
        }

        [Theory]
        [InlineData(PowerShellRuntimeKind.PowerShell7)]
        [InlineData(PowerShellRuntimeKind.WindowsPowerShell51)]
        public async Task Execute_SetSizeAndConcurrentRejection(PowerShellRuntimeKind kind)
        {
            var (client, _) = await StartClientAsync(kind);
            using (client)
            {
                var ackSize = await client.SetSizeAsync(160, 50);
                Assert.NotNull(ackSize);
                Assert.True(ackSize!.Ok);

                var (outs, state) = await ExecuteAndWaitAsync(client, @"
                    $Host.UI.RawUI.WindowTitle = 'PsPadTestTitle'
                    $Host.UI.RawUI.ForegroundColor = 'Cyan'
                    $Host.UI.RawUI.BackgroundColor = 'DarkBlue'
                    $Host.UI.RawUI.CursorPosition = [System.Management.Automation.Host.Coordinates]::new(2, 3)
                    ""W=$($Host.UI.RawUI.WindowSize.Width);T=$($Host.UI.RawUI.WindowTitle);FG=$($Host.UI.RawUI.ForegroundColor);BG=$($Host.UI.RawUI.BackgroundColor);CX=$($Host.UI.RawUI.CursorPosition.X)""
                ", consoleWidth: 0);
                Assert.True(state.ExitSuccess);
                Assert.Contains("W=160;T=PsPadTestTitle;FG=Cyan;BG=DarkBlue;CX=2", JoinOutputs(outs));

                // Verify min/max clamping
                await client.SetSizeAsync(10, 2);
                var (clampMinOut, _) = await ExecuteAndWaitAsync(client, "$Host.UI.RawUI.WindowSize.Width", consoleWidth: 0);
                Assert.Contains("40", JoinOutputs(clampMinOut));

                await client.SetSizeAsync(999, 999);
                var (clampMaxOut, _) = await ExecuteAndWaitAsync(client, "$Host.UI.RawUI.WindowSize.Width", consoleWidth: 0);
                Assert.Contains("500", JoinOutputs(clampMaxOut));

                // Complex formatting edge cases (empty, nested try/catch, '} else {', strings/comments with braces)
                var emptyFmt = await client.FormatAsync("");
                Assert.Equal(string.Empty, emptyFmt!.FormattedScript);

                var complexRaw = "function Test-Foo {\n   if ($true) {\nWrite-Host \"brace } inside string\" # { comment\n    } else {\n  Write-Output 'else'\n}\n}";
                var complexFmt = await client.FormatAsync(complexRaw);
                Assert.NotNull(complexFmt);
                Assert.Contains("Write-Host", complexFmt!.FormattedScript);

                // Second concurrent execution while running should be rejected cleanly
                var first = await client.ExecuteAsync("Start-Sleep -Seconds 5");
                Assert.True(first!.Accepted);
                await Task.Delay(150);
                var second = await client.ExecuteAsync("1 + 1");
                Assert.NotNull(second);
                Assert.False(second!.Accepted);
                await client.StopAsync();
            }
        }

        [Theory]
        [InlineData(PowerShellRuntimeKind.PowerShell7)]
        [InlineData(PowerShellRuntimeKind.WindowsPowerShell51)]
        public async Task Explorer_CommandDetailAliasHoverParameterAndVariablesFilter(PowerShellRuntimeKind kind)
        {
            var (client, _) = await StartClientAsync(kind);
            using (client)
            {
                var detail = await client.GetCommandDetailAsync("Get-ChildItem");
                Assert.NotNull(detail);
                Assert.Equal("Get-ChildItem", detail!.Name);
                Assert.Contains(detail.Parameters, p => p.Name == "Path");
                Assert.False(string.IsNullOrWhiteSpace(detail.Syntax));

                // Alias resolves to target command
                var aliasDetail = await client.GetCommandDetailAsync("gci");
                Assert.NotNull(aliasDetail);
                Assert.Equal("Get-ChildItem", aliasDetail!.Name);

                // Hover on command parameter
                var paramScript = "Get-ChildItem -Path .";
                var hoverParam = await client.GetHoverAsync(paramScript, 1, 17, 16);
                Assert.NotNull(hoverParam);
                Assert.Contains("Path", hoverParam!.Markdown);
                Assert.Contains("Get-ChildItem", hoverParam.Markdown);

                // Automatic variables toggle
                var withAuto = await client.GetVariablesAsync(includeAutomatic: true);
                var withoutAuto = await client.GetVariablesAsync(includeAutomatic: false);
                Assert.Contains(withAuto!.Variables, v => v.Name == "PSVersionTable");
                Assert.DoesNotContain(withoutAuto!.Variables, v => v.Name == "PSVersionTable");

                // Module filter
                var modCmds = await client.GetCommandsAsync(moduleName: "Microsoft.PowerShell.Management");
                Assert.NotNull(modCmds);
                Assert.NotEmpty(modCmds!.Commands);
                Assert.All(modCmds.Commands, c => Assert.Equal("Microsoft.PowerShell.Management", c.ModuleName));
            }
        }

        [Theory]
        [InlineData(PowerShellRuntimeKind.PowerShell7)]
        [InlineData(PowerShellRuntimeKind.WindowsPowerShell51)]
        public async Task InteractivePrompts_SecureCredentialChoiceAndCancel(PowerShellRuntimeKind kind)
        {
            var (client, _) = await StartClientAsync(kind);
            using (client)
            {
                bool cancelNext = false;
                client.PromptRequested += async req =>
                {
                    if (cancelNext)
                    {
                        await client.SendPromptResponseAsync(new PromptResponseMessage
                        {
                            PromptId = req.PromptId,
                            Cancelled = true
                        });
                        return;
                    }

                    var resp = new PromptResponseMessage
                    {
                        PromptId = req.PromptId,
                        Cancelled = false,
                        Value = "S3cr3t!",
                        Values = req.Fields?.Select(f => new PromptFieldValue { Name = f.Name, Value = "S3cr3t!" }).ToList(),
                        Username = "psuser",
                        Password = "pw",
                        ChoiceIndex = 1
                    };
                    await client.SendPromptResponseAsync(resp);
                };

                // 1. SecureString prompt
                var (secOut, secState) = await ExecuteAndWaitAsync(
                    client,
                    "$s = Read-Host 'Secret' -AsSecureString; [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s))");
                Assert.True(secState.ExitSuccess);
                Assert.Contains("S3cr3t!", JoinOutputs(secOut));

                // 2. Credential prompt
                var (credOut, credState) = await ExecuteAndWaitAsync(
                    client,
                    "$c = $Host.UI.PromptForCredential('Auth', 'Creds', '', ''); \"$($c.UserName):$($c.GetNetworkCredential().Password)\"");
                Assert.True(credState.ExitSuccess);
                Assert.Contains("psuser:pw", JoinOutputs(credOut));

                // 3. Choice prompt
                var (choiceOut, choiceState) = await ExecuteAndWaitAsync(
                    client,
                    "$ch = [System.Management.Automation.Host.ChoiceDescription[]]@('&No', '&Yes'); $Host.UI.PromptForChoice('Confirm', 'Proceed?', $ch, 0)");
                Assert.True(choiceState.ExitSuccess);
                Assert.Contains("1", JoinOutputs(choiceOut));

                // 4. Cancelled prompt stops cleanly and session remains usable
                cancelNext = true;
                var (_, cancelState) = await ExecuteAndWaitAsync(client, "Read-Host 'Cancelled'");
                Assert.False(cancelState.ExitSuccess);

                cancelNext = false;
                var (afterOut, afterState) = await ExecuteAndWaitAsync(client, "21 + 21");
                Assert.True(afterState.ExitSuccess);
                Assert.Contains("42", JoinOutputs(afterOut));
            }
        }
    }
}
