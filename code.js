// Shows part of a code file from GitHub inside a <pre>. The link says which file:
//   <pre data-from="void Method("><a href="https://github.com/user/repo/blob/main/File.cs">File.cs</a></pre>
// It starts at the first line that contains data-from and ends at the closing brace of that method.
// data-until="text" ends it just before the line that contains that text. Without data-from, the whole file is shown.
// If the file can't be loaded or the text isn't in it, the link stays and the console says why.
const KEYWORDS = /^(abstract|as|base|bool|break|byte|case|catch|char|class|const|continue|default|do|double|else|enum|event|extends|false|final|finally|float|for|foreach|get|if|implements|in|int|interface|internal|is|long|mat[234]|namespace|new|null|object|out|override|params|private|protected|public|readonly|ref|return|sealed|set|short|static|string|struct|super|switch|this|throw|true|try|typeof|uint|uniform|using|var|vec[234]|virtual|void|where|while)$/;
// shortcut: works line by line, so /* comments */ and strings over several lines stay uncolored; use highlight.js if you need them
const TOKENS = /(\/\/.*)|("(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|\b\d[\w.]*)|([A-Za-z_]\w*)/g;

const indent = line => line.search(/\S|$/);

function excerpt(text, from, until) {
  const lines = text.replace(/\r/g, '').split('\n');
  const start = from ? lines.findIndex(l => l.includes(from)) : 0;
  if (start < 0) throw new Error(`"${from}" not found`);
  let end = lines.length;
  if (until) end = lines.findIndex((l, i) => i > start && l.includes(until));
  else if (from) end = lines.findIndex((l, i) => i > start && l.trim() === '}' && indent(l) === indent(lines[start])) + 1;
  if (end <= start) throw new Error(`no end found after "${from}"`);
  return lines.slice(start, end).join('\n').trimEnd().split('\n').map(l => l.slice(Math.min(indent(lines[start]), indent(l))));
}

function colored(line) {
  const row = document.createElement('span');
  row.className = 'l';
  row.style.setProperty('--i', indent(line) + 4 + 'ch');
  let last = 0;
  for (const m of line.matchAll(TOKENS)) {
    const kind = m[1] ? 'c' : m[2] ? 's' : KEYWORDS.test(m[3]) ? 'k' : '';
    if (!kind) continue;
    const token = document.createElement('span');
    token.className = kind;
    token.textContent = m[0];
    row.append(line.slice(last, m.index), token);
    last = m.index + m[0].length;
  }
  row.append(line.slice(last));
  return row;
}

for (const link of document.querySelectorAll('pre > a')) {
  const pre = link.parentElement;
  fetch(link.href.replace('github.com', 'raw.githubusercontent.com').replace('/blob/', '/'))
    .then(r => r.ok ? r.text() : Promise.reject(new Error(r.status)))
    .then(text => {
      const block = document.createElement('code');
      block.append(...excerpt(text, pre.dataset.from, pre.dataset.until).map(colored));
      pre.replaceChildren(block);
    })
    .catch(e => console.error(`${link.textContent}: ${e.message}`));
}
