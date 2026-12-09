using System.Collections.Generic;
using System.Runtime.Serialization;

namespace PsPad.Protocol
{
    public static class RpcMethods
    {
        public const string Execute = "execute";
        public const string Stop = "stop";
        public const string SetSize = "setSize";
        public const string Complete = "complete";
        public const string Diagnostics = "diagnostics";
        public const string Hover = "hover";
        public const string SignatureHelp = "signatureHelp";
        public const string Format = "format";
        public const string GetVariables = "getVariables";
        public const string GetCommands = "getCommands";
        public const string GetCommandDetail = "getCommandDetail";
        public const string PromptResponse = "promptResponse";
        public const string Shutdown = "shutdown";

        public const string Ready = "ready";
        public const string Output = "output";
        public const string Progress = "progress";
        public const string ExecutionState = "executionState";
        public const string PromptRequest = "promptRequest";
    }

    // --- Requests & Responses ---

    [DataContract]
    public sealed class ExecuteRequest
    {
        [DataMember(Name = "script")]
        public string Script { get; set; } = string.Empty;

        [DataMember(Name = "workingDirectory", EmitDefaultValue = false)]
        public string? WorkingDirectory { get; set; }

        [DataMember(Name = "consoleWidth")]
        public int ConsoleWidth { get; set; } = 120;

        [DataMember(Name = "isConsoleCommand")]
        public bool IsConsoleCommand { get; set; }
    }

    [DataContract]
    public sealed class ExecuteAckResponse
    {
        [DataMember(Name = "accepted")]
        public bool Accepted { get; set; }
    }

    [DataContract]
    public sealed class StopRequest { }

    [DataContract]
    public sealed class AckResponse
    {
        [DataMember(Name = "ok")]
        public bool Ok { get; set; } = true;
    }

    [DataContract]
    public sealed class SetSizeRequest
    {
        [DataMember(Name = "width")]
        public int Width { get; set; } = 120;

        [DataMember(Name = "height")]
        public int Height { get; set; } = 40;
    }

    [DataContract]
    public sealed class CompleteRequest
    {
        [DataMember(Name = "script")]
        public string Script { get; set; } = string.Empty;

        [DataMember(Name = "cursorOffset")]
        public int CursorOffset { get; set; }
    }

    [DataContract]
    public sealed class CompletionItemDto
    {
        [DataMember(Name = "completionText")]
        public string CompletionText { get; set; } = string.Empty;

        [DataMember(Name = "listItemText")]
        public string ListItemText { get; set; } = string.Empty;

        [DataMember(Name = "toolTip")]
        public string ToolTip { get; set; } = string.Empty;

        [DataMember(Name = "resultType")]
        public string ResultType { get; set; } = string.Empty;
    }

    [DataContract]
    public sealed class CompleteResponse
    {
        [DataMember(Name = "replacementIndex")]
        public int ReplacementIndex { get; set; }

        [DataMember(Name = "replacementLength")]
        public int ReplacementLength { get; set; }

        [DataMember(Name = "items")]
        public List<CompletionItemDto> Items { get; set; } = new List<CompletionItemDto>();
    }

    [DataContract]
    public sealed class DiagnosticsRequest
    {
        [DataMember(Name = "script")]
        public string Script { get; set; } = string.Empty;

        [DataMember(Name = "runScriptAnalyzer")]
        public bool RunScriptAnalyzer { get; set; } = true;
    }

    [DataContract]
    public sealed class DiagnosticDto
    {
        [DataMember(Name = "startLine")]
        public int StartLine { get; set; }

        [DataMember(Name = "startColumn")]
        public int StartColumn { get; set; }

        [DataMember(Name = "endLine")]
        public int EndLine { get; set; }

        [DataMember(Name = "endColumn")]
        public int EndColumn { get; set; }

        [DataMember(Name = "message")]
        public string Message { get; set; } = string.Empty;

