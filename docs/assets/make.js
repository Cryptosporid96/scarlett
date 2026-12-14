// The "Make" pages (docs/make/): the list of pages at the left, Previous and Next, "On this page", Copy buttons and
// colours for code. There is no build step: every page is plain HTML and this one file knows the order of the pages.
// To add a page, write its HTML file and add a line to PAGES below.
(() => {
  // Addresses are relative to docs/make/. A group's first entry is its opening page.
  const PAGES = [
    { group: null, href: './', title: 'Start here' },
    { group: 'Themes', href: 'themes/', title: 'What a theme can change' },
    { group: 'Themes', href: 'themes/first-theme.html', title: 'Your first theme' },
    { group: 'Themes', href: 'themes/package.html', title: 'Package and manifest' },
    { group: 'Themes', href: 'themes/tokens.html', title: 'Design tokens' },
    { group: 'Themes', href: 'themes/layouts.html', title: 'Layouts' },
    { group: 'Themes', href: 'themes/nodes.html', title: 'Node reference' },
    { group: 'Themes', href: 'themes/screens.html', title: 'Screen reference' },
    { group: 'Themes', href: 'themes/check-and-share.html', title: 'Check, fix and share' },
    { group: 'Plugins', href: 'plugins/', title: 'What a plugin can do' },
    { group: 'Plugins', href: 'plugins/first-plugin.html', title: 'Your first plugin' },
    { group: 'Plugins', href: 'plugins/package.html', title: 'Package and permissions' },
    { group: 'Plugins', href: 'plugins/api.html', title: 'Runtime and API' },
    { group: 'Plugins', href: 'plugins/debug-and-share.html', title: 'Debug and share' },
  ];

  const $ = (s, el = document) => el.querySelector(s), $$ = (s, el = document) => [...el.querySelectorAll(s)];
  const make = new URL('../make/', document.currentScript.src);
  const esc = s => s.replace(/[&<>]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;' }[c]));
  // The same page is /make/themes/, /make/themes/index.html and, opened as a file, …/themes/index.html.
  const key = u => new URL(u, location.href).pathname.replace(/index\.html$/, '');
  // Opened from a folder on disk there is no server to turn "themes/" into "themes/index.html".
  const link = href => new URL(href, make).href + (location.protocol === 'file:' && /\/$/.test(new URL(href, make).pathname) ? 'index.html' : '');
  const here = key(location.href);
  const at = PAGES.findIndex(p => key(link(p.href)) === here);

  // ---- The list of pages ----
  const side = $('#side');
  if (side) {
    let html = '', group;
    PAGES.forEach((p, i) => {
      if (p.group !== group) {
        if (i) html += '</ul>';
        html += (p.group ? `<h2>${p.group}</h2>` : '') + `<ul${p.group ? '' : ' class="all"'}>`;
        group = p.group;
      }
      html += `<li><a href="${link(p.href)}"${i === at ? ' class="cur" aria-current="page"' : ''}>${esc(p.title)}</a></li>`;
    });
    const cur = PAGES[at];
    side.innerHTML = `<summary><span><small>${cur && cur.group ? cur.group : 'Guide'}</small>${cur ? esc(cur.title) : 'All pages'}</span></summary><div class="list">${html}</ul></div>`;
    // One element for both shapes: always open as a column, a drop-down the reader opens on a phone.
    const narrow = matchMedia('(max-width:54rem)');
    const fit = () => { side.open = !narrow.matches; };
    narrow.addEventListener('change', fit); fit();
    $('summary', side).addEventListener('click', e => { if (!narrow.matches) e.preventDefault(); });
  }

  // The bar's tab for this part of the guide.
  const part = at < 0 ? null : PAGES[at].group;
  $$('.tabs a').forEach(a => {
    const on = (a.dataset.part || null) === part;
    a.classList.toggle('cur', on);
    on ? a.setAttribute('aria-current', 'true') : a.removeAttribute('aria-current');
  });

  // ---- Previous and Next ----
  const pager = $('#pager');
  if (pager && at >= 0) {
    const card = (p, cls, word) => p ? `<a class="${cls}" href="${link(p.href)}"><small>${word}</small><b>${esc(p.title)}</b></a>` : '';
    pager.innerHTML = card(PAGES[at - 1], 'prev', 'Previous') + card(PAGES[at + 1], 'next', 'Next');
  }

  // ---- Headings: a link of their own, and "On this page" ----
  const main = $('main');
  const deep = main && main.dataset.toc === 'deep';
  const heads = $$(deep ? '.prose h2[id],.prose h3[id]' : '.prose h2[id]');
  $$('.prose h2[id],.prose h3[id]').forEach(h => {
    const a = document.createElement('a');
    a.className = 'anchor'; a.href = '#' + h.id; a.textContent = '#';
    a.setAttribute('aria-label', 'Link to this section');
    h.append(a);
  });
  const toc = $('#toc');
  if (toc && heads.length > 1) {
    const text = h => esc(h.firstChild ? [...h.childNodes].filter(n => !(n.classList && n.classList.contains('anchor'))).map(n => n.textContent).join('') : '');
    toc.innerHTML = '<h2>On this page</h2><ul>' + heads.map(h => `<li><a href="#${h.id}"${h.tagName === 'H3' ? ' class="sub"' : ''}>${text(h)}</a></li>`).join('') + '</ul>';
    const links = $$('a', toc);
    let cur = -1;
    const spy = () => {
      const y = scrollY + innerHeight * .25; let i = 0;
      heads.forEach((h, j) => { if (h.getBoundingClientRect().top + scrollY <= y) i = j; });
      if (innerHeight + scrollY >= document.documentElement.scrollHeight - 2) i = heads.length - 1;
      if (i === cur) return;
      cur = i;
      links.forEach((a, j) => a.classList.toggle('cur', j === i));
      // Keep the marked line in view in a long list.
      const a = links[i], box = toc;
      if (a.offsetTop < box.scrollTop + 40 || a.offsetTop > box.scrollTop + box.clientHeight - 60) box.scrollTop = a.offsetTop - box.clientHeight / 2;
    };
    addEventListener('scroll', spy, { passive: true }); addEventListener('resize', spy); spy();
  } else if (toc) toc.hidden = true;

  // ---- Code: colours and a Copy button ----
  const span = (cls, s) => `<span class="t-${cls}">${esc(s)}</span>`;
  const paint = (src, re, pick) => {
    let out = '', last = 0, m;
    while ((m = re.exec(src))) {
      out += esc(src.slice(last, m.index)) + pick(m);
      last = m.index + m[0].length;
      if (!m[0].length) re.lastIndex++;
    }
    return out + esc(src.slice(last));
  };
  const langs = {
    json: s => paint(s, /("(?:\\.|[^"\\\n])*")(\s*:)?|\/\/.*$|\b(?:true|false|null)\b|-?\b\d+(?:\.\d+)?\b/gm, m =>
      m[1] ? (m[2] ? span('k', m[1]) + esc(m[2]) : span('s', m[1])) : m[0].startsWith('//') ? span('c', m[0]) : span('n', m[0])),
    js: s => paint(s, /(\/\/.*$|\/\*[\s\S]*?\*\/)|("(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'|`(?:\\.|[^`\\])*`)|\b(const|let|var|function|return|if|else|for|while|of|in|new|await|async|try|catch|finally|throw|typeof|null|undefined|true|false|this|switch|case|break|continue|default)\b|\b\d+(?:\.\d+)?\b/gm, m =>
      m[1] ? span('c', m[1]) : m[2] ? span('s', m[2]) : m[3] ? span('w', m[3]) : span('n', m[0])),
    sh: s => paint(s, /(^|\s)(#.*)$/gm, m => esc(m[1]) + span('c', m[2])),
  };
  $$('pre').forEach(pre => {
    const code = $('code', pre);
    const lang = code && (/\blang-(\w+)/.exec(code.className) || [])[1];
    if (code && langs[lang]) code.innerHTML = langs[lang](code.textContent);
    if (pre.classList.contains('tree') || pre.classList.contains('nocopy')) return;
    const wrap = document.createElement('div');
    wrap.className = 'codewrap';
    pre.replaceWith(wrap);
    const b = document.createElement('button');
    b.type = 'button'; b.className = 'copy'; b.textContent = 'Copy';
    b.addEventListener('click', async () => {
      try { await navigator.clipboard.writeText((code || pre).textContent.replace(/\n$/, '')); b.textContent = 'Copied'; b.classList.add('done'); }
      catch { b.textContent = 'Select and copy'; }
      setTimeout(() => { b.textContent = 'Copy'; b.classList.remove('done'); }, 1600);
    });
    wrap.append(b, pre);
  });
})();
