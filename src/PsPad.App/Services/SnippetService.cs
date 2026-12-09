using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PsPad.App.Services
{
    public sealed class CodeSnippet
    {
        public string Id { get; set; } = string.Empty;
        public string Prefix { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Category { get; set; } = "General";
        public string Description { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public bool IsBuiltIn { get; set; }
    }

    public sealed class SnippetService
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        private static readonly IReadOnlyList<CodeSnippet> BuiltInSnippets = new List<CodeSnippet>
        {
            // Functions
            new CodeSnippet
            {
                Id = "builtin-func",
                Prefix = "func",
                Title = "Function (Basic)",
                Category = "Functions",
                Description = "Basic PowerShell function with a param block.",
                IsBuiltIn = true,
                Body =
                    "function ${1:Verb-Noun} {\r\n" +
                    "    param(\r\n" +
                    "        [string]$${2:Name}\r\n" +
                    "    )\r\n" +
                    "\r\n" +
                    "    $0\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-advfunc",
                Prefix = "advfunc",
                Title = "Advanced Function (CmdletBinding)",
                Category = "Functions",
                Description = "Advanced function with [CmdletBinding()], mandatory parameter, and begin/process/end blocks.",
                IsBuiltIn = true,
                Body =
                    "function ${1:Verb-Noun} {\r\n" +
                    "    [CmdletBinding()]\r\n" +
                    "    param(\r\n" +
                    "        [Parameter(Mandatory, ValueFromPipeline)]\r\n" +
                    "        [string]$${2:InputObject}\r\n" +
                    "    )\r\n" +
                    "\r\n" +
                    "    begin {\r\n" +
                    "    }\r\n" +
                    "\r\n" +
                    "    process {\r\n" +
                    "        $0\r\n" +
                    "    }\r\n" +
                    "\r\n" +
                    "    end {\r\n" +
                    "    }\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-cmdlet-shouldprocess",
                Prefix = "cmdlet-shouldprocess",
                Title = "Advanced Function (SupportsShouldProcess)",
                Category = "Functions",
                Description = "Advanced function supporting -WhatIf and -Confirm via $PSCmdlet.ShouldProcess.",
                IsBuiltIn = true,
                Body =
                    "function ${1:Set-ItemState} {\r\n" +
                    "    [CmdletBinding(SupportsShouldProcess, ConfirmImpact = '${2:Medium}')]\r\n" +
                    "    param(\r\n" +
                    "        [Parameter(Mandatory, ValueFromPipeline)]\r\n" +
                    "        [string]$${3:Target}\r\n" +
                    "    )\r\n" +
                    "\r\n" +
                    "    process {\r\n" +
                    "        if ($PSCmdlet.ShouldProcess($${3:Target}, '${4:Update}')) {\r\n" +
                    "            $0\r\n" +
                    "        }\r\n" +
                    "    }\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-filter",
                Prefix = "filter",
                Title = "Pipeline Filter",
                Category = "Functions",
                Description = "Lightweight pipeline filter operating on $_.",
                IsBuiltIn = true,
                Body =
                    "filter ${1:Filter-Items} {\r\n" +
                    "    if ($0) {\r\n" +
                    "        $_\r\n" +
                    "    }\r\n" +
                    "}"
            },

            // Parameters
            new CodeSnippet
            {
                Id = "builtin-param",
                Prefix = "param",
                Title = "Parameter Block",
                Category = "Parameters",
                Description = "Script or function param(...) block.",
                IsBuiltIn = true,
                Body =
                    "param(\r\n" +
                    "    [${1:string}]$${2:Name} = '${3:Default}'$0\r\n" +
                    ")"
            },
            new CodeSnippet
            {
                Id = "builtin-param-mandatory",
                Prefix = "param-mandatory",
                Title = "Mandatory Pipeline Parameter",
                Category = "Parameters",
                Description = "Parameter attribute marked Mandatory and ValueFromPipeline.",
                IsBuiltIn = true,
                Body =
                    "[Parameter(Mandatory, ValueFromPipeline)]\r\n" +
                    "[${1:string}]$${2:InputObject}$0"
            },
            new CodeSnippet
            {
                Id = "builtin-param-switch",
                Prefix = "param-switch",
                Title = "Switch Parameter",
                Category = "Parameters",
                Description = "Boolean switch parameter.",
                IsBuiltIn = true,
                Body = "[switch]$${1:Force}$0"
            },
            new CodeSnippet
            {
                Id = "builtin-validate-set",
                Prefix = "validate-set",
                Title = "ValidateSet Attribute",
                Category = "Parameters",
                Description = "Restrict parameter values to an explicit set of choices.",
                IsBuiltIn = true,
                Body = "[ValidateSet('${1:Option1}', '${2:Option2}')]$0"
            },
            new CodeSnippet
            {
                Id = "builtin-validate-notnull",
                Prefix = "validate-notnull",
                Title = "ValidateNotNullOrEmpty Attribute",
                Category = "Parameters",
                Description = "Ensure a parameter value is neither null nor empty.",
                IsBuiltIn = true,
                Body = "[ValidateNotNullOrEmpty()]$0"
            },
            new CodeSnippet
            {
                Id = "builtin-validate-range",
                Prefix = "validate-range",
                Title = "ValidateRange Attribute",
                Category = "Parameters",
                Description = "Restrict a numeric parameter to an inclusive range.",
                IsBuiltIn = true,
                Body = "[ValidateRange(${1:1}, ${2:100})]$0"
            },
            new CodeSnippet
            {
                Id = "builtin-validate-script",
                Prefix = "validate-script",
                Title = "ValidateScript Attribute",
                Category = "Parameters",
                Description = "Validate a parameter using a custom scriptblock.",
                IsBuiltIn = true,
                Body = "[ValidateScript({ ${1:Test-Path $_} })]$0"
            },
            new CodeSnippet
            {
                Id = "builtin-validate-pattern",
                Prefix = "validate-pattern",
                Title = "ValidatePattern Attribute",
                Category = "Parameters",
                Description = "Validate a string parameter against a regex pattern.",
                IsBuiltIn = true,
                Body = "[ValidatePattern('${1:^[a-zA-Z0-9]+$}')]$0"
            },

            // Control Flow
            new CodeSnippet
            {
                Id = "builtin-if",
                Prefix = "if",
                Title = "If Statement",
                Category = "Control Flow",
                Description = "Conditional if block.",
                IsBuiltIn = true,
                Body =
                    "if (${1:$condition}) {\r\n" +
                    "    $0\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-ifelse",
                Prefix = "ifelse",
                Title = "If / Else Statement",
                Category = "Control Flow",
                Description = "Conditional if / else block.",
                IsBuiltIn = true,
                Body =
                    "if (${1:$condition}) {\r\n" +
                    "    $2\r\n" +
                    "} else {\r\n" +
                    "    $0\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-switch",
                Prefix = "switch",
                Title = "Switch Statement",
                Category = "Control Flow",
                Description = "Multi-branch switch statement with default branch.",
                IsBuiltIn = true,
                Body =
                    "switch ($${1:value}) {\r\n" +
                    "    '${2:Case1}' { $3 }\r\n" +
                    "    '${4:Case2}' { $5 }\r\n" +
                    "    default { $0 }\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-foreach",
                Prefix = "foreach",
                Title = "Foreach Loop",
                Category = "Control Flow",
                Description = "Iterate over each element in a collection.",
                IsBuiltIn = true,
                Body =
                    "foreach ($${1:item} in $${2:collection}) {\r\n" +
                    "    $0\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-foreach-obj",
                Prefix = "foreach-obj",
                Title = "ForEach-Object Pipeline",
                Category = "Control Flow",
                Description = "Process pipeline objects using ForEach-Object.",
                IsBuiltIn = true,
                Body =
                    "ForEach-Object {\r\n" +
                    "    $0\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-for",
                Prefix = "for",
                Title = "For Loop",
                Category = "Control Flow",
                Description = "Index-based for loop.",
                IsBuiltIn = true,
                Body =
                    "for ($${1:i} = 0; $${1:i} -lt $${2:count}; $${1:i}++) {\r\n" +
                    "    $0\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-while",
                Prefix = "while",
                Title = "While Loop",
                Category = "Control Flow",
                Description = "Pre-condition while loop.",
                IsBuiltIn = true,
                Body =
                    "while (${1:$condition}) {\r\n" +
                    "    $0\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-dowhile",
                Prefix = "dowhile",
                Title = "Do / While Loop",
                Category = "Control Flow",
                Description = "Post-condition do / while loop.",
                IsBuiltIn = true,
                Body =
                    "do {\r\n" +
                    "    $0\r\n" +
                    "} while (${1:$condition})"
            },

            // Error Handling
            new CodeSnippet
            {
                Id = "builtin-try",
                Prefix = "try",
                Title = "Try / Catch",
                Category = "Error Handling",
                Description = "Handle terminating errors with try / catch.",
                IsBuiltIn = true,
                Body =
                    "try {\r\n" +
                    "    $0\r\n" +
                    "} catch {\r\n" +
                    "    Write-Error \"$_\"\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-tryf",
                Prefix = "tryf",
                Title = "Try / Catch / Finally",
                Category = "Error Handling",
                Description = "Handle errors and guarantee cleanup in finally.",
                IsBuiltIn = true,
                Body =
                    "try {\r\n" +
                    "    $1\r\n" +
                    "} catch {\r\n" +
                    "    Write-Error \"$_\"\r\n" +
                    "} finally {\r\n" +
                    "    $0\r\n" +
                    "}"
            },

            // Objects & Classes
            new CodeSnippet
            {
                Id = "builtin-psobj",
                Prefix = "psobj",
                Title = "PSCustomObject",
                Category = "Objects & Classes",
                Description = "Create a structured [PSCustomObject] literal.",
                IsBuiltIn = true,
                Body =
                    "[PSCustomObject]@{\r\n" +
                    "    ${1:Name}  = '${2:Value}'\r\n" +
                    "    ${3:Count} = ${4:0}$0\r\n" +
                    "}"
            },
            new CodeSnippet
            {
                Id = "builtin-splat",
                Prefix = "splat",
                Title = "Parameter Splatting",
                Category = "Objects & Classes",
                Description = "Define a splatting hashtable and pass @params to a command.",
                IsBuiltIn = true,
                Body =
                    "$${1:params} = @{\r\n" +
                    "    ${2:Path} = '${3:.}'\r\n" +
                    "}\r\n" +
                    "${4:Get-ChildItem} @$${1:params}$0"
            },
            new CodeSnippet
            {
                Id = "builtin-class",
                Prefix = "class",
                Title = "PowerShell Class",
                Category = "Objects & Classes",
                Description = "Class definition with property, constructor, and method.",
                IsBuiltIn = true,
                Body =
                    "class ${1:MyClass} {\r\n" +
                    "    [string]$${2:Name}\r\n" +
                    "\r\n" +
                    "    ${1:MyClass}([string]$name) {\r\n" +
                    "        $this.$${2:Name} = $name\r\n" +
                    "    }\r\n" +
                    "\r\n" +
                    "    [string] ToString() {\r\n" +
                    "        return $this.$${2:Name}\r\n" +
                    "    }\r\n" +
                    "}$0"
            },
            new CodeSnippet
            {
                Id = "builtin-enum",
                Prefix = "enum",
                Title = "PowerShell Enum",
                Category = "Objects & Classes",
                Description = "Enum definition.",
                IsBuiltIn = true,
                Body =
                    "enum ${1:MyStatus} {\r\n" +
                    "    ${2:Pending} = 0\r\n" +
                    "    ${3:Active}  = 1$0\r\n" +
                    "}"
            },

            // Help & Structure
            new CodeSnippet
            {
                Id = "builtin-help",
                Prefix = "help",
                Title = "Comment-Based Help",
                Category = "Help & Structure",
                Description = "Standard PowerShell comment-based help block.",
                IsBuiltIn = true,
                Body =
                    "<#\r\n" +
                    ".SYNOPSIS\r\n" +
                    "    ${1:Short description}\r\n" +
                    ".DESCRIPTION\r\n" +
                    "    ${2:Detailed description}\r\n" +
                    ".PARAMETER ${3:Name}\r\n" +
                    "    ${4:Parameter description}\r\n" +
                    ".EXAMPLE\r\n" +
                    "    ${5:Verb-Noun -Name 'Sample'}\r\n" +
                    "#>$0"
            },
            new CodeSnippet
            {
                Id = "builtin-region",
                Prefix = "region",
                Title = "Collapsible Region",
                Category = "Help & Structure",
                Description = "#region / #endregion folding markers.",
                IsBuiltIn = true,
                Body =
                    "#region ${1:Section}\r\n" +
                    "$0\r\n" +
                    "#endregion"
            },
            new CodeSnippet
            {
                Id = "builtin-requires",
                Prefix = "requires",
                Title = "#Requires Directive",
                Category = "Help & Structure",
                Description = "Specify minimum PowerShell version requirement.",
                IsBuiltIn = true,
                Body = "#Requires -Version ${1:7.0}$0"
            },
            new CodeSnippet
            {
                Id = "builtin-herestring",
                Prefix = "herestring",
                Title = "Here-String",
                Category = "Help & Structure",
                Description = "Multi-line expandable here-string.",
                IsBuiltIn = true,
                Body =
                    "@\"\r\n" +
                    "${1:Multi-line text}\r\n" +
                    "\"@$0"
            }
        };

        private readonly string _snippetsPath;
        private List<CodeSnippet> _customSnippets;

        public SnippetService(string? baseDir = null)
        {
            var root = baseDir ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PsPad");
            _snippetsPath = Path.Combine(root, "snippets.json");
            _customSnippets = LoadCustomSnippets();
        }

        public IReadOnlyList<CodeSnippet> GetAllSnippets()
        {
            var combined = new List<CodeSnippet>(BuiltInSnippets.Count + _customSnippets.Count);
            combined.AddRange(BuiltInSnippets);
            combined.AddRange(_customSnippets);
            return combined;
        }

        public IReadOnlyList<string> GetCategories()
        {
            return GetAllSnippets()
                .Select(s => string.IsNullOrWhiteSpace(s.Category) ? "General" : s.Category)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public CodeSnippet SaveCustomSnippet(CodeSnippet snippet)
        {
            if (snippet == null) throw new ArgumentNullException(nameof(snippet));

            var normalized = new CodeSnippet
            {
                Id = string.IsNullOrWhiteSpace(snippet.Id) ? "custom-" + Guid.NewGuid().ToString("N") : snippet.Id,
                Prefix = (snippet.Prefix ?? string.Empty).Trim(),
                Title = string.IsNullOrWhiteSpace(snippet.Title) ? (snippet.Prefix ?? "Untitled").Trim() : snippet.Title.Trim(),
                Category = string.IsNullOrWhiteSpace(snippet.Category) ? "Custom" : snippet.Category.Trim(),
                Description = snippet.Description?.Trim() ?? string.Empty,
                Body = snippet.Body ?? string.Empty,
                IsBuiltIn = false
            };

            var existingIndex = _customSnippets.FindIndex(s => string.Equals(s.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                _customSnippets[existingIndex] = normalized;
            }
            else
            {
                _customSnippets.Add(normalized);
            }

            PersistCustomSnippets();
            return normalized;
        }

        public bool DeleteCustomSnippet(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            var removed = _customSnippets.RemoveAll(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                PersistCustomSnippets();
            }
            return removed;
        }

        private List<CodeSnippet> LoadCustomSnippets()
        {
            try
            {
                if (File.Exists(_snippetsPath))
                {
                    var json = File.ReadAllText(_snippetsPath);
                    var items = JsonSerializer.Deserialize<List<CodeSnippet>>(json, JsonOptions);
                    if (items != null)
                    {
                        foreach (var item in items)
                        {
                            item.IsBuiltIn = false;
                            if (string.IsNullOrWhiteSpace(item.Id))
                            {
                                item.Id = "custom-" + Guid.NewGuid().ToString("N");
                            }
                        }
                        return items;
                    }
                }
            }
            catch
            {
                // Return empty custom list if corrupt
            }

            return new List<CodeSnippet>();
        }

        private void PersistCustomSnippets()
        {
            var dir = Path.GetDirectoryName(_snippetsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(_customSnippets, JsonOptions);
            File.WriteAllText(_snippetsPath, json);
        }
    }
}