        [DataMember(Name = "severity")]
        public string Severity { get; set; } = "Error"; // Error, Warning, Information

        [DataMember(Name = "ruleName", EmitDefaultValue = false)]
        public string? RuleName { get; set; }
    }

    [DataContract]
    public sealed class DiagnosticsResponse
    {
        [DataMember(Name = "items")]
        public List<DiagnosticDto> Items { get; set; } = new List<DiagnosticDto>();

        [DataMember(Name = "hasScriptAnalyzer")]
        public bool HasScriptAnalyzer { get; set; }
    }

    [DataContract]
    public sealed class HoverRequest
    {
        [DataMember(Name = "script")]
        public string Script { get; set; } = string.Empty;

        [DataMember(Name = "line")]
        public int Line { get; set; }

        [DataMember(Name = "column")]
        public int Column { get; set; }

        [DataMember(Name = "cursorOffset")]
        public int CursorOffset { get; set; }
    }

    [DataContract]
    public sealed class HoverResponse
    {
        [DataMember(Name = "markdown", EmitDefaultValue = false)]
        public string? Markdown { get; set; }
    }

    [DataContract]
    public sealed class SignatureHelpRequest
    {
        [DataMember(Name = "script")]
        public string Script { get; set; } = string.Empty;

        [DataMember(Name = "cursorOffset")]
        public int CursorOffset { get; set; }
    }

    [DataContract]
    public sealed class SignatureParameterDto
    {
        [DataMember(Name = "label")]
        public string Label { get; set; } = string.Empty;

        [DataMember(Name = "documentation", EmitDefaultValue = false)]
        public string? Documentation { get; set; }
    }

    [DataContract]
    public sealed class SignatureDto
    {
        [DataMember(Name = "label")]
        public string Label { get; set; } = string.Empty;

        [DataMember(Name = "documentation", EmitDefaultValue = false)]
        public string? Documentation { get; set; }

        [DataMember(Name = "parameters")]
        public List<SignatureParameterDto> Parameters { get; set; } = new List<SignatureParameterDto>();
    }

    [DataContract]
    public sealed class SignatureHelpResponse
    {
        [DataMember(Name = "signatures")]
        public List<SignatureDto> Signatures { get; set; } = new List<SignatureDto>();

        [DataMember(Name = "activeSignature")]
        public int ActiveSignature { get; set; }

        [DataMember(Name = "activeParameter")]
        public int ActiveParameter { get; set; }
    }

    [DataContract]
    public sealed class FormatRequest
    {
        [DataMember(Name = "script")]
        public string Script { get; set; } = string.Empty;
    }

    [DataContract]
    public sealed class FormatResponse
    {
        [DataMember(Name = "formattedScript")]
        public string FormattedScript { get; set; } = string.Empty;

        [DataMember(Name = "usedScriptAnalyzer")]
        public bool UsedScriptAnalyzer { get; set; }
    }

    [DataContract]
    public sealed class GetVariablesRequest
    {
        [DataMember(Name = "includeAutomatic")]
        public bool IncludeAutomatic { get; set; }
    }

    [DataContract]
    public sealed class VariableDto
    {
        [DataMember(Name = "name")]
        public string Name { get; set; } = string.Empty;

        [DataMember(Name = "typeName")]
        public string TypeName { get; set; } = string.Empty;

        [DataMember(Name = "valuePreview")]
        public string ValuePreview { get; set; } = string.Empty;

        [DataMember(Name = "description")]
        public string Description { get; set; } = string.Empty;

        [DataMember(Name = "isAutomatic")]
        public bool IsAutomatic { get; set; }
    }

    [DataContract]
    public sealed class GetVariablesResponse
    {
        [DataMember(Name = "variables")]
        public List<VariableDto> Variables { get; set; } = new List<VariableDto>();
    }

    [DataContract]
    public sealed class GetCommandsRequest
    {
        [DataMember(Name = "filter", EmitDefaultValue = false)]
        public string? Filter { get; set; }

