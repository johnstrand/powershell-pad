(function (root, factory) {
  const api = factory();
  if (typeof module === 'object' && module.exports) {
    module.exports = api;
  }
  if (root) {
    root.pspadCompletionUtils = api;
  }
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  function buildCompletionItem(item, index, textInRange) {
    const completionText = (item && item.completionText) || '';
    const listItemText = (item && item.listItemText) || '';
    const resultType = (item && item.resultType) || '';
    const toolTip = (item && item.toolTip) || '';
    const rangeText = typeof textInRange === 'string' ? textInRange : '';

    const isParamOrVar = resultType === 'ParameterName' || resultType === 'Variable';
    const label = isParamOrVar
      ? completionText
      : (listItemText || completionText);

    let filterText = completionText;
    if ((filterText.startsWith("'") || filterText.startsWith('"')) &&
        !(rangeText.startsWith("'") || rangeText.startsWith('"'))) {
      filterText = filterText.slice(1);
    }

    return {
      label,
      insertText: completionText,
      filterText,
      detail: resultType,
      documentation: toolTip ? { value: toolTip } : undefined,
      sortText: String(index).padStart(5, '0')
    };
  }

  function shouldSuppressSnippets(prevChar) {
    return prevChar === '.' ||
      prevChar === ':' ||
      prevChar === '-' ||
      prevChar === '$' ||
      prevChar === '\\' ||
      prevChar === '/';
  }

  return {
    buildCompletionItem,
    shouldSuppressSnippets
  };
});
