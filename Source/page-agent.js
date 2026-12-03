(async (site, preset, action, prompt, conversation, attachment = null) => {
  const sleep = (ms) => new Promise(resolve => setTimeout(resolve, ms));
  // ---------- DOM-хелперы ----------

  function isVisible(el) {
    if (!el || !(el instanceof Element)) return false;
    if (el.getClientRects().length === 0) return false;
    const cs = getComputedStyle(el);
    return cs.visibility !== 'hidden' && cs.display !== 'none';
  }

  const isInert = (el) => !!el.closest('[inert]');
  const isEnabled = (el) => !el.disabled && el.getAttribute('aria-disabled') !== 'true';

  function queryFirst(root, selectors, pred = isVisible) {
    for (const sel of selectors) {
      let list;
      try { list = root.querySelectorAll(sel); } catch (e) { continue; }
      for (const el of list) if (pred(el)) return el;
    }
    return null;
  }

  async function waitFor(fn, timeout, interval = 40) {
    const t0 = performance.now();
    for (;;) {
      const v = fn();
      if (v) return v;
      if (performance.now() - t0 > timeout) return null;
      await sleep(interval);
    }
  }

  const editorSelector = 'textarea, [contenteditable]:not([contenteditable="false"])';
  const composerSelector = '[data-chatgpt-composer], [data-testid*="composer" i], [data-test-id*="composer" i], [data-composer], [data-work-composer], user-input, input-area-v2';
  const unrelatedEditor = 'nav, aside, [role="search"], [role="dialog"], [aria-modal="true"], [aria-hidden="true"], [data-message-author-role], [data-message-id], [data-turn="user"], [data-turn="assistant"]';
  const labeledSend = 'button[aria-label], button[title], [role="button"][aria-label]';
  const sendLabel = /^(?:send(?: (?:a )?(?:message|prompt|request))?|submit (?:message|prompt)|отправить(?: (?:сообщение|запрос))?|отправка сообщения)(?:\s*\([^)]*\))?$/i;
  const sendSelectors = site.send.filter(selector => !selector.endsWith('button[type="submit"]'));

  const editable = el => isVisible(el) && isEnabled(el) && !isInert(el) && !el.readOnly && !el.closest(unrelatedEditor) &&
    (el instanceof HTMLTextAreaElement || el.isContentEditable && el.matches('[contenteditable]'));
  const sendUsable = el => isVisible(el) && !isInert(el) && !el.closest(unrelatedEditor);

  function labeledSubmit(scope) {
    return queryFirst(scope, [labeledSend], el => sendUsable(el) &&
      [el.getAttribute('aria-label'), el.getAttribute('title')].some(label => label && sendLabel.test(label.trim())));
  }

  function composerScopes(editor) {
    const scopes = [];
    for (let node = editor.parentElement; node && node !== document.body && scopes.length < 8; node = node.parentElement) {
      if (node.querySelector(site.userMsg)) break;
      scopes.push(node);
    }
    return scopes;
  }

  function findInput() {
    const known = queryFirst(document, site.input, editable);
    if (known) return known;
    let best = null;
    let bestScore = 0;
    for (const field of document.querySelectorAll(editorSelector)) {
      if (!editable(field)) continue;
      const label = ['aria-label', 'placeholder', 'data-placeholder', 'aria-placeholder', 'data-testid', 'data-test-id', 'id']
        .map(attr => field.getAttribute(attr) || '').join(' ');
      if (/search|поиск|filter|фильтр|rename|переимен|comment|комментар/i.test(label)) continue;
      const named = /ask (?:anything|chatgpt|claude|gemini)|ask a question|message|prompt|composer|describe (?:the task|what you want)|опишите (?:задачу|что)|напишите|спросите|сообщени|запрос/i.test(label);
      const scopes = composerScopes(field);
      const composer = scopes.findIndex(scope => scope.matches(composerSelector));
      const send = scopes.findIndex(scope => queryFirst(scope, sendSelectors, sendUsable) || labeledSubmit(scope));
      const workPicker = site.id === 'chatgpt' && scopes.slice(0, 3).some(scope =>
        [...scope.querySelectorAll(editorSelector)].filter(editable).length === 1 && queryFirst(scope, site.picker, sendUsable));
      const score = (named ? 7 : 0) + (workPicker ? 8 : 0) +
        (composer < 0 ? 0 : 12 - composer) + (send < 0 ? 0 : 16 - send);
      if (score > bestScore) { best = field; bestScore = score; }
      else if (score === bestScore) best = null;
    }
    return best;
  }

  // Ищем элемент рядом с полем ввода, поднимаясь по предкам — так не зацепим одноимённые кнопки в ленте ответов
  function findNear(input, selectors, pred = isVisible) {
    let node = input;
    for (let i = 0; i < 10 && node; i++) {
      const el = queryFirst(node, selectors, pred);
      if (el) return el;
      node = node.parentElement;
    }
    return null;
  }

  function findSend(input) {
    for (const scope of composerScopes(input)) {
      const send = queryFirst(scope, sendSelectors, sendUsable) || labeledSubmit(scope);
      if (send) return send;
      if (scope.matches('form')) {
        const submit = queryFirst(scope, ['button[type="submit"], input[type="submit"]'], sendUsable);
        if (submit) return submit;
      }
    }
    if (site.input.some(selector => input.matches(selector))) return queryFirst(document, sendSelectors, sendUsable);
    return null;
  }

  function composerRegion(input) {
    const scopes = composerScopes(input);
    return scopes.find(scope => scope.matches('form') || scope.matches(composerSelector)) || scopes.at(-1) || input;
  }

  const isGenerating = () => !!queryFirst(document, site.stop);
  const textOf = (el) => (el.innerText || el.textContent || '').replace(/\s+/g, ' ').trim();

  // Нажатие «как мышью»: разные UI-библиотеки открывают меню на разных событиях
  function pointerOpts(el, extra) {
    const r = el.getBoundingClientRect();
    return {
      bubbles: true, cancelable: true, composed: true, button: 0, buttons: 1,
      pointerId: 1, pointerType: 'mouse', isPrimary: true,
      clientX: r.left + r.width / 2, clientY: r.top + r.height / 2, ...extra
    };
  }

  function press(el) {
    el.dispatchEvent(new PointerEvent('pointerover', pointerOpts(el, { buttons: 0 })));
    el.dispatchEvent(new MouseEvent('mouseover', pointerOpts(el, { buttons: 0 })));
    el.dispatchEvent(new PointerEvent('pointermove', pointerOpts(el, { buttons: 0 })));
    el.dispatchEvent(new PointerEvent('pointerdown', pointerOpts(el)));
    el.dispatchEvent(new MouseEvent('mousedown', pointerOpts(el)));
    el.dispatchEvent(new PointerEvent('pointerup', pointerOpts(el, { buttons: 0 })));
    el.dispatchEvent(new MouseEvent('mouseup', pointerOpts(el, { buttons: 0 })));
    el.click();
  }

  const KEY_CODES = { Escape: 27, Enter: 13, ArrowLeft: 37, ArrowUp: 38, ArrowRight: 39, ArrowDown: 40, Home: 36, End: 35 };
  function key(el, k) {
    const c = KEY_CODES[k] || 0;
    const o = { key: k, code: k, keyCode: c, which: c, bubbles: true, cancelable: true, composed: true };
    el.dispatchEvent(new KeyboardEvent('keydown', o));
    el.dispatchEvent(new KeyboardEvent('keyup', o));
  }

  // ---------- Текст ----------

  const squash = (s) => (s || '').replace(/\s+/g, '');
  const readText = (el) => (el instanceof HTMLTextAreaElement ? el.value : el.innerText);

  function containsText(el, text) {
    const have = squash(readText(el));
    const want = squash(text);
    if (!want) return have.length === 0;
    return have.includes(want.slice(0, 300)) && have.includes(want.slice(-150));
  }

  function selectAllIn(el) {
    el.focus();
    const range = document.createRange();
    range.selectNodeContents(el);
    const sel = window.getSelection();
    sel.removeAllRanges();
    sel.addRange(range);
  }

  async function setText(el, text) {
    if (el instanceof HTMLTextAreaElement) {
      // Как при наборе: execCommand даёт «настоящие» события ввода (на них реагируют Angular и React)
      el.focus();
      el.select();
      let ok = false;
      try { ok = document.execCommand('insertText', false, text); } catch (e) {}
      if (ok && el.value === text) return 'textarea-exec';
      const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set;
      setter.call(el, text);
      el.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: text }));
      el.dispatchEvent(new Event('change', { bubbles: true }));
      return 'textarea';
    }
    // 1) execCommand — самый «родной» для редакторов способ (ProseMirror)
    selectAllIn(el);
    let ok = false;
    try {
      ok = text ? document.execCommand('insertText', false, text) : document.execCommand('delete');
    } catch (e) { ok = false; }
    await sleep(0);
    if (ok && containsText(el, text)) return 'execCommand';
    // 2) Запасной вариант: прямая запись (редактор подхватит изменение через MutationObserver)
    el.innerText = text;
    el.dispatchEvent(new Event('input', { bubbles: true }));
    await sleep(0);
    return containsText(el, text) ? 'innerText' : null;
  }

  // ---------- Выбор модели (пресеты) ----------

  const MENU_SEL = [
    '[role="menu"]', '[role="listbox"]', '[role="dialog"]', '[data-radix-menu-content]',
    '[data-radix-popper-content-wrapper]', '[data-model-picker-view]'
  ].join(',');
  const ITEM_SEL = [
    '[role="menuitem"]', '[role="menuitemradio"]', '[role="menuitemcheckbox"]', '[role="option"]', '[role="radio"]',
    '[role="switch"]', 'button', '[role="button"]', 'label', 'li', 'a'
  ].join(',');

  const openMenus = () => [...document.querySelectorAll(MENU_SEL)].filter(isVisible);
  const PICK_ITEMS = '[role^="menuitem"], [role="option"], [role="radio"], [role="slider"]';
  // Открытые меню с пунктами (в отличие от случайных диалогов на странице)
  const pickerMenus = () => openMenus().filter((m) => m.matches('[role="menu"], [role="listbox"]') || m.querySelector(PICK_ITEMS) ||
    (site.id === 'claude' && m.querySelector('button, [role="button"], [role="combobox"]')));
  const pickerOpen = () => pickerMenus().length > 0;

  // Пункт меню, текст которого подходит под один из шаблонов (шаблоны пробуются по порядку).
  // Среди подходящих берём самый «глубокий» и с самым коротким текстом: «GPT-5.5», а не «GPT-5.5 Pro …»
  function findItem(patterns, { allowInert = false, roots = pickerMenus() } = {}) {
    for (const re of [].concat(patterns)) {
      const found = [];
      const seen = new Set();
      for (const root of roots) {
        for (const el of root.querySelectorAll(ITEM_SEL)) {
          if (seen.has(el)) continue; // меню могут быть вложены друг в друга
          seen.add(el);
          if (!isVisible(el) || (!allowInert && isInert(el))) continue;
          if (el.disabled || el.getAttribute('aria-disabled') === 'true') continue;
          const t = textOf(el);
          const al = el.getAttribute('aria-label') || '';
          if ((t && re.test(t)) || (al && re.test(al))) found.push({ el, t: t || al });
        }
      }
      const deepest = found.filter((f) => !found.some((g) => g !== f && f.el.contains(g.el)));
      deepest.sort((a, b) => a.t.length - b.t.length);
      if (deepest.length) return deepest[0].el;
    }
    return null;
  }

  function isChecked(el) {
    const probe = [el, el.querySelector('[aria-checked], [aria-selected], [data-state]')].filter(Boolean);
    return probe.some((x) => x.getAttribute('aria-checked') === 'true' || x.getAttribute('aria-selected') === 'true' ||
      x.getAttribute('data-state') === 'checked' || x.getAttribute('data-active') === 'true' ||
      x.getAttribute('data-model-selected') === 'true' || x.classList.contains('is-selected'));
  }

  // ----- Кнопка и меню -----

  function findPicker() {
    const input = findInput();
    if (site.id === 'chatgpt' && input) {
      const local = queryFirst(composerRegion(input), ['button[data-composer-navigation-target="reasoning"]', 'button[data-codex-intelligence-trigger]']);
      if (local) return local;
    }
    if (site.id === 'gemini') {
      const labeled = queryFirst(document, [
        'button[aria-label^="Выбор режима" i]', 'button[aria-label^="Mode selector" i]',
        'button[aria-label*="currently selected" i][aria-haspopup]'
      ]);
      if (labeled) return labeled;
    }
    const byText = (el) => isVisible(el) && [textOf(el), el.getAttribute('aria-label') || ''].some(value => site.pickerText.test(value));
    return queryFirst(document, site.picker) ||
      (site.pickerText && input && findNear(input, ['button[aria-haspopup]', 'button'], byText)) ||
      (site.pickerText && queryFirst(document, ['button[aria-haspopup]'], byText));
  }

  // Кнопка может быть обёрткой с вложенным <button>
  const innerButton = (t) => (t.matches('button') ? t : t.querySelector('button, [role="button"]') || t);
  const triggerDisabled = (t) => [t, innerButton(t)].some((x) => x.disabled || x.getAttribute('aria-disabled') === 'true');

  async function openPicker(trigger) {
    if (pickerOpen()) return true;
    // Пока модель отвечает, сайт может заблокировать выбор модели — ждём до 30 секунд
    if (triggerDisabled(trigger) || isGenerating()) {
      await waitFor(() => !triggerDisabled(findPicker() || trigger) && !isGenerating(), 30000, 250);
      trigger = findPicker() || trigger;
    }
    const inner = innerButton(trigger);
    const attempts = [
      ['нажатие', () => press(inner)],
      ['click', () => inner.click()],
      ['Enter', () => { inner.focus(); key(inner, 'Enter'); }],
      ['обёртка', () => press(trigger)]
    ];
    for (const [, run] of attempts) {
      run();
      if (await waitFor(pickerOpen, 900, 40)) {
        return true;
      }
    }
    if (triggerDisabled(trigger)) fail('выбор модели заблокирован — дождитесь окончания ответа');
    return false;
  }

  // Закрыть меню. Разные библиотеки закрывают меню по-разному, поэтому пробуем по очереди:
  // Esc на меню и фокусе (с keyCode — его ждёт Angular Material), клик по подложке, «клик мимо», повторное нажатие кнопки
  async function closeMenus(trigger) {
    for (let i = 0; i < 4 && pickerOpen(); i++) {
      const menus = pickerMenus();
      if (i === 0) {
        const focusItem = menus[0] && menus[0].querySelector(PICK_ITEMS);
        for (const t of [document.activeElement, focusItem, ...menus, document.body]) if (t) key(t, 'Escape');
      } else if (i === 1) {
        const backdrop = [...document.querySelectorAll('.cdk-overlay-backdrop')].find(isVisible);
        if (backdrop) press(backdrop);
        else for (const t of ['pointerdown', 'mousedown', 'pointerup', 'mouseup']) {
          document.documentElement.dispatchEvent(new (t.startsWith('pointer') ? PointerEvent : MouseEvent)(t, { bubbles: true, cancelable: true, button: 0, pointerType: 'mouse', clientX: 1, clientY: 1 }));
        }
      } else if (trigger && trigger.isConnected) {
        press(trigger);
      }
      await sleep(160);
    }
    const closed = !pickerOpen();
    return closed;
  }

  async function pickAndWait(item) {
    if (isChecked(item)) return;
    press(item);
    await sleep(250);
  }

  // ----- ChatGPT: уровень рассуждений («Мощность») -----
  // Текущий уровень ChatGPT пишет в атрибут кнопки: data-selected-reasoning-effort="low|medium|high".
  // Сдвигаем ползунок на одно деление (клавишами на ползунке, клавишами на строке меню или кликом по дорожке —
  // что сработает) и смотрим на этот атрибут.
  const AVOID_TICK = /\bpro\b|upgrade|обнов|подписк|locked|заблок/i;
  let sliderMethod = null;

  // Текущий уровень: атрибут кнопки модели (если есть) и подписи — aria-valuetext ползунка,
  // объявление для экранного диктора («Высокий, 3 из 3…») и текст кнопки
  function chatgptEffort() {
    const t = findPicker();
    const sl = findEffortSlider();
    const texts = [];
    if (sl) {
      texts.push(sl.getAttribute('aria-valuetext') || '');
      const row = sl.closest('[data-reasoning-slider], [aria-describedby]');
      const ids = ((row && row.getAttribute('aria-describedby')) || '').split(/\s+/).filter(Boolean);
      for (const id of ids) { const el = document.getElementById(id); if (el) texts.push(textOf(el)); }
    }
    if (t) texts.push(textOf(t));
    return {
      id: ((t && t.getAttribute('data-selected-reasoning-effort')) || '').toLowerCase().replace(/^extra[-_ ]high$/, 'xhigh'),
      texts: texts.map((x) => x.trim()).filter(Boolean),
      // «Максимальное, 5 из 5. Используйте клавиши…» → «Максимальное»
      get text() { return (this.texts[0] || this.id).split(/[,.]/)[0].trim(); }
    };
  }

  const SLIDER_SEL = ['[data-reasoning-slider] [role="slider"]', '[data-model-picker-power-slider] [role="slider"]', '[role="slider"]'];

  // Ползунок ищем в открытом меню, а во вкладке «Работа» — ещё и рядом с полем ввода
  function findEffortSlider() {
    for (const root of pickerMenus()) {
      const sl = root.querySelector(SLIDER_SEL.join(', '));
      if (sl && !isInert(sl)) return sl;
    }
    const input = findInput();
    return input ? findNear(input, SLIDER_SEL, (el) => el.getClientRects().length > 0 && !isInert(el)) : null;
  }

  function sliderTrack(thumb) {
    // Корень ползунка — ближайший предок заметно шире самого бегунка
    const w = thumb.getBoundingClientRect().width || 10;
    let el = thumb.parentElement;
    while (el && el.getBoundingClientRect().width < w * 3) el = el.parentElement;
    return el || thumb.parentElement;
  }

  async function nudgeSlider(dir) {
    const thumb = findEffortSlider();
    if (!thumb) return false;
    const val = () => { const t = findEffortSlider(); return t ? parseFloat(t.getAttribute('aria-valuenow')) : NaN; };
    const before = val();
    const beforeId = chatgptEffort().id;
    const min = parseFloat(thumb.getAttribute('aria-valuemin')) || 0;
    const max = parseFloat(thumb.getAttribute('aria-valuemax'));
    const k = dir > 0 ? 'ArrowRight' : 'ArrowLeft';
    const methods = {
      thumb: () => { thumb.focus(); key(thumb, k); },
      row: () => {
        const row = thumb.closest('[data-reasoning-slider], [role="menuitem"]') || thumb.parentElement;
        row.focus();
        key(row, k);
      },
      pointer: () => {
        const track = sliderTrack(thumb);
        const r = track.getBoundingClientRect();
        const target = Math.min(max, Math.max(min, before + dir));
        const frac = max > min ? (target - min) / (max - min) : 0;
        const x = r.left + 3 + frac * (r.width - 6);
        const y = r.top + r.height / 2;
        const el = document.elementFromPoint(x, y);
        const tgt = el && track.contains(el) ? el : track;
        const o = { bubbles: true, cancelable: true, composed: true, button: 0, buttons: 1, pointerId: 1, pointerType: 'mouse', isPrimary: true, clientX: x, clientY: y };
        tgt.dispatchEvent(new PointerEvent('pointerdown', o));
        tgt.dispatchEvent(new PointerEvent('pointerup', { ...o, buttons: 0 }));
      }
    };
    const order = sliderMethod ? [sliderMethod, ...Object.keys(methods).filter((m) => m !== sliderMethod)] : Object.keys(methods);
    for (const m of order) {
      try { methods[m](); } catch { continue; }
      await sleep(180);
      if (val() !== before || chatgptEffort().id !== beforeId) {
        sliderMethod = m;
        return true;
      }
    }
    return false;
  }

  // Порядок уровней ChatGPT (слева направо на ползунке) и распознавание уровня по подписи
  const EFFORT_ORDER = ['none', 'minimal', 'low', 'medium', 'high', 'xhigh', 'max', 'ultra'];
  function effortIdOf(e) {
    if (e.id && EFFORT_ORDER.includes(e.id)) return e.id;
    const t = (e.texts[0] || '').toLowerCase();
    const map = [[/^(очень высок|сверхвысок|extra[\s-]+high|xhigh)/, 'xhigh'], [/^(ничего|none)/, 'none'], [/^(минимальн|minimal)/, 'minimal'],
      [/^(л[её]гк|light|low|низк)/, 'low'], [/^(средн|medium)/, 'medium'], [/^(высок|high)/, 'high'],
      [/^(max|макс)/, 'max'], [/^(ultra|ультра)/, 'ultra']];
    const hit = map.find(([re]) => re.test(t));
    return hit ? hit[1] : '';
  }

  async function setChatGptEffort(p) {
    const thumb = findEffortSlider();
    const min = Number(thumb.getAttribute('aria-valuemin'));
    const max = Number(thumb.getAttribute('aria-valuemax'));
    const current = () => effortIdOf(chatgptEffort());
    const value = () => Number(findEffortSlider()?.getAttribute('aria-valuenow'));
    if (current() === p.effortId) return;
    const from = EFFORT_ORDER.indexOf(current());
    const to = EFFORT_ORDER.indexOf(p.effortId);
    const directions = from > to ? [-1, 1] : [1, -1];
    for (const direction of directions) {
      for (let i = 0; i < EFFORT_ORDER.length; i++) {
        if ((direction > 0 && value() >= max) || (direction < 0 && value() <= min)) break;
        if (!(await nudgeSlider(direction))) break;
        if (chatgptEffort().texts.some(text => AVOID_TICK.test(text))) {
          await nudgeSlider(-direction);
          break;
        }
        if (current() === p.effortId) return;
      }
    }
    fail('Нужный уровень рассуждения ChatGPT недоступен.');
  }

  const fail = (message, code) => {
    const error = new Error(message);
    error.code = code;
    throw error;
  };

  const VIEW_TOGGLE = [/select model|choose model|выбрать модель|выбор модели|все модели|all models|^models?$|^модели$/i];
  const findViewToggle = () =>
    pickerMenus().map((m) => m.querySelector('[data-model-picker-view-toggle]')).find((el) => el && isVisible(el) && !isInert(el)) ||
    findItem(VIEW_TOGGLE);

  // ----- ChatGPT: вкладка «Работа» (Work) -----
  const isActiveTab = (el) => ['aria-selected', 'aria-pressed', 'aria-checked'].some((a) => el.getAttribute(a) === 'true') ||
    el.getAttribute('aria-current') === 'page' || /^(active|on|checked|selected)$/.test(el.getAttribute('data-state') || '');

  // Вкладки ChatGPT «Чат» и «Работа»
  function findModeTab(mode) {
    const re = mode === 'work' ? site.workTab : site.chatTab;
    if (!re) return null;
    const ok = (el) => isVisible(el) && !isInert(el) && isEnabled(el) &&
      [textOf(el), el.getAttribute('aria-label'), el.getAttribute('title')].some(value => value && re.test(value.trim()));
    // Сначала — настоящие вкладки и переключатели, потом обычные кнопки и ссылки
    return [...document.querySelectorAll('[role="tab"], [role="radio"], [role="tablist"] button, [role="radiogroup"] button')].find(ok) ||
      [...document.querySelectorAll('button[aria-pressed], button, a[href^="/work"], a[href="/w"], [role="menuitemradio"]')].find(ok) || null;
  }

  async function ensureMode(mode) {
    const tab = findModeTab(mode);
    if (!tab) return false;
    if (isActiveTab(tab)) return true;
    press(tab);
    await waitFor(() => { const t2 = findModeTab(mode); return t2 && isActiveTab(t2); }, 1300, 50);
  }

  // Уровень рассуждений, если он выбирается не ползунком, а пунктом меню или отдельной кнопкой
  async function chatgptEffortViaMenu(p) {
    const wants = [].concat(p.effort || []);
    const byId = p.effortId && inMenus(`[data-effort-id="${p.effortId}"], [data-reasoning-effort="${p.effortId}"]`);
    let item = byId || findItem(wants);
    if (!item) {
      const input = findInput();
      const btn = input && findNear(input, ['button'], (b) => isVisible(b) &&
        /effort|усили|мощност|reasoning|рассужд/i.test((b.getAttribute('aria-label') || '') + ' ' + textOf(b)));
      if (!btn) fail('Переключатель уровня рассуждения ChatGPT не найден.');
      await closeMenus();
      press(btn);
      item = await waitFor(() => findItem(wants), 1200, 40);
    }
    if (!item) fail('Уровень рассуждения ChatGPT отсутствует в меню.');
    await pickAndWait(item);
    const selected = await waitFor(() => {
      const current = inMenus(`[data-effort-id="${p.effortId}"], [data-reasoning-effort="${p.effortId}"]`) || findItem(wants);
      return effortIdOf(chatgptEffort()) === p.effortId || isChecked(item) || (current && isChecked(current));
    }, 1500, 60);
    if (!selected) fail('Выбор уровня рассуждения ChatGPT не подтверждён.');
  }

  function selectedChatGptModel(p) {
    const button = findPicker();
    if (!button) return false;
    const selectedId = (button.getAttribute('data-selected-model') || button.getAttribute('data-model-id') || '').trim();
    const label = (button.getAttribute('aria-label') || '').replace(/^(?:(?:select|choose)\s+(?:chatgpt\s+)?model|(?:текущая\s+)?модель(?:\s+chatgpt)?|выбрать модель|выбор модели)[\s:—–-]+/i, '');
    return [textOf(button), label, selectedId.replace(/^gpt-/, '').replaceAll('-', ' ')].some(value => p.model.some(re => re.test(value)));
  }

  async function presetChatGPT(p) {
    if (!conversation && !selectedChatGptModel(p) && !queryFirst(document, ['button[data-codex-intelligence-trigger]']))
      await ensureMode('work');
    const trigger = await waitFor(findPicker, 4000, 80);
    if (!trigger) fail('Кнопка выбора модели не найдена. Для Astra и Sol откройте «Работу».');
    if (selectedChatGptModel(p) && effortIdOf(chatgptEffort()) === p.effortId) return;
    if (!(await openPicker(trigger))) fail('меню моделей не открылось');

    let radio = selectedChatGptModel(p) ? null : findItem(p.model, { allowInert: true });
    if (!radio && !selectedChatGptModel(p)) {
      const toggle = findViewToggle();
      if (toggle) {
        press(toggle);
        radio = await waitFor(() => findItem(p.model, { allowInert: true }), 1500, 40);
      }
    }
    if (!radio && !selectedChatGptModel(p)) fail('Модель из пресета не найдена в меню ChatGPT.');
    if (radio && !isChecked(radio)) {
      if (isInert(radio)) {
        // Модели — на втором экране меню: переключаемся на него
        const toggle = findViewToggle();
        if (toggle) press(toggle);
        radio = await waitFor(() => findItem(p.model), 1500, 40);
        if (!radio) fail('Список моделей не открылся.');
      }
      await pickAndWait(radio);
      if (!(await waitFor(() => {
        const selected = findItem(p.model, {allowInert: true});
        return (selected && isChecked(selected)) || selectedChatGptModel(p);
      }, 1600, 60))) fail('Выбор модели ChatGPT не подтверждён.');
    }

    let thumb = findEffortSlider();
    if (!thumb && effortIdOf(chatgptEffort()) !== p.effortId) {
      if (!pickerOpen()) await openPicker(findPicker() || trigger);
      thumb = await waitFor(findEffortSlider, 800, 40);
      if (!thumb) {
        const back = findItem([/^(back|назад)$/i]) || findViewToggle();
        if (back) { press(back); thumb = await waitFor(findEffortSlider, 900, 40); }
      }
      if (!thumb) await chatgptEffortViaMenu(p);
    }
    if (thumb) await setChatGptEffort(p);
    await closeMenus(findPicker() || trigger);
  }

  const inMenus = (sel) => {
    for (const m of pickerMenus()) {
      const el = [...m.querySelectorAll(sel)].find((x) => isVisible(x) && !isInert(x));
      if (el) return el;
    }
    return null;
  };

  // Подменю открываются по-разному: наведением (с задержкой), кликом или стрелкой вправо — пробуем по очереди
  async function openSubmenu(trigger, findInside) {
    const attempts = [
      ['наведение', () => {
        for (const t of ['pointerover', 'pointerenter', 'mouseover', 'mouseenter', 'pointermove', 'mousemove']) {
          const Ctor = t.startsWith('pointer') ? PointerEvent : MouseEvent;
          trigger.dispatchEvent(new Ctor(t, { ...pointerOpts(trigger, { buttons: 0 }), bubbles: !t.endsWith('enter') }));
        }
      }],
      ['клик', () => press(trigger)],
      ['стрелка вправо', () => { trigger.focus(); key(trigger, 'ArrowRight'); }],
      ['Enter', () => { trigger.focus(); key(trigger, 'Enter'); }]
    ];
    for (const [, run] of attempts) {
      if (!trigger.isConnected) break;
      run();
      const found = await waitFor(findInside, 700, 40);
      if (found) return found;
    }
    return null;
  }

  const CLAUDE_EFFORT_ROW = /^(?:(?:thinking|reasoning)\s+)?effort\b|^(усили|уровень (рассужд|усили)|рассуждени|интенсивност)/i;

  function claudeEffortId(label) {
    const value = (label || '').replace(/\s+/g, ' ').trim().toLowerCase();
    const levels = [
      [/^(extra[ -]+high|xhigh|очень высок[а-яё]*|сверхвысок[а-яё]*)(?=$|[\s,(:·])/i, 'xhigh'],
      [/^(max(?:imum)?|макс(?:имальн[а-яё]*)?)(?=$|[\s,(:·])/i, 'max'],
      [/^(high|высок[а-яё]*)(?=$|[\s,(:·])/i, 'high'],
      [/^(medium|средн[а-яё]*)(?=$|[\s,(:·])/i, 'medium'],
      [/^(low|низк[а-яё]*)(?=$|[\s,(:·])/i, 'low']
    ];
    return (levels.find(([re]) => re.test(value)) || [null, ''])[1];
  }

  const claudeMenus = () => openMenus();
  const claudeSelected = (el) => isChecked(el) || ['on', 'selected'].includes(el.getAttribute('data-state')) ||
    el.getAttribute('data-selected') === 'true';

  function claudeModelMatches(p) {
    const trigger = findPicker();
    return !!trigger && [].concat(p.model).some((re) =>
      re.test(textOf(trigger)) || re.test(trigger.getAttribute('aria-label') || ''));
  }

  function claudeCurrentEffort() {
    const trigger = findPicker();
    if (trigger) {
      for (const attr of ['data-selected-reasoning-effort', 'data-selected-effort', 'data-effort']) {
        const id = claudeEffortId(trigger.getAttribute(attr));
        if (id) return id;
      }
      // Например: «Claude Opus 5.5 · High». Название модели не содержит уровня.
      const label = textOf(trigger) + ' ' + (trigger.getAttribute('aria-label') || '');
      const tail = label.replace(/^(?:claude\s+)?(?:opus|sonnet|haiku)\s*[\d.,]+\s*[·,–—-]?\s*/i, '');
      const id = claudeEffortId(tail);
      if (id) return id;
    }
    for (const root of claudeMenus()) {
      for (const el of root.querySelectorAll(ITEM_SEL)) {
        if (!isVisible(el) || isInert(el)) continue;
        const label = textOf(el) || el.getAttribute('aria-label') || '';
        if (CLAUDE_EFFORT_ROW.test(label)) {
          const value = label.replace(/^(?:(?:thinking|reasoning)\s+)?effort\s*[:·-]?\s*|^(?:уровень (?:рассуждений|рассуждения|усилий)|усили[ея]|рассуждения|интенсивность)\s*[:·-]?\s*/i, '');
          const id = claudeEffortId(value);
          if (id) return id;
        }
        if (claudeSelected(el)) {
          const id = claudeEffortId(el.getAttribute('data-effort-id') || el.getAttribute('data-reasoning-effort') || label);
          if (id) return id;
        }
      }
      for (const slider of root.querySelectorAll('[role="slider"]')) {
        const id = claudeEffortId(slider.getAttribute('aria-valuetext'));
        if (id) return id;
      }
    }
    return '';
  }

  function findClaudeLevel(p) {
    const explicit = inMenus(`[data-effort-id="${p.effortId}"], [data-reasoning-effort="${p.effortId}"]`);
    if (explicit && isEnabled(explicit)) return explicit;
    const candidates = claudeMenus().flatMap((root) => [...root.querySelectorAll(ITEM_SEL)])
      .filter((el) => isVisible(el) && !isInert(el) && isEnabled(el) &&
        !el.hasAttribute('data-model-id') &&
        [textOf(el), el.getAttribute('aria-label') || ''].some((label) => claudeEffortId(label) === p.effortId));
    // Ищем сам пункт, а не обёртку, в которой перечислены все уровни.
    return candidates.find((el) => !candidates.some((other) => other !== el && el.contains(other))) || null;
  }

  async function setClaudeEffort(p) {
    if (claudeCurrentEffort() === p.effortId) return;
    let level = findClaudeLevel(p);
    if (!level) {
      const row = findItem([CLAUDE_EFFORT_ROW], { roots: claudeMenus() });
      if (row) {
        level = await openSubmenu(row, () => findClaudeLevel(p) ||
          claudeMenus().map((m) => m.querySelector('[role="slider"]')).find((el) => el && isVisible(el)));
      }
    }
    if (!level) fail('Claude: уровень ' + p.effortId + ' не найден в меню Effort');
    if (level.getAttribute('role') === 'slider') {
      // Не угадываем числовую шкалу: останавливаемся только по подписи уровня.
      key(level, 'Home');
      for (let i = 0; i < 8 && claudeCurrentEffort() !== p.effortId; i++) {
        key(level, 'ArrowRight');
        await sleep(100);
      }
    } else {
      await pickAndWait(level);
    }
    let verified = await waitFor(() => claudeCurrentEffort() === p.effortId, 1200, 60);
    if (!verified) {
      // Claude может закрыть подменю. Открываем модель заново и читаем строку Effort.
      await closeMenus(findPicker());
      if (await openPicker(findPicker())) verified = await waitFor(() => claudeCurrentEffort() === p.effortId, 1500, 60);
    }
    if (!verified) fail('Claude: выбор ' + p.effortId + ' не подтверждён (сейчас: ' + (claudeCurrentEffort() || 'неизвестно') + ')');
  }

  async function presetClaude(p) {
    const trigger = await waitFor(findPicker, 4000, 80);
    if (!trigger) fail('Claude: кнопка выбора модели не найдена');
    if (!(await openPicker(trigger))) fail('Claude: меню моделей не открылось');

    // Повторный выбор той же модели в некоторых версиях Claude сбрасывает effort.
    if (!claudeModelMatches(p)) {
      const findModel = () => (p.modelId && inMenus(`[data-model-id="${p.modelId}"]`)) ||
        findItem(p.model, { roots: claudeMenus() });
      let item = findModel();
      if (!item) {
        const more = findItem([/^(more models|other models|другие модели|ещ[её] модели|больше моделей)/i], { roots: claudeMenus() });
        if (more) item = await openSubmenu(more, findModel);
      }
      if (!item) fail('Claude: Opus 5.5 не найден в меню');
      await pickAndWait(item);
      if (!(await waitFor(() => claudeModelMatches(p), 2500, 60))) fail('Claude: выбор Opus 5.5 не подтверждён');
    }
    if (p.effortId) {
      if (!pickerOpen() && !(await openPicker(findPicker() || trigger))) fail('Claude: меню Effort не открылось');
      await setClaudeEffort(p);
    }
    await closeMenus(findPicker() || trigger);
  }


  const model = (name) => new RegExp('^(?:GPT[-\\s]?)?' + name.replaceAll('.', '\\.') + '\\b', 'i');
  const levels = {
    medium: /^(medium|средн)/i,
    high: /^(high|высок)/i,
    xhigh: /^(xhigh|extra[ -]+high|очень высок|сверхвысок)/i
  };

  const geminiFamilyLabel = /\b(neon|hydrogen|carbon)\b/i;
  const geminiThinkingLabel = /^(?:thinking(?: level)?|reasoning(?: level)?|уровень (?:мышления|рассуждений)|размышления|мышление)/i;
  const controlLabels = el => el ? [textOf(el), el.getAttribute('aria-label') || ''] : [];
  const geminiFamily = el => controlLabels(el).map(value => value.match(geminiFamilyLabel)?.[1].toLowerCase()).find(Boolean);
  function geminiLevel(el) {
    if (!el) return null;
    const known = (el.getAttribute('data-thinking-level') || el.getAttribute('data-effort-id') || '').toLowerCase();
    if (levels[known]) return known;
    for (const value of controlLabels(el)) {
      const family = value.match(geminiFamilyLabel);
      const tail = (family ? value.slice(family.index + family[0].length) : value)
        .replace(/^[\s·:,–-]+/, '').replace(geminiThinkingLabel, '').replace(/^[\s·:,–-]+/, '');
      const level = Object.keys(levels).find(key => levels[key].test(tail));
      if (level) return level;
    }
    return null;
  }

  function geminiThinkingControl() {
    const input = findInput();
    const picker = findPicker();
    return input && queryFirst(composerRegion(input), site.thinking, el => isVisible(el) && isEnabled(el) && el !== picker);
  }

  function geminiSelection(family = geminiFamily(findPicker()), level = geminiLevel(findPicker()) || geminiLevel(geminiThinkingControl())) {
    if (!family) return null;
    const name = family[0].toUpperCase() + family.slice(1);
    const label = level === 'xhigh' ? 'XHigh' : level && level[0].toUpperCase() + level.slice(1);
    return { model: 'Gemini 4 ' + name, level, label: label ? name + ' · ' + label : name };
  }

  async function presetGemini(p) {
    const requested = p.model.match(geminiFamilyLabel)?.[1].toLowerCase() || 'neon';
    const choiceFor = family => new RegExp('\\b' + family + '\\b', 'i');
    const selectedLevel = control => geminiLevel(control) === p.level;
    const getPopup = () => pickerMenus();
    let trigger = await waitFor(findPicker, 5000, 75);
    if (!trigger) fail('Не найдена кнопка выбора модели Gemini. Проверьте вход и подписку.');
    if (geminiFamily(trigger) !== requested) {
      if (!(await openPicker(trigger))) fail('Меню моделей Gemini не открылось.');
      let family = requested;
      let item = await waitFor(() => findItem(choiceFor(family)), 1400, 60);
      if (!item && requested === 'neon') {
        family = 'hydrogen';
        item = geminiFamily(findPicker()) === family ? null : findItem(choiceFor(family));
      }
      if (geminiFamily(findPicker()) !== family) {
        if (!item) fail('Модель ' + p.model + ' недоступна в меню Gemini.');
        press(item);
        if (!(await waitFor(() => geminiFamily(findPicker()) === family, 2200, 60)))
          fail('Gemini не подтвердила выбор модели.');
      }
    }
    trigger = findPicker() || trigger;
    const family = geminiFamily(trigger);
    const selection = () => geminiSelection(family, p.level);
    if (!levels[p.level]) return geminiSelection();
    if (selectedLevel(trigger)) return selection();
    const separate = geminiThinkingControl();
    if (selectedLevel(separate)) return selection();
    if (separate) {
      await closeMenus(trigger);
      press(separate);
      await waitFor(pickerOpen, 900, 60);
    } else if (!pickerOpen()) await openPicker(trigger);
    const findLevel = () => findItem(levels[p.level], {roots: getPopup()});
    let choice = findLevel();
    if (!choice) {
      const row = findItem(geminiThinkingLabel);
      if (row) {
        if (selectedLevel(row)) return selection();
        choice = await openSubmenu(row, findLevel);
      }
    }
    if (!choice) {
      if (family === 'hydrogen') return geminiSelection();
      fail('Уровень размышления Gemini недоступен в меню.');
    }
    if (!isChecked(choice)) press(choice);
    const confirmed = await waitFor(() => {
      const current = findLevel();
      return selectedLevel(findPicker()) || selectedLevel(geminiThinkingControl()) ||
        (current && isChecked(current)) || selectedLevel(findItem(geminiThinkingLabel));
    }, 1400, 60);
    if (!confirmed) {
      const current = geminiThinkingControl();
      if (!pickerOpen() && current) press(current);
      else if (!pickerOpen()) await openPicker(findPicker() || trigger);
      if (!(await waitFor(() => {
        const option = findLevel();
        return (option && isChecked(option)) || selectedLevel(findItem(geminiThinkingLabel));
      }, 1000, 60))) fail('Gemini не подтвердила нужный уровень размышления.');
    }
    return selection();
  }

  async function apply() {
    const p = {effortId: preset.level, effort: levels[preset.level]};
    if (site.id === 'chatgpt') return presetChatGPT({...p, work: true, model: [model(preset.model.replace('GPT-', ''))]});
    if (site.id === 'claude') return presetClaude({...p, modelId: 'claude-opus-5-5', model: [/^(?:claude\s+)?opus\s*5[.,]5(?!\d)/i]});
    return presetGemini(preset);
  }

  function currentSelection() {
    if (site.id === 'gemini') return geminiSelection();
    let name, level;
    if (site.id === 'chatgpt') {
      name = ['6.2 Sol', '6.2 Astra'].find(value => selectedChatGptModel({ model: [model(value)] }));
      level = effortIdOf(chatgptEffort());
    } else if (claudeModelMatches({ model: [/^(?:claude\s+)?opus\s*5[.,]5(?!\d)/i] })) {
      name = 'Opus 5.5';
      level = claudeCurrentEffort();
    }
    if (!name || !levels[level]) return null;
    const label = level === 'xhigh' ? 'XHigh' : level[0].toUpperCase() + level.slice(1);
    return { model: site.id === 'chatgpt' ? 'GPT-' + name : name, level, label: name.replace(/^6\.2 /, '') + ' · ' + label };
  }

  const imageExtensions = /\.(apng|avif|bmp|gif|heic|heif|ico|jpe?g|png|svg|tiff?|webp)$/i;
  const uploadLabel = /^(?:upload(?: (?:a |local )?files?| from (?:device|computer))?|add (?:files?|photos?(?: (?:and|&) files?)?|files? or photos?)|choose files?|загрузить(?: (?:файлы?|с устройства|с компьютера))?|добавить (?:файлы?|фото(?: и файлы)?)|прикрепить (?:файлы?|фото)|выбрать файлы?)(?:\s|$)/i;
  const attachLabel = /^(?:add|attach|upload|прикреп|добав|загруз).*(?:file|image|photo|attachment|файл|изображ|фото)|^(?:attachments|вложения|upload & tools|open upload file menu)$/i;
  const directAttach = [
    'button[data-testid="composer-plus-btn"]', 'button[data-testid="attach-button"]',
    'button[data-test-id="upload-card-button"]', 'button[data-test-id="upload-file-button"]'
  ];

  function attachmentRegion(input) {
    let region = input.closest('form, fieldset, user-input, input-area-v2, [data-testid="composer"]') || composerRegion(input);
    for (let i = 0; i < 3; i++) {
      const parent = region.parentElement;
      if (!parent || parent === document.body || parent.querySelector(site.userMsg)) break;
      region = parent;
    }
    return region;
  }

  function supportsFile(input, name) {
    const accept = input.accept.toLowerCase().split(',').map(part => part.trim()).filter(Boolean);
    const extension = name.toLowerCase().match(/\.[^.]+$/)?.[0] || '';
    const mimeEnd = { '.jpg': 'jpeg', '.svg': 'svg+xml', '.tif': 'tiff', '.txt': 'plain', '.md': 'markdown' };
    const sub = mimeEnd[extension] || extension.slice(1);
    return !accept.length || accept.some(value => value === '*/*' || value === extension ||
      sub && value.endsWith('/' + sub) || value === 'image/*' && imageExtensions.test(name));
  }

  function fileInput(composer, name) {
    const valid = input => isEnabled(input) && !isInert(input) && supportsFile(input, name);
    const region = attachmentRegion(composer);
    const local = [...region.querySelectorAll('input[type="file"]')].filter(valid);
    if (local.length === 1) return local[0];
    if (local.length > 1) {
      const general = local.filter(input => !input.accept || input.accept === '*/*');
      return general.length === 1 ? general[0] : null;
    }
    const known = [...document.querySelectorAll('input[type="file"][data-testid*="upload"], input[type="file"][data-test-id*="upload"]')].filter(valid);
    return known.length === 1 ? known[0] : null;
  }

  function fileState(input, name) {
    const region = attachmentRegion(input);
    const normalize = value => (value || '').trim().normalize('NFC').toLowerCase();
    const normalized = normalize(name);
    const controls = fileRemoveButtons(input);
    if (!normalized) return { named: false, chips: controls.length };
    const matches = value => {
      const label = normalize(value);
      const hasName = text => text === normalized || text.endsWith(' ' + normalized) || text.startsWith(normalized + ' ');
      if (hasName(label)) return true;
      // ChatGPT Work can add a numeric suffix after an upload with the same name.
      return site.id === 'chatgpt' && hasName(label.replace(/\s*\(\d+\)(?=\.[^.\s]+(?:\s|$)|$)/, ''));
    };
    // Gemini separates the extension and shortens long names in the uploaded card.
    const stem = normalized.replace(/\.[^.]+$/, '') || normalized;
    const geminiNamed = site.id === 'gemini' && controls.some(button => {
      const label = geminiFileLabel(button);
      if (!label) return false;
      const shown = normalize(label);
      if (shown === normalized || shown === stem) return true;
      const shortened = shown.match(/^(.+?)(?:\.{3}|…)(.+)$/);
      return shortened && [normalized, stem].some(full => full.length > shortened[1].length + shortened[2].length &&
        full.startsWith(shortened[1]) && full.endsWith(shortened[2]));
    });
    const attributed = [...region.querySelectorAll('[title], [aria-label], [alt], [data-file-name]')].some(el =>
      isVisible(el) && !input.contains(el) && ['title', 'aria-label', 'alt', 'data-file-name'].some(attr => matches(el.getAttribute(attr))));
    const named = geminiNamed || attributed || [...region.querySelectorAll('span, p, div, a')].some(el =>
      !el.childElementCount && !input.contains(el) && isVisible(el) && matches(textOf(el)));
    return { named, chips: controls.length };
  }

  const fileCard = '[data-file-name], [data-attachment-id], [data-testid*="attachment"], [data-test-id*="attachment"], [data-testid*="file-preview"], [data-test-id*="file-preview"], file-preview';
  const geminiFileLabel = el => (el.getAttribute('aria-label') || '').match(/^(?:close|закрыть)\s+(.+)$/i)?.[1];
  function fileRemoveButtons(input) {
    const remove = /(?:remove|delete)\s+(?:attached\s+)?(?:file|attachment|image|photo)|(?:удалить|убрать)\s+(?:файл|вложение|изображение|фото)/i;
    return [...attachmentRegion(input).querySelectorAll('button, [role="button"]')].filter(el => {
      if (!isVisible(el) || !isEnabled(el)) return false;
      const label = (el.getAttribute('aria-label') || '') + ' ' + (el.getAttribute('title') || '');
      const testId = (el.getAttribute('data-testid') || '') + ' ' + (el.getAttribute('data-test-id') || '');
      return (site.id === 'gemini' && geminiFileLabel(el)) || remove.test(label) ||
        /(?:remove|delete)-(?:file|attachment|image)|(?:file|attachment|image)-remove/i.test(testId) ||
        (!!el.closest(fileCard) && /^(?:remove|delete|close|удалить|убрать|закрыть)\b/i.test(label.trim()));
    });
  }

  const stagedFiles = globalThis.__multiAIStagedFiles ??= new Map();

  async function openFileInput(input, name) {
    const option = () => [...document.querySelectorAll('[role="menuitem"], [role="option"], button, label[for]')].find(el =>
      isVisible(el) && !isInert(el) && isEnabled(el) && !!el.closest('[role="menu"], [role="listbox"], [role="dialog"], mat-menu, .cdk-overlay-pane') &&
      (el.closest('images-files-uploader[data-test-id="uploader-images-files-button-advanced"]') ||
        uploadLabel.test(textOf(el)) || uploadLabel.test(el.getAttribute('aria-label') || '')));
    const trigger = findNear(input, [...directAttach, 'button[aria-label]'], el => isVisible(el) && isEnabled(el) && !isInert(el) && (
      el.matches(directAttach.join(',')) || attachLabel.test(el.getAttribute('aria-label') || '')));
    let row = option();
    if (!row && trigger) {
      press(trigger);
      await waitFor(() => option() || fileInput(input, name), 1000, 50);
      row = option();
    }
    const nativeInput = fileInput(input, name);
    if (nativeInput) return nativeInput;
    if (row) press(row);
    return waitFor(() => fileInput(input, name), 550, 50);
  }

  function geminiQueries() {
    return [...document.querySelectorAll(site.userMsg)].filter(query => !query.parentElement?.closest(site.userMsg));
  }

  function geminiWatch(turn, reset = false) {
    const watch = globalThis.__multiAIGeminiWatch ??= { turn: 0, stopped: false };
    if (!watch.turn) document.addEventListener('click', event => {
      if (event.isTrusted && event.target instanceof Element && event.target.closest(site.stop.join(','))) watch.stopped = true;
    }, true);
    if (reset || watch.turn !== turn) Object.assign(watch, { turn, stopped: false });
    return watch;
  }

  function geminiResponse(turn) {
    if (geminiWatch(turn).stopped) return { phase: 'changed' };
    const input = findInput();
    if (!input) return { phase: 'loading' };
    const queries = geminiQueries();
    const generating = isGenerating();
    const draft = !!readText(input)?.trim() || fileRemoveButtons(input).length > 0;
    if (queries.length < turn - 1) return { phase: 'loading' };
    if (queries.length > turn) return { phase: 'changed' };
    if (queries.length < turn) return { phase: 'missing', generating, draft };

    const query = queries.at(-1);
    const queryText = query.querySelector('.query-text, [data-test-id="query-text"]');
    const expected = squash(prompt);
    if (expected && (queryText ? squash(textOf(queryText)) !== expected : !squash(textOf(query)).includes(expected)))
      return { phase: 'changed' };

    const response = [...document.querySelectorAll('model-response')].find(el =>
      query.compareDocumentPosition(el) & Node.DOCUMENT_POSITION_FOLLOWING);
    const output = response && queryFirst(response, ['message-content', '.markdown-main-panel', '.markdown']);
    const answer = output ? textOf(output) : '';
    const action = response && queryFirst(response, [
      'button[data-test-id="copy-button"]', 'button[aria-label="Copy response" i]',
      'button[aria-label^="Копировать ответ" i]', 'button[aria-label="Good response" i]',
      'button[aria-label="Хороший ответ" i]'
    ]);
    if (!generating && (answer || action)) return { phase: 'complete', draft };

    const thought = response && queryFirst(response, ['model-thoughts', 'model-thoughts-content', '.thoughts-content']);
    const progress = answer + '\n' + (thought ? textOf(thought).replace(/\d+/g, '') : '');
    let fingerprint = 0;
    for (let i = 0; i < progress.length; i++) fingerprint = (Math.imul(fingerprint, 31) + progress.charCodeAt(i)) | 0;
    return { phase: 'waiting', generating, draft, progress: fingerprint + ':' + progress.length, response };
  }

  let dispatched = false;
  let wroteText = false;
  try {
    if (action === 'current-preset') return { ok: true, selection: currentSelection() };
    if (site.id === 'gemini' && action === 'gemini-native-confirm') {
      const { turn } = attachment;
      const accepted = await waitFor(() => geminiQueries().length >= turn || isGenerating(), 5500, 75);
      return accepted ? { ok: true, dispatched: true, geminiTurn: turn } : {
        ok: false, dispatched: true, errorCode: 'send-unconfirmed', error: 'Отправка Gemini не подтверждена. Проверьте вкладку.'
      };
    }
    if (site.id === 'gemini' && action === 'gemini-status') {
      const { response, ...status } = geminiResponse(attachment.turn);
      return { ok: true, geminiStatus: status };
    }
    if (site.id === 'gemini' && action === 'gemini-retry') {
      const state = geminiResponse(attachment.turn);
      if (state.phase === 'waiting' && !state.generating && !state.draft && state.response) {
        const retry = queryFirst(state.response, [
          'button[data-test-id="retry-button"]', 'button[data-testid="retry-button"]', 'button[aria-label]'
        ], el => isVisible(el) && isEnabled(el) && !isInert(el) && (
          el.matches('[data-test-id="retry-button"], [data-testid="retry-button"]') ||
          /^(?:retry|try again|повторить попытку|попробовать снова)$/i.test(el.getAttribute('aria-label') || '')));
        if (retry) {
          retry.click();
          return { ok: true, dispatched: true };
        }
      }
      return { ok: false };
    }
    if (action === 'inspect') {
      const editor = findInput();
      const send = editor && findSend(editor);
      const work = site.id === 'chatgpt' && findModeTab('work');
      const p = { model: site.id === 'chatgpt' ? [model(preset.model.replace('GPT-', ''))] : [] };
      return { ok: true, facts: {
        composer: !!editor, draftPresent: !!editor && !!readText(editor)?.trim(),
        sendButton: !!send, sendEnabled: !!send && isEnabled(send), generating: isGenerating(),
        picker: !!findPicker(), workSwitch: !!work, workSelected: !!work && isActiveTab(work),
        requestedModelShown: site.id === 'chatgpt' && selectedChatGptModel(p),
        matchingEffortShown: site.id === 'chatgpt' && effortIdOf(chatgptEffort()) === preset.level,
        editables: [...document.querySelectorAll(editorSelector)].filter(editable).length,
        composerContainers: [...document.querySelectorAll(composerSelector)].filter(isVisible).length,
        frames: document.querySelectorAll('iframe').length,
        fileInputs: editor ? attachmentRegion(editor).querySelectorAll('input[type="file"]').length : 0
      } };
    }
    if (action === 'file-finalize') {
      for (const token of [...attachment.tokens].reverse()) {
        const entry = stagedFiles.get(token);
        if (attachment.remove && entry?.remove?.isConnected && isEnabled(entry.remove)) entry.remove.click();
        stagedFiles.delete(token);
      }
      return { ok: true };
    }
    if (isGenerating()) fail('Подождите завершения предыдущего ответа.');
    if (action === 'preset') {
      const selection = await apply();
      await closeMenus(findPicker());
      return {ok: true, selection};
    }
    const input = await waitFor(findInput, 4000, 75);
    if (!input) fail('В панели не найдено рабочее поле сообщения. Откройте чат и проверьте вход.', 'composer-missing');
    if (readText(input)?.trim()) fail('В панели уже есть черновик. Освободите поле ввода.', 'existing-draft');
    if (action === 'file-state') {
      if (attachment.token) stagedFiles.set(attachment.token, { before: new Set(fileRemoveButtons(input)) });
      return { ok: true, ...fileState(input, attachment.name) };
    }
    if (action === 'file-input') return fileInput(input, attachment.name);
    if (action === 'file-picker') return openFileInput(input, attachment.name);
    if (action === 'file-drop-point') {
      const rect = input.getBoundingClientRect();
      const x = Math.min(innerWidth - 1, rect.right - 1, rect.left + rect.width / 2);
      const y = Math.min(innerHeight - 1, rect.bottom - 1, rect.top + rect.height / 2);
      if (x < 0 || y < 0 || !input.contains(document.elementFromPoint(x, y))) fail('Поле сообщения перекрыто, закройте меню в панели.');
      const preventNavigation = event => event.preventDefault();
      window.addEventListener('drop', preventNavigation, { once: true });
      setTimeout(() => window.removeEventListener('drop', preventNavigation), 4000);
      return { ok: true, x, y };
    }
    if (action === 'file-confirm') {
      const ready = await waitFor(() => {
        const editor = findInput();
        if (!editor) return false;
        const after = fileState(editor, attachment.name);
        if (!after.named && after.chips <= attachment.chips) return null;
        const entry = stagedFiles.get(attachment.token);
        if (entry) {
          const added = fileRemoveButtons(editor).filter(control => !entry.before.has(control));
          if (added.length === 1) entry.remove = added[0];
        }
        return after;
      }, 18000, 120);
      if (!ready) fail('Сайт не подтвердил вложение «' + attachment.name + '». Проверьте его в панели.', 'attachment-unconfirmed');
      return { ok: true, ...ready };
    }
    const count = () => site.id === 'gemini' ? geminiQueries().length : document.querySelectorAll(site.userMsg).length;
    const before = count();
    const hasText = !!prompt.trim();
    const hasAttachments = attachment?.names.length > 0 || attachment?.minimumRemovable > 0;
    if (hasText) {
      wroteText = true;
      if (!(await setText(input, prompt))) fail('Не удалось вставить запрос.', 'insertion-failed');
    }
    const button = await waitFor(() => {
      const current = findInput();
      const send = current && findSend(current);
      return send && isEnabled(send) && containsText(current, prompt) ? send : null;
    }, hasAttachments ? 30000 : 3500, 80);
    if (!button) fail(hasText ? 'Сервис не активировал кнопку отправки.' :
      'Сервис не активировал отправку вложения. Попробуйте добавить текст сообщения.', 'send-unavailable');
    if (hasAttachments) {
      const current = findInput();
      if (!current || attachment.names.some(name => !fileState(current, name).named) ||
          (attachment.minimumRemovable > 0 && fileState(current, '').chips < attachment.minimumRemovable))
        fail('Вложение исчезло до отправки. Проверьте файлы в панели.', 'attachment-lost');
    }
    if (attachment?.retryTurn) {
      const state = geminiResponse(attachment.retryTurn);
      if (state.generating || !['waiting', 'missing'].includes(state.phase))
        fail('Состояние чата Gemini изменилось перед повтором.', 'retry-chat-changed');
    }
    if (site.id === 'gemini' && before === 0) {
      button.scrollIntoView({ block: 'nearest', inline: 'nearest' });
      const rect = button.getBoundingClientRect();
      const x = rect.left + rect.width / 2, y = rect.top + rect.height / 2;
      if (!button.contains(document.elementFromPoint(x, y)))
        fail('Кнопка отправки Gemini перекрыта. Закройте меню в панели.', 'send-obscured');
      geminiWatch(1, true);
      return { ok: true, nativeClick: true, geminiTurn: 1, x, y };
    }
    dispatched = true;
    if (site.id === 'gemini') geminiWatch(before + 1, true);
    button.click();
    const accepted = await waitFor(() => {
      const current = findInput();
      return count() > before || isGenerating() || (hasText && current && !readText(current)?.trim());
    }, 4000, 70);
    return accepted ? {ok: true, dispatched: true, geminiTurn: site.id === 'gemini' ? before + 1 : 0} : {ok: false, dispatched: true, errorCode: 'send-unconfirmed',
      error: 'Отправка не подтверждена. Проверьте панель перед повтором.'};
  } catch (error) {
    const input = findInput();
    if (wroteText && !dispatched && input && squash(readText(input)) === squash(prompt))
      await setText(input, '').catch(() => {});
    await closeMenus(findPicker()).catch(() => {});
    return {ok: false, error: error.message, errorCode: typeof error.code === 'string' ? error.code : null,
      dispatched, canSendCurrent: action === 'preset' && !!findInput() && !isGenerating()};
  }
})