        [DataMember(Name = "moduleName", EmitDefaultValue = false)]
        public string? ModuleName { get; set; }

        [DataMember(Name = "forceRefresh")]
        public bool ForceRefresh { get; set; }
    }

    [DataContract]
    public sealed class CommandDto
    {
        [DataMember(Name = "name")]
        public string Name { get; set; } = string.Empty;

        [DataMember(Name = "commandType")]
        public string CommandType { get; set; } = string.Empty;

        [DataMember(Name = "moduleName")]
        public string ModuleName { get; set; } = string.Empty;

        [DataMember(Name = "definition")]
        public string Definition { get; set; } = string.Empty;
    }

    [DataContract]
    public sealed class GetCommandsResponse
    {
        [DataMember(Name = "commands")]
        public List<CommandDto> Commands { get; set; } = new List<CommandDto>();

        [DataMember(Name = "modules")]
        public List<string> Modules { get; set; } = new List<string>();
    }

    [DataContract]
    public sealed class GetCommandDetailRequest
    {
        [DataMember(Name = "name")]
        public string Name { get; set; } = string.Empty;
    }

    [DataContract]
    public sealed class CommandParameterDto
    {
        [DataMember(Name = "name")]
        public string Name { get; set; } = string.Empty;

        [DataMember(Name = "typeName")]
        public string TypeName { get; set; } = string.Empty;

        [DataMember(Name = "isMandatory")]
        public bool IsMandatory { get; set; }

        [DataMember(Name = "parameterSetName")]
        public string ParameterSetName { get; set; } = string.Empty;
    }

    [DataContract]
    public sealed class GetCommandDetailResponse
    {
        [DataMember(Name = "name")]
        public string Name { get; set; } = string.Empty;

        [DataMember(Name = "moduleName")]
        public string ModuleName { get; set; } = string.Empty;

        [DataMember(Name = "synopsis")]
        public string Synopsis { get; set; } = string.Empty;

        [DataMember(Name = "syntax")]
        public string Syntax { get; set; } = string.Empty;

        [DataMember(Name = "parameters")]
        public List<CommandParameterDto> Parameters { get; set; } = new List<CommandParameterDto>();
    }

    [DataContract]
    public sealed class PromptFieldValue
    {
        [DataMember(Name = "name")]
        public string Name { get; set; } = string.Empty;

        [DataMember(Name = "value")]
        public string Value { get; set; } = string.Empty;
    }

    [DataContract]
    public sealed class PromptResponseMessage
    {
        [DataMember(Name = "promptId")]
        public string PromptId { get; set; } = string.Empty;

        [DataMember(Name = "cancelled")]
        public bool Cancelled { get; set; }

        [DataMember(Name = "value", EmitDefaultValue = false)]
        public string? Value { get; set; }

        [DataMember(Name = "values", EmitDefaultValue = false)]
        public List<PromptFieldValue>? Values { get; set; }

        [DataMember(Name = "username", EmitDefaultValue = false)]
        public string? Username { get; set; }

        [DataMember(Name = "password", EmitDefaultValue = false)]
        public string? Password { get; set; }

        [DataMember(Name = "choiceIndex")]
        public int ChoiceIndex { get; set; } = -1;
    }

    [DataContract]
    public sealed class ShutdownRequest { }

    // --- Events ---

    [DataContract]
    public sealed class ReadyEvent
    {
        [DataMember(Name = "psVersion")]
        public string PSVersion { get; set; } = string.Empty;

        [DataMember(Name = "edition")]
        public string Edition { get; set; } = string.Empty;

        [DataMember(Name = "currentDirectory")]
        public string CurrentDirectory { get; set; } = string.Empty;

        [DataMember(Name = "hasScriptAnalyzer")]
        public bool HasScriptAnalyzer { get; set; }

