(function () {
  'use strict';

  const tabs = new Map(); // tabId -> { model, viewState }
  const pendingRpc = new Map(); // id -> { resolve, reject }
  let editor = null;
  let activeTabId = null;
  let currentSnippets = [];
  let rpcCounter = 0;
  let suppressChangeEvent = false;
  let contentDebounceTimer = null;

  function postToHost(payload) {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(payload);
    }
  }

  function postAction(action, extra) {
    postToHost(Object.assign({ type: 'action', action }, extra || {}));
  }

  function requestHost(method, params) {
    return new Promise((resolve, reject) => {
      const id = 'rpc_' + (++rpcCounter);
      const timer = setTimeout(() => {
        if (pendingRpc.has(id)) {
          pendingRpc.delete(id);
          resolve(null);
        }
      }, 4000);

      pendingRpc.set(id, {
        resolve: (val) => {
          clearTimeout(timer);
          resolve(val);
        },
        reject: (err) => {
          clearTimeout(timer);
          reject(err);
        }
      });

      postToHost({
        type: 'rpcRequest',
        id,
        method,
        params
      });
    });
  }

  function defineThemes(monaco) {
    monaco.editor.defineTheme('pspad-dark', {
      base: 'vs-dark',
      inherit: true,
      rules: [
        { token: 'comment', foreground: '6A9955' },
        { token: 'keyword', foreground: '569CD6', fontStyle: 'bold' },
        { token: 'string', foreground: 'CE9178' },
        { token: 'variable', foreground: '9CDCFE' },
        { token: 'number', foreground: 'B5CEA8' },
        { token: 'type', foreground: '4EC9B0' },
        { token: 'operator', foreground: 'D4D4D4' }
      ],
      colors: {
        'editor.background': '#1E1E1E',
        'editor.foreground': '#D4D4D4',
        'editorLineNumber.foreground': '#6E7681',
        'editor.lineHighlightBackground': '#26292E'
      }
    });

    monaco.editor.defineTheme('pspad-light', {
      base: 'vs',
      inherit: true,
      rules: [
        { token: 'comment', foreground: '008000' },
        { token: 'keyword', foreground: '0000FF', fontStyle: 'bold' },
        { token: 'string', foreground: 'A31515' },
        { token: 'variable', foreground: '001080' },
        { token: 'number', foreground: '098658' },
        { token: 'type', foreground: '267F99' }
      ],
      colors: {
        'editor.background': '#FFFFFF',
        'editor.foreground': '#1F2328'
      }
    });

    monaco.editor.defineTheme('pspad-ise', {
      base: 'vs',
      inherit: true,
      rules: [
        { token: 'comment', foreground: '006400' },
        { token: 'keyword', foreground: '00008B', fontStyle: 'bold' },
        { token: 'string', foreground: '8B0000' },
        { token: 'variable', foreground: 'FF4500' },
        { token: 'number', foreground: '800080' },
        { token: 'type', foreground: '008080' },
        { token: 'operator', foreground: '696969' }
      ],
      colors: {
        'editor.background': '#FFFFFF',
        'editor.foreground': '#000000',
        'editorLineNumber.foreground': '#2B91AF',
        'editor.lineHighlightBackground': '#F0F4FA'
      }
    });
  }

  function mapCompletionKind(monaco, resultType) {
    const k = monaco.languages.CompletionItemKind;
    switch (resultType) {
      case 'Command': return k.Function;
      case 'ParameterName': return k.Property;
      case 'ParameterValue': return k.EnumMember;
      case 'Variable': return k.Variable;
      case 'Property': return k.Property;
      case 'Method': return k.Method;
      case 'Type': return k.Class;
      case 'Namespace': return k.Module;
      case 'ProviderItem': return k.File;
      case 'ProviderContainer': return k.Folder;
      case 'Keyword': return k.Keyword;
      default: return k.Text;
    }
  }

  function registerPowerShellProviders(monaco) {
    monaco.languages.registerCompletionItemProvider('powershell', {
      triggerCharacters: ['.', '-', ':', '$', '\\', '/', ' '],
      provideCompletionItems: async function (model, position) {
        if (!activeTabId) return { suggestions: [] };
        const script = model.getValue();
        const cursorOffset = model.getOffsetAt(position);
        const resp = await requestHost('complete', {
          tabId: activeTabId,
          script,
          cursorOffset
        });

        if (!resp || !Array.isArray(resp.items) || resp.items.length === 0) {
          return { suggestions: [] };
        }

        const startPos = model.getPositionAt(resp.replacementIndex);
        const endPos = model.getPositionAt(resp.replacementIndex + resp.replacementLength);
        const range = new monaco.Range(startPos.lineNumber, startPos.column, endPos.lineNumber, endPos.column);
        const textInRange = model.getValueInRange(range);

        const suggestions = resp.items.map((item, idx) => {
          const isParamOrVar = item.resultType === 'ParameterName' || item.resultType === 'Variable';
          const displayLabel = isParamOrVar
            ? item.completionText
            : (item.listItemText || item.completionText);

          let filterText = item.completionText;
          if ((filterText.startsWith("'") || filterText.startsWith('"')) &&
              !(textInRange.startsWith("'") || textInRange.startsWith('"'))) {
            filterText = filterText.slice(1);
          }

          return {
            label: displayLabel,
            kind: mapCompletionKind(monaco, item.resultType),
            insertText: item.completionText,
            filterText,
            detail: item.resultType,
            documentation: item.toolTip ? { value: item.toolTip } : undefined,
            range,
            sortText: String(idx).padStart(5, '0')
          };
        });

        return { suggestions };
      }
    });

    monaco.languages.registerCompletionItemProvider('powershell', {
      provideCompletionItems: function (model, position) {
        if (!currentSnippets || currentSnippets.length === 0) {
          return { suggestions: [] };
        }

        const word = model.getWordUntilPosition(position);
        if (word.startColumn > 1) {
          const prevChar = model.getValueInRange(new monaco.Range(
            position.lineNumber,
            word.startColumn - 1,
            position.lineNumber,
            word.startColumn
          ));
          if (prevChar === '.' || prevChar === ':' || prevChar === '-' || prevChar === '$' || prevChar === '\\' || prevChar === '/') {
            return { suggestions: [] };
          }
        }

        const range = new monaco.Range(
          position.lineNumber,
          word.startColumn,
          position.lineNumber,
          word.endColumn
        );

        const suggestions = currentSnippets.map((s) => ({
          label: { label: s.prefix, description: s.title },
          kind: monaco.languages.CompletionItemKind.Snippet,
          insertText: s.body,
          insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
          detail: s.category + ' Snippet',
          documentation: {
            value: (s.description ? s.description + '\n\n' : '') + '```powershell\n' + s.body + '\n```'
          },
          range
        }));

        return { suggestions };
      }
    });

    monaco.languages.registerHoverProvider('powershell', {
      provideHover: async function (model, position) {
        if (!activeTabId) return null;
        const resp = await requestHost('hover', {
          tabId: activeTabId,
          script: model.getValue(),
          line: position.lineNumber,
          column: position.column,
          cursorOffset: model.getOffsetAt(position)
        });

        if (!resp || !resp.markdown) {
          return null;
        }

        return {
          contents: [{ value: resp.markdown }]
        };
      }
    });

    monaco.languages.registerSignatureHelpProvider('powershell', {
      signatureHelpTriggerCharacters: [' ', '-'],
      provideSignatureHelp: async function (model, position) {
        if (!activeTabId) return null;
        const resp = await requestHost('signatureHelp', {
          tabId: activeTabId,
          script: model.getValue(),
          cursorOffset: model.getOffsetAt(position)
        });

        if (!resp || !Array.isArray(resp.signatures) || resp.signatures.length === 0) {
          return null;
        }

        return {
          value: {
            signatures: resp.signatures.map(s => ({
              label: s.label,
              documentation: s.documentation || '',
              parameters: (s.parameters || []).map(p => ({
                label: p.label,
                documentation: p.documentation || ''
              }))
            })),
            activeSignature: resp.activeSignature || 0,
            activeParameter: resp.activeParameter || 0
          },
          dispose: function () { }
        };
      }
    });

    monaco.languages.registerDocumentFormattingEditProvider('powershell', {
      provideDocumentFormattingEdits: async function (model) {
        if (!activeTabId) return [];
        const resp = await requestHost('format', {
          tabId: activeTabId,
          script: model.getValue()
        });
        if (!resp || typeof resp.formattedScript !== 'string') {
          return [];
        }
        return [{
          range: model.getFullModelRange(),
          text: resp.formattedScript
        }];
      }
    });
  }

  function registerCommandsAndKeys(monaco) {
    editor.addCommand(monaco.KeyCode.F5, () => postAction('runScript'));
    editor.addCommand(monaco.KeyCode.F8, () => postAction('runSelection'));
    editor.addCommand(monaco.KeyMod.Shift | monaco.KeyCode.F5, () => postAction('stopExecution'));
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.PauseBreak, () => postAction('stopExecution'));
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyL, () => postAction('clearConsole'));
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyN, () => postAction('newTab'));
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyW, () => postAction('closeTab'));
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, () => postAction('saveTab'));
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyO, () => postAction('openFile'));
    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyJ, () => postAction('openSnippets'));
  }

  function openTab(tabId, content) {
    if (!editor || !window.monaco) return;

    if (activeTabId && tabs.has(activeTabId)) {
      const prev = tabs.get(activeTabId);
      prev.viewState = editor.saveViewState();
    }

    let entry = tabs.get(tabId);
    if (!entry) {
      const uri = window.monaco.Uri.parse('inmemory://pspad/' + encodeURIComponent(tabId) + '.ps1');
      let model = window.monaco.editor.getModel(uri);
      if (!model) {
        model = window.monaco.editor.createModel(content || '', 'powershell', uri);
      } else if (typeof content === 'string' && model.getValue() !== content) {
        suppressChangeEvent = true;
        model.setValue(content);
        suppressChangeEvent = false;
      }

      model.onDidChangeContent(() => {
        if (suppressChangeEvent) return;
        if (contentDebounceTimer) clearTimeout(contentDebounceTimer);
        const capturedTabId = tabId;
        const capturedText = model.getValue();
        contentDebounceTimer = setTimeout(() => {
          postToHost({
            type: 'contentChanged',
            tabId: capturedTabId,
            content: capturedText
          });
        }, 220);
      });

      entry = { model, viewState: null };
      tabs.set(tabId, entry);
    }

    activeTabId = tabId;
    editor.setModel(entry.model);
    if (entry.viewState) {
      editor.restoreViewState(entry.viewState);
    }
    editor.focus();

    const pos = editor.getPosition() || { lineNumber: 1, column: 1 };
    postToHost({ type: 'cursorChanged', line: pos.lineNumber, column: pos.column });
  }

  function closeTab(tabId) {
    const entry = tabs.get(tabId);
    if (!entry) return;
    tabs.delete(tabId);
    if (activeTabId === tabId) {
      activeTabId = null;
      if (editor) {
        editor.setModel(null);
      }
    }
    entry.model.dispose();
  }

  function setMarkers(tabId, items) {
    if (!window.monaco) return;
    const entry = tabs.get(tabId);
    if (!entry) return;
    const sev = window.monaco.MarkerSeverity;
    const markers = (items || []).map(d => ({
      startLineNumber: d.startLine || 1,
      startColumn: d.startColumn || 1,
      endLineNumber: d.endLine || d.startLine || 1,
      endColumn: d.endColumn || (d.startColumn || 1) + 1,
      message: d.ruleName ? `[${d.ruleName}] ${d.message}` : d.message,
      severity: d.severity === 'Error' ? sev.Error : (d.severity === 'Information' ? sev.Info : sev.Warning)
    }));
    window.monaco.editor.setModelMarkers(entry.model, 'pspad', markers);
  }

  function getSelectionOrCurrentLine() {
    if (!editor) return '';
    const model = editor.getModel();
    if (!model) return '';
    const sel = editor.getSelection();
    if (sel && !sel.isEmpty()) {
      return model.getValueInRange(sel);
    }
    const pos = editor.getPosition();
    if (!pos) return '';
    return model.getLineContent(pos.lineNumber);
  }

  function insertText(text) {
    if (!editor || typeof text !== 'string') return;
    const selection = editor.getSelection();
    if (!selection) return;
    editor.executeEdits('pspad-insert', [{
      range: selection,
      text: text,
      forceMoveMarkers: true
    }]);
    editor.focus();
  }

  function handleHostMessage(msg) {
    if (!msg || typeof msg !== 'object') return;
    switch (msg.type) {
      case 'rpcResponse': {
        const pending = pendingRpc.get(msg.id);
        if (pending) {
          pendingRpc.delete(msg.id);
          if (msg.error) pending.reject(new Error(msg.error));
          else pending.resolve(msg.result);
        }
        break;
      }
      case 'openTab':
        openTab(msg.tabId, msg.content);
        break;
      case 'closeTab':
        closeTab(msg.tabId);
        break;
      case 'setContent': {
        const entry = tabs.get(msg.tabId);
        if (entry && typeof msg.content === 'string') {
          suppressChangeEvent = true;
          entry.model.setValue(msg.content);
          suppressChangeEvent = false;
        }
        break;
      }
      case 'setMarkers':
        setMarkers(msg.tabId, msg.items);
        break;
      case 'setTheme':
        if (window.monaco && msg.theme) {
          window.monaco.editor.setTheme(msg.theme);
          const bg = msg.theme === 'pspad-dark' ? '#1E1E1E' : '#FFFFFF';
          document.body.style.backgroundColor = bg;
          document.getElementById('editor-container').style.backgroundColor = bg;
        }
        break;
      case 'setFontSize':
        if (editor && msg.fontSize) {
          editor.updateOptions({ fontSize: msg.fontSize });
        }
        break;
      case 'insertText':
        insertText(msg.text);
        break;
      case 'setSnippets':
        currentSnippets = Array.isArray(msg.snippets) ? msg.snippets : [];
        break;
      case 'insertSnippet':
        if (editor && typeof msg.body === 'string') {
          editor.focus();
          const controller = editor.getContribution('snippetController2');
          if (controller && typeof controller.insert === 'function') {
            controller.insert(msg.body);
          } else {
            insertText(msg.body);
          }
        }
        break;
      case 'formatDocument':
        if (editor) {
          editor.getAction('editor.action.formatDocument').run();
        }
        break;
      case 'focus':
        if (editor) editor.focus();
        break;
    }
  }

  window.pspadApi = {
    getTabContent: function (tabId) {
      const entry = tabs.get(tabId || activeTabId);
      return entry ? entry.model.getValue() : '';
    },
    getSelectionOrCurrentLine: getSelectionOrCurrentLine
  };

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', function (event) {
      handleHostMessage(event.data);
    });
  }

  require.config({
    paths: {
      vs: 'https://pspad.local/vs'
    }
  });

  require(['vs/editor/editor.main'], function (monaco) {
    defineThemes(monaco);
    registerPowerShellProviders(monaco);

    editor = monaco.editor.create(document.getElementById('editor-container'), {
      value: '',
      language: 'powershell',
      theme: 'pspad-dark',
      automaticLayout: true,
      fontSize: 14,
      fontFamily: "'Cascadia Code', 'Cascadia Mono', Consolas, 'Courier New', monospace",
      fontLigatures: true,
      minimap: { enabled: false },
      scrollBeyondLastLine: false,
      wordWrap: 'off',
      tabSize: 4,
      insertSpaces: true,
      renderWhitespace: 'selection',
      bracketPairColorization: { enabled: true },
      suggestOnTriggerCharacters: true,
      suggest: { filterGraceful: true },
      quickSuggestions: { other: true, comments: false, strings: true }
    });

    registerCommandsAndKeys(monaco);

    editor.onDidChangeCursorPosition(function (e) {
      postToHost({
        type: 'cursorChanged',
        line: e.position.lineNumber,
        column: e.position.column
      });
    });

    postToHost({ type: 'editorReady' });
  });
})();
