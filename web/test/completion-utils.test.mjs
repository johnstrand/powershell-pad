import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const { buildCompletionItem, shouldSuppressSnippets } = require('../src/completion-utils.js');

test('buildCompletionItem preserves dash prefix for ParameterName label and filterText', () => {
  const mapped = buildCompletionItem({
    completionText: '-Path',
    listItemText: 'Path',
    resultType: 'ParameterName',
    toolTip: 'Path parameter'
  }, 3, '-P');

  assert.equal(mapped.label, '-Path');
  assert.equal(mapped.filterText, '-Path');
  assert.equal(mapped.insertText, '-Path');
  assert.equal(mapped.sortText, '00003');
  assert.deepEqual(mapped.documentation, { value: 'Path parameter' });
});

test('buildCompletionItem preserves dollar prefix for Variable label and filterText', () => {
  const mapped = buildCompletionItem({
    completionText: '$path',
    listItemText: 'path',
    resultType: 'Variable',
    toolTip: ''
  }, 0, '$p');

  assert.equal(mapped.label, '$path');
  assert.equal(mapped.filterText, '$path');
  assert.equal(mapped.insertText, '$path');
  assert.equal(mapped.documentation, undefined);
});

test('buildCompletionItem strips leading quote from filterText when range is unquoted', () => {
  const unquoted = buildCompletionItem({
    completionText: "'C:\\Program Files'",
    listItemText: 'Program Files',
    resultType: 'ProviderContainer',
    toolTip: ''
  }, 1, 'C:\\Prog');

  assert.equal(unquoted.label, 'Program Files');
  assert.equal(unquoted.filterText, 'C:\\Program Files\'');
  assert.equal(unquoted.insertText, "'C:\\Program Files'");

  const quoted = buildCompletionItem({
    completionText: "'C:\\Program Files'",
    listItemText: 'Program Files',
    resultType: 'ProviderContainer',
    toolTip: ''
  }, 1, "'C:\\Prog");

  assert.equal(quoted.filterText, "'C:\\Program Files'");
});

test('buildCompletionItem keeps ListItemText for commands and properties', () => {
  const mapped = buildCompletionItem({
    completionText: 'Get-ChildItem',
    listItemText: 'Get-ChildItem',
    resultType: 'Command',
    toolTip: 'Gets items'
  }, 12, 'Get-Ch');

  assert.equal(mapped.label, 'Get-ChildItem');
  assert.equal(mapped.filterText, 'Get-ChildItem');
  assert.equal(mapped.sortText, '00012');
});

test('shouldSuppressSnippets suppresses after trigger punctuation and allows normal boundaries', () => {
  for (const ch of ['.', ':', '-', '$', '\\', '/']) {
    assert.equal(shouldSuppressSnippets(ch), true, `Expected suppression for '${ch}'`);
  }
  for (const ch of [' ', '(', '{', '', 'a']) {
    assert.equal(shouldSuppressSnippets(ch), false, `Did not expect suppression for '${ch}'`);
  }
});