        [DataMember(Name = "profileLoaded")]
        public bool ProfileLoaded { get; set; }

        [DataMember(Name = "profileError", EmitDefaultValue = false)]
        public string? ProfileError { get; set; }
    }

    [DataContract]
    public sealed class OutputEvent
    {
        [DataMember(Name = "stream")]
        public string Stream { get; set; } = "output"; // output, host, error, warning, verbose, debug, information

        [DataMember(Name = "text")]
        public string Text { get; set; } = string.Empty;

        [DataMember(Name = "foregroundColor", EmitDefaultValue = false)]
        public string? ForegroundColor { get; set; }

        [DataMember(Name = "backgroundColor", EmitDefaultValue = false)]
        public string? BackgroundColor { get; set; }

        [DataMember(Name = "appendNewLine")]
        public bool AppendNewLine { get; set; }
    }

    [DataContract]
    public sealed class ProgressEvent
    {
        [DataMember(Name = "activityId")]
        public int ActivityId { get; set; }

        [DataMember(Name = "parentActivityId")]
        public int ParentActivityId { get; set; }

        [DataMember(Name = "activity")]
        public string Activity { get; set; } = string.Empty;

        [DataMember(Name = "statusDescription")]
        public string StatusDescription { get; set; } = string.Empty;

        [DataMember(Name = "currentOperation")]
        public string CurrentOperation { get; set; } = string.Empty;

        [DataMember(Name = "percentComplete")]
        public int PercentComplete { get; set; }

        [DataMember(Name = "completed")]
        public bool Completed { get; set; }
    }

    [DataContract]
    public sealed class ExecutionStateEvent
    {
        [DataMember(Name = "isRunning")]
        public bool IsRunning { get; set; }

        [DataMember(Name = "currentDirectory")]
        public string CurrentDirectory { get; set; } = string.Empty;

        [DataMember(Name = "exitSuccess")]
        public bool ExitSuccess { get; set; } = true;

        [DataMember(Name = "durationMs")]
        public long DurationMs { get; set; }
    }

    [DataContract]
    public sealed class PromptFieldDto
    {
        [DataMember(Name = "name")]
        public string Name { get; set; } = string.Empty;

        [DataMember(Name = "label")]
        public string Label { get; set; } = string.Empty;

        [DataMember(Name = "helpMessage")]
        public string HelpMessage { get; set; } = string.Empty;

        [DataMember(Name = "defaultValue", EmitDefaultValue = false)]
        public string? DefaultValue { get; set; }

        [DataMember(Name = "isSecure")]
        public bool IsSecure { get; set; }
    }

    [DataContract]
    public sealed class PromptChoiceDto
    {
        [DataMember(Name = "label")]
        public string Label { get; set; } = string.Empty;

        [DataMember(Name = "helpMessage")]
        public string HelpMessage { get; set; } = string.Empty;
    }

    [DataContract]
    public sealed class PromptRequestEvent
    {
        [DataMember(Name = "promptId")]
        public string PromptId { get; set; } = string.Empty;

        [DataMember(Name = "kind")]
        public string Kind { get; set; } = "readLine"; // readLine, readLineSecure, prompt, credential, choice

        [DataMember(Name = "caption")]
        public string Caption { get; set; } = string.Empty;

        [DataMember(Name = "message")]
        public string Message { get; set; } = string.Empty;

        [DataMember(Name = "fields", EmitDefaultValue = false)]
        public List<PromptFieldDto>? Fields { get; set; }

        [DataMember(Name = "choices", EmitDefaultValue = false)]
        public List<PromptChoiceDto>? Choices { get; set; }

        [DataMember(Name = "defaultChoice")]
        public int DefaultChoice { get; set; }

        [DataMember(Name = "targetName", EmitDefaultValue = false)]
        public string? TargetName { get; set; }

        [DataMember(Name = "userName", EmitDefaultValue = false)]
        public string? UserName { get; set; }
    }
}
