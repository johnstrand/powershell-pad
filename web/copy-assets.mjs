import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const monacoSrc = path.join(__dirname, 'node_modules', 'monaco-editor', 'min', 'vs');
const webSrc = path.join(__dirname, 'src');
const destRoot = path.resolve(__dirname, '..', 'src', 'PsPad.App', 'Assets', 'Monaco');
const destVs = path.join(destRoot, 'vs');

if (!fs.existsSync(monacoSrc)) {
  console.error(`Missing monaco-editor at ${monacoSrc}. Run npm install first.`);
  process.exit(1);
}

fs.mkdirSync(destRoot, { recursive: true });
fs.rmSync(destVs, { recursive: true, force: true });
fs.cpSync(monacoSrc, destVs, { recursive: true });

for (const file of ['index.html', 'editor.css', 'completion-utils.js', 'editor.js']) {
  const srcFile = path.join(webSrc, file);
  if (fs.existsSync(srcFile)) {
    fs.copyFileSync(srcFile, path.join(destRoot, file));
  }
}

console.log(`Copied Monaco assets to ${destRoot}`);
