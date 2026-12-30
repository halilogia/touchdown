namespace Touchdown.Errands;

/// <summary>
/// Embedded DOM agent script injected into the WebView2 errand page.
/// Exposes <c>window.__tdErrand</c> with open Shadow DOM traversal and strict password-field skipping.
/// </summary>
internal static class ErrandPageScript
{
    public const string Source = """
(() => {
  'use strict';

  const MAX_CONTROLS = 150;
  const MAX_VISITED = 8000;
  const MAX_TEXT = 4000;
  const MAX_SHADOW_DEPTH = 12;

  const SKIP_TAGS = new Set(['script', 'style', 'template', 'noscript', 'head', 'meta', 'link', 'title', 'svg', 'math']);
  const INTERACTIVE_ROLES = new Set([
    'button', 'link', 'checkbox', 'radio', 'switch', 'tab', 'menuitem',
    'menuitemcheckbox', 'menuitemradio', 'option', 'combobox', 'textbox',
    'searchbox', 'spinbutton', 'treeitem'
  ]);

  const idOf = new WeakMap();
  const byId = new Map();
  const onceSecret = new WeakSet();
  let nextId = 1;

  function clean(text, max = 120) {
    return String(text || '').replace(/\s+/g, ' ').trim().slice(0, max);
  }

  function attr(el, name) {
    const v = el.getAttribute && el.getAttribute(name);
    return v == null ? '' : v;
  }

  function idFor(el) {
    let id = idOf.get(el);
    if (!id) {
      id = nextId++;
      idOf.set(el, id);
    }
    byId.set(id, new WeakRef(el));
    return id;
  }

  function resolve(id) {
    const num = Number(id);
    const ref = byId.get(num);
    const el = ref && ref.deref();
    if (!el || !el.isConnected) {
      throw new Error('Element ' + id + ' is no longer on the page.');
    }
    return el;
  }

  function isSecretField(el) {
    if (!el) return false;
    const tag = el.localName;
    if (tag !== 'input' && tag !== 'textarea') return false;
    if (onceSecret.has(el)) return true;
    const type = attr(el, 'type').toLowerCase();
    const ac = attr(el, 'autocomplete').toLowerCase();
    let secret = type === 'password'
      || /(^|\s)(current-password|new-password|one-time-code|cc-csc)(\s|$)/.test(ac);
    if (!secret) {
      const hint = (attr(el, 'name') + ' ' + attr(el, 'id') + ' ' + attr(el, 'aria-label') + ' ' + attr(el, 'placeholder')).toLowerCase();
      secret = /(^|[^a-z])(password|passwd|passcode|sifre|parola|cvv|cvc|otp)([^a-z]|$)/.test(hint);
    }
    if (secret) onceSecret.add(el);
    return secret;
  }

  function isDisabled(el) {
    if (el.disabled === true) return true;
    if (attr(el, 'aria-disabled') === 'true') return true;
    try { return el.matches && el.matches(':disabled'); } catch (_) { return false; }
  }

  function isVisible(el) {
    if (el.checkVisibility) {
      if (!el.checkVisibility({ opacityProperty: true, visibilityProperty: true })) return false;
    } else {
      const style = el.ownerDocument.defaultView.getComputedStyle(el);
      if (style.display === 'none' || style.visibility !== 'visible' || style.opacity === '0') return false;
    }
    const r = el.getBoundingClientRect();
    return r.width > 1 && r.height > 1;
  }

  function implicitRole(el) {
    const tag = el.localName;
    if (tag === 'a' || tag === 'area') return el.hasAttribute('href') ? 'link' : '';
    if (tag === 'button' || tag === 'summary') return 'button';
    if (tag === 'select') return 'combobox';
    if (tag === 'textarea') return 'textbox';
    if (tag === 'input') {
      const type = (el.type || 'text').toLowerCase();
      if (type === 'hidden' || type === 'password') return '';
      if (type === 'checkbox') return 'checkbox';
      if (type === 'radio') return 'radio';
      if (type === 'search') return 'searchbox';
      if (type === 'button' || type === 'submit' || type === 'reset' || type === 'image') return 'button';
      return 'textbox';
    }
    if (el.isContentEditable) return 'textbox';
    return '';
  }

  function roleOf(el) {
    const explicit = attr(el, 'role').trim().split(/\s+/)[0].toLowerCase();
    if (explicit && INTERACTIVE_ROLES.has(explicit)) return explicit;
    return implicitRole(el);
  }

  function labelFromIds(el, ids) {
    if (!ids) return '';
    const root = el.getRootNode && el.getRootNode();
    const parts = [];
    for (const part of ids.trim().split(/\s+/)) {
      const ref = (root && root.getElementById && root.getElementById(part)) || document.getElementById(part);
      if (ref) parts.push(clean(ref.innerText || ref.textContent || '', 80));
    }
    return clean(parts.join(' '), 120);
  }

  function labelOf(el) {
    const aria = clean(attr(el, 'aria-label'), 120);
    if (aria) return aria;
    const by = labelFromIds(el, attr(el, 'aria-labelledby'));
    if (by) return by;
    if (el.labels && el.labels.length > 0) {
      const txt = clean(Array.from(el.labels).map((l) => l.innerText || l.textContent || '').join(' '), 120);
      if (txt) return txt;
    }
    const tag = el.localName;
    if (tag === 'input') {
      const type = (el.type || 'text').toLowerCase();
      if (type === 'button' || type === 'submit' || type === 'reset') {
        const val = clean(el.value, 120);
        if (val) return val;
      }
      const ph = clean(attr(el, 'placeholder') || attr(el, 'title') || attr(el, 'name'), 120);
      if (ph) return ph;
    }
    if (tag === 'textarea' || tag === 'select') {
      const ph = clean(attr(el, 'placeholder') || attr(el, 'title') || attr(el, 'name'), 120);
      if (ph) return ph;
    }
    return clean(el.innerText || el.textContent || attr(el, 'title') || attr(el, 'alt') || '', 120);
  }

  function valueOf(el) {
    if (isSecretField(el)) return null;
    const tag = el.localName;
    if (tag === 'select') {
      const opt = el.selectedOptions && el.selectedOptions[0];
      return opt ? clean(opt.label || opt.text || opt.value, 80) : '';
    }
    if (tag === 'input') {
      const type = (el.type || 'text').toLowerCase();
      if (type === 'checkbox' || type === 'radio') return el.checked ? 'checked' : 'unchecked';
      if (type === 'button' || type === 'submit' || type === 'reset') return null;
      return clean(el.value, 120);
    }
    if (tag === 'textarea') return clean(el.value, 120);
    return null;
  }

  function snapshot() {
    const controls = [];
    let visited = 0;

    function walk(root, depth) {
      if (!root || visited >= MAX_VISITED || controls.length >= MAX_CONTROLS || depth > MAX_SHADOW_DEPTH) return;
      const children = root.children || [];
      for (let i = 0; i < children.length && visited < MAX_VISITED && controls.length < MAX_CONTROLS; i++) {
        const el = children[i];
        visited++;
        const tag = el.localName;
        if (!tag || SKIP_TAGS.has(tag)) continue;

        if (!isSecretField(el)) {
          const role = roleOf(el);
          if (role && isVisible(el)) {
            const label = labelOf(el);
            const val = valueOf(el);
            const href = tag === 'a' ? clean(el.getAttribute('href') || '', 200) : null;
            controls.push({
              id: idFor(el),
              role,
              label,
              tag,
              type: tag === 'input' ? (el.type || 'text').toLowerCase() : null,
              value: val,
              href: href || null,
              disabled: isDisabled(el)
            });
          }
        }

        if (el.shadowRoot) walk(el.shadowRoot, depth + 1);
        walk(el, depth);
      }
    }

    walk(document.body || document.documentElement, 0);
    const bodyText = document.body ? (document.body.innerText || '') : '';
    const text = bodyText.replace(/[ \t]+\n/g, '\n').replace(/\n{3,}/g, '\n\n').trim().slice(0, MAX_TEXT);

    return {
      url: location.href,
      title: document.title || '',
      text,
      controls
    };
  }

  function setNativeValue(el, value) {
    const proto = el.localName === 'textarea' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
    const desc = Object.getOwnPropertyDescriptor(proto, 'value');
    if (desc && desc.set) desc.set.call(el, value);
    else el.value = value;
  }

  function click(id) {
    const el = resolve(id);
    if (isSecretField(el)) return { ok: false, error: 'Refused to click a password field.' };
    if (isDisabled(el)) return { ok: false, error: 'Element is disabled.' };
    el.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'instant' });
    el.click();
    return { ok: true, label: labelOf(el) };
  }

  function type(id, text) {
    const el = resolve(id);
    if (isSecretField(el)) return { ok: false, error: 'Refused to type into a password field.' };
    if (isDisabled(el)) return { ok: false, error: 'Element is disabled.' };
    if (el.readOnly) return { ok: false, error: 'Element is read-only.' };
    const value = String(text == null ? '' : text);
    el.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'instant' });
    el.focus({ preventScroll: true });

    const tag = el.localName;
    if (tag === 'input' || tag === 'textarea') {
      setNativeValue(el, value);
      el.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: value }));
      el.dispatchEvent(new Event('change', { bubbles: true }));
      return { ok: true, length: String(el.value).length };
    }
    if (el.isContentEditable) {
      const sel = document.getSelection();
      const range = document.createRange();
      range.selectNodeContents(el);
      sel.removeAllRanges();
      sel.addRange(range);
      const ok = document.execCommand('insertText', false, value);
      if (!ok) return { ok: false, error: 'Rich editor did not accept text.' };
      return { ok: true, length: (el.innerText || '').length };
    }
    return { ok: false, error: 'Element is not editable.' };
  }

  function select(id, value) {
    const el = resolve(id);
    const sel = el.localName === 'select' ? el : el.querySelector('select');
    if (!sel) return { ok: false, error: 'Element is not a select dropdown.' };
    if (isDisabled(sel)) return { ok: false, error: 'Dropdown is disabled.' };
    const want = clean(value, 120).toLowerCase();
    const options = Array.from(sel.options || []);
    const match = options.find((o) => clean(o.label || o.text, 120).toLowerCase() === want)
      || options.find((o) => clean(o.value, 120).toLowerCase() === want)
      || options.find((o) => clean(o.label || o.text, 120).toLowerCase().includes(want));
    if (!match) return { ok: false, error: 'Option not found: ' + value };
    if (match.disabled) return { ok: false, error: 'Option is disabled.' };
    sel.focus({ preventScroll: true });
    sel.value = match.value;
    sel.dispatchEvent(new Event('input', { bubbles: true }));
    sel.dispatchEvent(new Event('change', { bubbles: true }));
    return { ok: true, selected: clean(match.label || match.text, 120) };
  }

  function scroll(dy) {
    const delta = Number(dy) || 0;
    const target = document.scrollingElement || document.documentElement;
    target.scrollBy({ left: 0, top: delta, behavior: 'instant' });
    return { ok: true, scrollY: target.scrollTop };
  }

  window.__tdErrand = { snapshot, click, type, select, scroll };
})();
""";
}
