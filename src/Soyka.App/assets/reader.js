(() => {
  const ALLOWED = new Set([
    'P', 'H1', 'H2', 'H3', 'H4', 'H5', 'H6', 'BLOCKQUOTE', 'PRE', 'CODE',
    'UL', 'OL', 'LI', 'STRONG', 'B', 'EM', 'I', 'U', 'S', 'BR', 'HR',
    'A', 'IMG', 'FIGURE', 'FIGCAPTION', 'SPAN', 'DIV', 'TABLE', 'THEAD',
    'TBODY', 'TR', 'TD', 'TH', 'DL', 'DT', 'DD', 'SUP', 'SUB', 'MARK'
  ]);
  const DROP = new Set([
    'SCRIPT', 'STYLE', 'IFRAME', 'OBJECT', 'EMBED', 'SVG', 'MATH', 'LINK',
    'META', 'BASE', 'FORM', 'INPUT', 'BUTTON', 'TEXTAREA', 'SELECT',
    'VIDEO', 'AUDIO', 'SOURCE', 'TRACK', 'CANVAS', 'TEMPLATE', 'NOSCRIPT'
  ]);

  function cleanUrl(raw, allowMailto) {
    if (!raw) return null;
    try {
      const u = new URL(String(raw).trim());
      if (u.protocol === 'http:' || u.protocol === 'https:') return u.href;
      if (allowMailto && u.protocol === 'mailto:') return u.href;
    } catch { }
    return null;
  }

  function sanitize(node) {
    if (node.nodeType === Node.TEXT_NODE) return document.createTextNode(node.nodeValue || '');
    if (node.nodeType !== Node.ELEMENT_NODE) return null;

    const tag = node.tagName.toUpperCase();
    if (DROP.has(tag)) return null;

    if (!ALLOWED.has(tag)) {
      const fragment = document.createDocumentFragment();
      for (const child of Array.from(node.childNodes)) {
        const clean = sanitize(child);
        if (clean) fragment.appendChild(clean);
      }
      return fragment;
    }

    const el = document.createElement(tag.toLowerCase());
    if (tag === 'IMG') {
      const src = cleanUrl(node.getAttribute('src') || node.getAttribute('data-src') || '', false);
      if (!src) return null;
      el.setAttribute('src', src);
      const alt = node.getAttribute('alt');
      if (alt) el.setAttribute('alt', alt);
      const title = node.getAttribute('title');
      if (title) el.setAttribute('title', title);
      el.setAttribute('loading', 'lazy');
    } else if (tag === 'A') {
      const href = cleanUrl(node.getAttribute('href') || '', true);
      if (href) {
        el.setAttribute('href', href);
        el.setAttribute('target', '_blank');
        el.setAttribute('rel', 'noopener noreferrer');
      }
    }

    for (const child of Array.from(node.childNodes)) {
      const clean = sanitize(child);
      if (clean) el.appendChild(clean);
    }
    return el;
  }

  function render(data) {
    if (!data) return null;
    document.title = (data.title || 'Чтение') + ' — чтение';
    document.getElementById('title').textContent = data.title || 'Без заголовка';

    const src = data.source || '';
    let host = '';
    try { host = src ? new URL(src).host : ''; } catch { host = ''; }
    document.getElementById('meta').textContent = host ? ('Источник: ' + host) : '';

    const content = document.getElementById('content');
    content.replaceChildren();
    const template = document.createElement('template');
    template.innerHTML = String(data.html || '');
    for (const child of Array.from(template.content.childNodes)) {
      const clean = sanitize(child);
      if (clean) content.appendChild(clean);
    }
    return 'ok';
  }

  window.soykaReader = { render };

  let size = 18;
  const apply = () => { document.body.style.fontSize = size + 'px'; };
  document.getElementById('bigger').addEventListener('click', () => {
    size = Math.min(30, size + 2);
    apply();
  });
  document.getElementById('smaller').addEventListener('click', () => {
    size = Math.max(13, size - 2);
    apply();
  });

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.postMessage({ soykaReaderReady: true });
  }
})();
