using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Security;
using System.Threading;
using PsPad.Protocol;

namespace PsPad.WorkerHost
{
    internal sealed class PsPadHostUI : PSHostUserInterface
    {
        private readonly PsPadHostRawUI _rawUI = new PsPadHostRawUI();
        private readonly Action<string, object> _emitEvent;
        private readonly ConcurrentDictionary<string, PromptWaiter> _pendingPrompts = new ConcurrentDictionary<string, PromptWaiter>();

        private sealed class PromptWaiter : IDisposable
        {
            public ManualResetEventSlim Signal { get; } = new ManualResetEventSlim(false);
            public PromptResponseMessage? Response { get; set; }
            public bool Cancelled { get; set; }

            public void Dispose() => Signal.Dispose();
        }

        public PsPadHostUI(Action<string, object> emitEvent)
        {
            _emitEvent = emitEvent ?? throw new ArgumentNullException(nameof(emitEvent));
        }

        public override PSHostRawUserInterface RawUI => _rawUI;

        public void UpdateSize(int width, int height) => _rawUI.UpdateSize(width, height);

        public void CompletePrompt(PromptResponseMessage response)
        {
            if (response == null || string.IsNullOrEmpty(response.PromptId))
            {
                return;
            }

            if (_pendingPrompts.TryRemove(response.PromptId, out var waiter))
            {
                waiter.Response = response;
                waiter.Cancelled = response.Cancelled;
                waiter.Signal.Set();
            }
        }

        public void CancelAllPrompts()
        {
            foreach (var key in _pendingPrompts.Keys)
            {
                if (_pendingPrompts.TryRemove(key, out var waiter))
                {
                    waiter.Cancelled = true;
                    waiter.Signal.Set();
                }
            }
        }

        private PromptResponseMessage? WaitForPrompt(PromptRequestEvent request)
        {
            var waiter = new PromptWaiter();
            _pendingPrompts[request.PromptId] = waiter;
            try
            {
                _emitEvent(RpcMethods.PromptRequest, request);
                waiter.Signal.Wait();
                return waiter.Cancelled ? null : waiter.Response;
            }
            finally
            {
                _pendingPrompts.TryRemove(request.PromptId, out _);
                waiter.Dispose();
            }
        }

        public override void Write(string value)
            => EmitOutput("output", value ?? string.Empty, null, null, appendNewLine: false);

        public override void Write(ConsoleColor foregroundColor, ConsoleColor backgroundColor, string value)
            => EmitOutput("host", value ?? string.Empty, foregroundColor.ToString(), backgroundColor.ToString(), appendNewLine: false);

        public override void WriteLine()
            => EmitOutput("output", string.Empty, null, null, appendNewLine: true);

        public override void WriteLine(string value)
            => EmitOutput("output", value ?? string.Empty, null, null, appendNewLine: true);

        public override void WriteLine(ConsoleColor foregroundColor, ConsoleColor backgroundColor, string value)
            => EmitOutput("host", value ?? string.Empty, foregroundColor.ToString(), backgroundColor.ToString(), appendNewLine: true);

        public override void WriteErrorLine(string value)
            => EmitOutput("error", value ?? string.Empty, null, null, appendNewLine: true);

        public override void WriteWarningLine(string value)
            => EmitOutput("warning", "WARNING: " + (value ?? string.Empty), null, null, appendNewLine: true);

        public override void WriteVerboseLine(string value)
            => EmitOutput("verbose", "VERBOSE: " + (value ?? string.Empty), null, null, appendNewLine: true);

        public override void WriteDebugLine(string value)
            => EmitOutput("debug", "DEBUG: " + (value ?? string.Empty), null, null, appendNewLine: true);

        public override void WriteInformation(InformationRecord record)
        {
            if (record == null)
            {
                return;
            }

            // PowerShell's Write-Host already routes through Write/WriteLine(fg, bg, value);
            // ignore PSHOST / HostInformationMessage here so host output is not duplicated.
            if (record.MessageData is HostInformationMessage ||
                (record.Tags != null && record.Tags.Contains("PSHOST")))
            {
                return;
            }

            var text = record.MessageData?.ToString() ?? record.ToString() ?? string.Empty;
            EmitOutput("information", text, null, null, appendNewLine: true);
        }

        public override void WriteProgress(long sourceId, ProgressRecord record)
        {
            if (record == null)
            {
                return;
            }

            _emitEvent(RpcMethods.Progress, new ProgressEvent
            {
                ActivityId = record.ActivityId,
                ParentActivityId = record.ParentActivityId,
                Activity = record.Activity ?? string.Empty,
                StatusDescription = record.StatusDescription ?? string.Empty,
                CurrentOperation = record.CurrentOperation ?? string.Empty,
                PercentComplete = record.PercentComplete,
                Completed = record.RecordType == ProgressRecordType.Completed
            });
        }

        public override string ReadLine()
        {
            var resp = WaitForPrompt(new PromptRequestEvent
            {
                PromptId = Guid.NewGuid().ToString("N"),
                Kind = "readLine",
                Caption = "Input Required",
                Message = "Enter value:"
            });

            if (resp == null)
            {
                throw new PipelineStoppedException();
            }

            return resp.Value ?? string.Empty;
        }

