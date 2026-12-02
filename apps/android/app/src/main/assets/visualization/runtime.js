(() => {
  const svgNamespace = 'http://www.w3.org/2000/svg';
  const iconPaths = {
    cable: 'M7 3v3m3-3v3M6 6h5v3a2.5 2.5 0 0 1-5 0Zm2.5 5.5V15a4 4 0 0 0 4 4H17m0-2v4m3-4v4m-3-2h3',
    clock: 'M12 8v4l3 2m6-2a9 9 0 1 1-18 0 9 9 0 0 1 18 0Z',
    plus: 'M12 5v14M5 12h14',
    smartphone: 'M8 3h8a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2Zm3 15h2',
  };
  globalThis.lucide = {
    createIcons({ attrs = {} } = {}) {
      for (const placeholder of document.querySelectorAll('[data-lucide]')) {
        const pathData = Object.hasOwn(iconPaths, placeholder.dataset.lucide) && iconPaths[placeholder.dataset.lucide];
        if (!pathData || placeholder.namespaceURI === svgNamespace) continue;
        const icon = document.createElementNS(svgNamespace, 'svg');
        icon.setAttribute('viewBox', '0 0 24 24');
        icon.setAttribute('width', String(attrs.width ?? 20));
        icon.setAttribute('height', String(attrs.height ?? 20));
        icon.setAttribute('fill', 'none');
        icon.setAttribute('stroke', 'currentColor');
        icon.setAttribute('stroke-width', '1.7');
        icon.setAttribute('stroke-linecap', 'round');
        icon.setAttribute('stroke-linejoin', 'round');
        icon.setAttribute('aria-hidden', 'true');
        if (placeholder.className) icon.setAttribute('class', placeholder.className);
        const path = document.createElementNS(svgNamespace, 'path');
        path.setAttribute('d', pathData);
        icon.append(path);
        placeholder.replaceWith(icon);
      }
    },
  };

  function element(tag, className, label) {
    const result = document.createElement(tag);
    if (className) result.className = className;
    if (label) result.textContent = label;
    return result;
  }

  const russian = document.documentElement.lang.toLowerCase().startsWith('ru');
  const labels = russian
    ? { previous: 'Предыдущий вариант', next: 'Следующий вариант', variants: 'Варианты', options: 'Настройки макета' }
    : { previous: 'Previous variant', next: 'Next variant', variants: 'Variants', options: 'Design controls' };

  function installCarousel(carousel) {
    const variants = [...carousel.children].filter(child => child.hasAttribute('data-variant'));
    if (variants.length === 0) return;
    let active = Math.max(0, variants.findIndex(variant => !variant.hidden));
    const label = carousel.getAttribute('aria-label') || labels.variants;
    const navigation = element('div', 'viz-variant-navigation');
    navigation.setAttribute('role', 'group');
    navigation.setAttribute('aria-label', label);
    const picker = element('select', 'viz-variant-picker');
    picker.setAttribute('aria-label', label);
    variants.forEach((variant, index) => {
      const option = element('option', null, variant.dataset.variant || String(index + 1));
      option.value = String(index);
      picker.append(option);
    });
    const count = element('output', 'viz-variant-count');
    count.setAttribute('aria-live', 'polite');
    const previous = navigationButton('‹', carousel.dataset.previousLabel || labels.previous, -1);
    const next = navigationButton('›', carousel.dataset.nextLabel || labels.next, 1);
    picker.addEventListener('change', () => show(Number(picker.value)));
    navigation.append(previous, picker, next, count);
    if (variants.length > 1) carousel.after(navigation);
    show(active);

    function navigationButton(symbol, accessibleLabel, offset) {
      const button = element('button', 'viz-variant-button', symbol);
      button.type = 'button';
      button.setAttribute('aria-label', accessibleLabel);
      button.addEventListener('click', () => show((active + offset + variants.length) % variants.length));
      return button;
    }

    function show(index) {
      active = index;
      variants.forEach((variant, position) => { variant.hidden = position !== active; });
      picker.value = String(active);
      count.textContent = `${active + 1} / ${variants.length}`;
      updateControls();
    }
  }

  function installTabs(tablist) {
    const tabs = [...tablist.querySelectorAll('.nav-link[role="tab"]')];
    tablist.addEventListener('click', event => {
      const active = event.target.closest('.nav-link[role="tab"]');
      if (!tabs.includes(active) || active.disabled || active.getAttribute('aria-disabled') === 'true') return;
      const selectedPanel = active.getAttribute('aria-controls');
      for (const tab of tabs) {
        const selected = tab === active;
        tab.setAttribute('aria-selected', String(selected));
        tab.classList.toggle('active', selected);
        const panelId = tab.getAttribute('aria-controls');
        const panel = document.getElementById(panelId);
        if (panel) panel.hidden = panelId !== selectedPanel;
      }
      updateControls();
    });
  }

  const groups = new Set();
  let controls;
  function updateControls() {
    if (!controls) return;
    for (const group of groups) {
      group.fields.hidden = !group.container.isConnected || Boolean(group.container.closest('[hidden]'));
      if (!group.fields.isConnected && group.count > 0) controls.append(group.fields);
    }
    controls.hidden = ![...groups].some(group => group.count > 0 && !group.fields.hidden);
  }

  globalThis.Tweak = class {
    constructor({ container, onChange }) {
      this.container = container;
      this.onChange = onChange;
      this.supported = container instanceof Element;
      this.count = 0;
      this.fields = element('fieldset', 'viz-design-group');
      const label = this.supported && container.getAttribute('aria-label');
      if (label) this.fields.append(element('legend', null, label));
      if (this.supported) groups.add(this);
    }

    addSlider(object, property, { label = property, min, max, step = 1, unit = '' }) {
      const input = element('input');
      input.type = 'range';
      input.min = min;
      input.max = max;
      input.step = step;
      input.value = object[property];
      const value = element('output', null, input.value + unit);
      input.addEventListener('input', () => { value.textContent = input.value + unit; });
      this.addControl(input, label, () => { object[property] = input.valueAsNumber; }, value);
    }

    addColorPicker(object, property, { label = property } = {}) {
      const input = element('input');
      input.type = 'color';
      input.value = object[property];
      this.addControl(input, label, () => { object[property] = input.value; });
    }

    addToggle(object, property, { label = property } = {}) {
      const input = element('input');
      input.type = 'checkbox';
      input.checked = Boolean(object[property]);
      this.addControl(input, label, () => { object[property] = input.checked; });
    }

    addSelect(object, property, { label = property, options }) {
      const input = element('select');
      for (const item of options.slice(0, 12)) {
        const option = element('option', null, typeof item === 'string' ? item : item.label);
        option.value = typeof item === 'string' ? item : item.value;
        input.append(option);
      }
      input.value = object[property];
      this.addControl(input, label, () => { object[property] = input.value; });
    }

    addControl(input, label, setValue, output) {
      if (!this.supported || this.count >= 12) return;
      const row = element('label', 'viz-design-control');
      row.append(element('span', null, label), input);
      if (output) row.append(output);
      input.addEventListener('input', () => {
        setValue();
        this.onChange?.();
      });
      this.fields.append(row);
      this.count += 1;
      updateControls();
    }

    dispose() {
      groups.delete(this);
      this.fields.remove();
      updateControls();
    }
  };

  // Widget state is scoped to this document and does not leave the viewer.
  let widgetState = null;
  globalThis.openai = {
    get widgetState() { return widgetState; },
    async setWidgetState(value) {
      const encoded = JSON.stringify(value);
      if (new TextEncoder().encode(encoded).length > 16 * 1024) throw new RangeError('Widget state is too large');
      widgetState = JSON.parse(encoded);
    },
  };

  document.addEventListener('DOMContentLoaded', () => {
    for (const carousel of document.querySelectorAll('.viz-carousel')) installCarousel(carousel);
    for (const tablist of document.querySelectorAll('.nav.nav-pills[role="tablist"]')) installTabs(tablist);
    globalThis.lucide.createIcons();
    controls = element('details', 'viz-design-controls');
    controls.append(element('summary', null, labels.options));
    document.body.append(controls);
    updateControls();
  }, { once: true });
})();
