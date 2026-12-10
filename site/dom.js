// Small DOM helpers. Text is always set with textContent, never as HTML: an imported configuration is untrusted input.

/**
 * Creates an element. `attrs` sets properties and attributes; `on*` functions become event listeners. Children are
 * nodes or strings; null and false are skipped.
 */
export function h(tag, attrs = {}, ...children) {
  const element = document.createElement(tag);
  for (const [key, value] of Object.entries(attrs ?? {})) {
    if (value === null || value === undefined || value === false) {
      continue;
    }
    if (key.startsWith('on') && typeof value === 'function') {
      element.addEventListener(key.slice(2).toLowerCase(), value);
    } else if (key === 'class') {
      element.className = value;
    } else if (key === 'dataset') {
      Object.assign(element.dataset, value);
    } else if (key in element && typeof value !== 'string') {
      element[key] = value;
    } else {
      element.setAttribute(key, value === true ? '' : String(value));
    }
  }
  append(element, children);
  return element;
}

function append(element, children) {
  for (const child of children.flat(Infinity)) {
    if (child === null || child === undefined || child === false) {
      continue;
    }
    element.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
}

/** Text with `code` between backticks and *emphasis* between asterisks, as nodes. */
export function rich(text) {
  return text.split('`').map((part, index) => (index % 2 === 1
    ? h('code', {}, part)
    : part.split('*').map((piece, inner) => (inner % 2 === 1 ? h('em', {}, piece) : piece))));
}

/** Copies text to the clipboard; returns false when the browser refuses. */
export async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}

/** A command block with a copy button. */
export function commandBlock(command) {
  const code = h('code', {}, command);
  const button = h('button', {
    type: 'button',
    class: 'copy',
    'aria-label': 'Copy command',
    onclick: async () => {
      const copied = await copyText(code.textContent);
      button.textContent = copied ? 'Copied' : 'Select and copy';
      setTimeout(() => { button.textContent = 'Copy'; }, 1600);
    },
  }, 'Copy');
  return h('div', { class: 'cmd-wrap' }, h('pre', { class: 'cmd' }, code), button);
}

/** Reads and writes JSON in localStorage; a browser that refuses storage just keeps nothing. */
export const storage = {
  read(key, fallback) {
    try {
      const value = localStorage.getItem(key);
      return value === null ? fallback : JSON.parse(value);
    } catch {
      return fallback;
    }
  },
  write(key, value) {
    try {
      localStorage.setItem(key, JSON.stringify(value));
    } catch {
      // Private mode or storage turned off: the page works without it.
    }
  },
};