        public override SecureString ReadLineAsSecureString()
        {
            var resp = WaitForPrompt(new PromptRequestEvent
            {
                PromptId = Guid.NewGuid().ToString("N"),
                Kind = "readLineSecure",
                Caption = "Secure Input Required",
                Message = "Enter secure value:"
            });

            if (resp == null)
            {
                throw new PipelineStoppedException();
            }

            return ToSecureString(resp.Value ?? string.Empty);
        }

        public override Dictionary<string, PSObject> Prompt(string caption, string message, Collection<FieldDescription> descriptions)
        {
            var fields = new List<PromptFieldDto>();
            if (descriptions != null)
            {
                foreach (var desc in descriptions)
                {
                    var isSecure = desc.ParameterTypeFullName != null &&
                                   desc.ParameterTypeFullName.IndexOf("SecureString", StringComparison.OrdinalIgnoreCase) >= 0;
                    fields.Add(new PromptFieldDto
                    {
                        Name = desc.Name ?? string.Empty,
                        Label = string.IsNullOrEmpty(desc.Label) ? (desc.Name ?? string.Empty) : desc.Label,
                        HelpMessage = desc.HelpMessage ?? string.Empty,
                        DefaultValue = desc.DefaultValue?.BaseObject?.ToString(),
                        IsSecure = isSecure
                    });
                }
            }

            // If single-field Read-Host prompt (Read-Host 'Prompt'), PowerShell calls Prompt with 1 field or empty caption
            var resp = WaitForPrompt(new PromptRequestEvent
            {
                PromptId = Guid.NewGuid().ToString("N"),
                Kind = "prompt",
                Caption = string.IsNullOrEmpty(caption) ? "Input" : caption,
                Message = message ?? string.Empty,
                Fields = fields
            });

            if (resp == null)
            {
                throw new PipelineStoppedException();
            }

            var result = new Dictionary<string, PSObject>(StringComparer.OrdinalIgnoreCase);
            if (descriptions != null)
            {
                foreach (var desc in descriptions)
                {
                    string val = string.Empty;
                    if (resp.Values != null)
                    {
                        var found = resp.Values.Find(v => string.Equals(v.Name, desc.Name, StringComparison.OrdinalIgnoreCase));
                        if (found != null)
                        {
                            val = found.Value ?? string.Empty;
                        }
                    }
                    else if (resp.Value != null)
                    {
                        val = resp.Value;
                    }

                    var isSecure = desc.ParameterTypeFullName != null &&
                                   desc.ParameterTypeFullName.IndexOf("SecureString", StringComparison.OrdinalIgnoreCase) >= 0;
                    result[desc.Name] = isSecure ? PSObject.AsPSObject(ToSecureString(val)) : PSObject.AsPSObject(val);
                }
            }

            return result;
        }

        public override PSCredential PromptForCredential(string caption, string message, string userName, string targetName)
            => PromptForCredential(caption, message, userName, targetName, PSCredentialTypes.Default, PSCredentialUIOptions.Default);

        public override PSCredential PromptForCredential(
            string caption,
            string message,
            string userName,
            string targetName,
            PSCredentialTypes allowedCredentialTypes,
            PSCredentialUIOptions options)
        {
            var resp = WaitForPrompt(new PromptRequestEvent
            {
                PromptId = Guid.NewGuid().ToString("N"),
                Kind = "credential",
                Caption = string.IsNullOrEmpty(caption) ? "Windows PowerShell Credential Request" : caption,
                Message = string.IsNullOrEmpty(message) ? "Enter your credentials." : message,
                UserName = userName ?? string.Empty,
                TargetName = targetName ?? string.Empty
            });

            if (resp == null)
            {
                throw new PipelineStoppedException();
            }

            return new PSCredential(resp.Username ?? string.Empty, ToSecureString(resp.Password ?? string.Empty));
        }

        public override int PromptForChoice(string caption, string message, Collection<ChoiceDescription> choices, int defaultChoice)
        {
            var choiceDtos = new List<PromptChoiceDto>();
            if (choices != null)
            {
                foreach (var choice in choices)
                {
                    choiceDtos.Add(new PromptChoiceDto
                    {
                        Label = choice.Label ?? string.Empty,
                        HelpMessage = choice.HelpMessage ?? string.Empty
                    });
                }
            }

            var resp = WaitForPrompt(new PromptRequestEvent
            {
                PromptId = Guid.NewGuid().ToString("N"),
                Kind = "choice",
                Caption = string.IsNullOrEmpty(caption) ? "Confirm" : caption,
                Message = message ?? string.Empty,
                Choices = choiceDtos,
                DefaultChoice = defaultChoice
            });

            if (resp == null)
            {
                throw new PipelineStoppedException();
            }

            if (resp.ChoiceIndex < 0 || (choices != null && resp.ChoiceIndex >= choices.Count))
            {
                return defaultChoice >= 0 ? defaultChoice : 0;
            }

            return resp.ChoiceIndex;
        }

        private void EmitOutput(string stream, string text, string? fg, string? bg, bool appendNewLine)
        {
            _emitEvent(RpcMethods.Output, new OutputEvent
            {
                Stream = stream,
                Text = text,
                ForegroundColor = fg,
                BackgroundColor = bg,
                AppendNewLine = appendNewLine
            });
        }

        private static SecureString ToSecureString(string value)
        {
            var secure = new SecureString();
            if (!string.IsNullOrEmpty(value))
            {
                foreach (var ch in value)
                {
                    secure.AppendChar(ch);
                }
            }
            secure.MakeReadOnly();
            return secure;
        }
    }
}
