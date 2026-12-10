// "Configure": the form for SYNC_CONFIG_JSON. The model and the checks are in config.js; this file only draws them.
import { configFromModel, emptyModel, modelFromConfig, newMapping, toAppSettingValue } from './config.js';
import { copyText, h } from './dom.js';

export function mountBuilder(root, store) {
  const form = root.querySelector('#builder-form');
  const out = root.querySelector('#json-out');
  const findingsBox = root.querySelector('#findings');
  const status = root.querySelector('#builder-status');
  const tabs = { pretty: root.querySelector('#tab-pretty'), setting: root.querySelector('#tab-setting') };
  let format = 'pretty';

  const say = (text) => {
    status.textContent = text;
    clearTimeout(say.timer);
    say.timer = setTimeout(() => { status.textContent = ''; }, 4000);
  };

  // ----- the form -----

  function field({ label, path, hint, placeholder, type = 'text', options }) {
    const id = `f-${path.replaceAll('.', '-')}`;
    const message = h('span', { class: 'field-msg', id: `${id}-msg` });
    const control = options
      ? h('select', { id, dataset: { field: path }, onchange: (event) => set(path, event.target.value, true) },
        options.map(([value, text]) => h('option', { value, selected: get(path) === value }, text)))
      : h('input', {
        id,
        type,
        value: get(path),
        placeholder,
        spellcheck: 'false',
        autocomplete: 'off',
        dataset: { field: path },
        'aria-describedby': `${id}-msg${hint ? ` ${id}-hint` : ''}`,
        oninput: (event) => set(path, event.target.value),
      });
    return h('div', { class: 'field' },
      h('label', { for: id }, label),
      control,
      hint ? h('span', { class: 'hint', id: `${id}-hint` }, hint) : null,
      message);
  }

  function checkbox({ label, path, hint }) {
    return h('label', { class: 'check' },
      h('input', { type: 'checkbox', checked: get(path), dataset: { field: path }, onchange: (event) => set(path, event.target.checked) }),
      h('span', {}, label, hint ? h('span', { class: 'hint' }, hint) : null));
  }

  function pairRows({ path, left, right, addLabel, leftPlaceholder, rightPlaceholder }) {
    const rows = get(path);
    const body = h('div', { class: 'pairs', dataset: { field: path } },
      h('div', { class: 'pair head', 'aria-hidden': 'true' }, h('span', {}, left), h('span'), h('span', {}, right), h('span')),
      rows.map((row, index) => {
        const rowPath = `${path}.${index}`;
        return h('div', { class: 'pair', dataset: { field: rowPath } },
          h('input', { type: 'text', value: row.jira, placeholder: leftPlaceholder, 'aria-label': `${left} ${index + 1}`, spellcheck: 'false', dataset: { field: `${rowPath}.jira` }, oninput: (event) => set(`${rowPath}.jira`, event.target.value) }),
          h('span', { class: 'arrow', 'aria-hidden': 'true' }, '→'),
          h('input', { type: 'text', value: row.ado, placeholder: rightPlaceholder, 'aria-label': `${right} ${index + 1}`, spellcheck: 'false', dataset: { field: `${rowPath}.ado` }, oninput: (event) => set(`${rowPath}.ado`, event.target.value) }),
          h('button', { type: 'button', class: 'icon', 'aria-label': `Remove row ${index + 1}`, onclick: () => { rows.splice(index, 1); changed(true); } }, '×'));
      }),
      h('span', { class: 'field-msg' }));
    return h('div', {}, body,
      h('button', { type: 'button', class: 'link add', onclick: () => { rows.push({ jira: '', ado: '' }); changed(true, `${path}.${rows.length - 1}.jira`); } }, `+ ${addLabel}`));
  }

  function listRows({ path, label, addLabel, placeholder }) {
    const rows = get(path);
    return h('div', {},
      h('div', { class: 'pairs single', dataset: { field: path } },
        rows.map((value, index) => h('div', { class: 'pair', dataset: { field: `${path}.${index}` } },
          h('input', { type: 'text', value, placeholder, 'aria-label': `${label} ${index + 1}`, spellcheck: 'false', dataset: { field: `${path}.${index}` }, oninput: (event) => { rows[index] = event.target.value; changed(); } }),
          h('button', { type: 'button', class: 'icon', 'aria-label': `Remove ${label} ${index + 1}`, onclick: () => { rows.splice(index, 1); changed(true); } }, '×'))),
        h('span', { class: 'field-msg' })),
      h('button', { type: 'button', class: 'link add', onclick: () => { rows.push(''); changed(true, `${path}.${rows.length - 1}`); } }, `+ ${addLabel}`));
  }

  function mappingCard(mapping, index) {
    const base = `mappings.${index}`;
    const creation = mapping.createInAdo;
    return h('fieldset', { class: 'card mapping', dataset: { field: base } },
      h('legend', {}, `Project mapping ${index + 1}`),
      h('div', { class: 'grid three' },
        field({ label: 'Jira project key', path: `${base}.jiraProject`, placeholder: 'PROJ', hint: 'Unique across mappings.' }),
        field({ label: 'ADO project', path: `${base}.adoProject`, placeholder: 'MyProject' }),
        field({ label: 'Area path', path: `${base}.areaPath`, placeholder: 'MyProject\\Team A', hint: 'For work items created from Jira.' })),
      h('h4', {}, 'Status map'),
      h('p', { class: 'hint' }, 'Jira status to ADO state, one-to-one, so a state maps back to exactly one status. A status in neither list is not synced.'),
      pairRows({ path: `${base}.statuses`, left: 'Jira status', right: 'ADO state', addLabel: 'Add a status', leftPlaceholder: 'In Progress', rightPlaceholder: 'Active' }),
      h('h4', {}, 'Ignored Jira statuses'),
      h('p', { class: 'hint' }, 'Statuses without an ADO counterpart, such as On Hold: title and description still sync, the status does not, and the issue stays in it.'),
      listRows({ path: `${base}.ignoreJiraStates`, label: 'Ignored status', addLabel: 'Add an ignored status', placeholder: 'On Hold' }),
      h('h4', {}, 'Create work items'),
      checkbox({ label: 'Create the ADO work item for a Jira issue that carries a label', path: `${base}.createInAdo.enabled`, hint: 'Without it, only pairs that exist already are synced.' }),
      creation.enabled
        ? h('div', { class: 'nested' },
          field({ label: 'Jira label', path: `${base}.createInAdo.jiraLabel`, placeholder: 'sync-ado', hint: 'One word; it only asks for the work item.' }),
          pairRows({ path: `${base}.createInAdo.workItemTypes`, left: 'Jira issue type', right: 'ADO work item type', addLabel: 'Add an issue type', leftPlaceholder: 'Story', rightPlaceholder: 'User Story' }))
        : null,
      h('div', { class: 'card-foot' },
        h('button', { type: 'button', class: 'link danger', onclick: () => { store.model.mappings.splice(index, 1); changed(true); } }, `Remove mapping ${index + 1}`)));
  }

  function renderForm(focus) {
    const model = store.model;
    const pat = model.azureDevOps.authMode === 'pat';
    form.replaceChildren(
      h('fieldset', { class: 'card' },
        h('legend', {}, 'Jira Cloud'),
        h('div', { class: 'grid two' },
          field({ label: 'Site URL', path: 'jira.siteUrl', placeholder: 'https://your-site.atlassian.net', type: 'url' }),
          field({ label: 'Service account e-mail', path: 'jira.accountEmail', placeholder: 'sync-service@example.com', hint: 'A dedicated account, never a personal one.' }),
          field({ label: 'Service account ID', path: 'jira.serviceAccountId', placeholder: '5b10ac8d82e05b22cc7d4ef5', hint: 'Its accountId. Its changes are never echoed back.' }),
          field({ label: 'App setting with the API token', path: 'jira.apiTokenSetting', placeholder: 'JIRA_API_TOKEN', hint: 'The name of the setting, not the token.' }),
          field({ label: 'App setting with the webhook secret', path: 'jira.webhookSecretSetting', placeholder: 'JIRA_WEBHOOK_SECRET' }))),
      h('fieldset', { class: 'card' },
        h('legend', {}, 'Azure DevOps'),
        h('div', { class: 'grid two' },
          field({ label: 'Organization', path: 'azureDevOps.organization', placeholder: 'your-org', hint: 'The name, not the URL.' }),
          field({ label: 'Authentication', path: 'azureDevOps.authMode', options: [['managedIdentity', 'Managed identity (recommended)'], ['pat', 'Personal access token (local testing only)']] }),
          pat ? field({ label: 'App setting with the PAT', path: 'azureDevOps.patSetting', placeholder: 'ADO_PAT' }) : null,
          field({ label: 'Service identity', path: 'azureDevOps.serviceIdentity', placeholder: '00000000-0000-0000-0000-000000000000', hint: 'Unique name the sync writes as; a GUID for a managed identity.' }),
          field({ label: 'App setting with the service hook user', path: 'azureDevOps.webhookUserSetting', placeholder: 'ADO_WEBHOOK_USER' }),
          field({ label: 'App setting with the service hook password', path: 'azureDevOps.webhookPasswordSetting', placeholder: 'ADO_WEBHOOK_PASSWORD' }))),
      h('fieldset', { class: 'card' },
        h('legend', {}, 'What is synced'),
        h('div', { class: 'checks-row' },
          checkbox({ label: 'Title', path: 'features.title' }),
          checkbox({ label: 'Description', path: 'features.description' }),
          checkbox({ label: 'Status', path: 'features.status' }),
          checkbox({ label: 'Assignee', path: 'features.assignee', hint: 'Reserved, no effect yet.' })),
        h('p', { class: 'hint' }, 'Conflicts: the newer change wins (lastWriteWins), the only policy for now.')),
      ...model.mappings.map(mappingCard),
      h('button', { type: 'button', class: 'button add-mapping', onclick: () => { model.mappings.push(newMapping()); changed(true, `mappings.${model.mappings.length - 1}.jiraProject`); } }, '+ Add a project mapping'),
    );
    if (focus) {
      form.querySelector(`[data-field="${CSS.escape(focus)}"]`)?.focus();
    }
  }

  // ----- model access -----

  function get(path) {
    return path.split('.').reduce((value, key) => value?.[key], store.model);
  }

  function set(path, value, structural = false) {
    const keys = path.split('.');
    const last = keys.pop();
    const target = keys.reduce((object, key) => object[key], store.model);
    target[last] = value;
    // The PAT field and the creation fields appear and disappear with these.
    changed(structural || path.endsWith('authMode') || path.endsWith('createInAdo.enabled'));
  }

  function changed(structural = false, focus) {
    if (structural) {
      renderForm(focus);
    }
    store.changed();
  }

  // ----- the output -----

  function renderOutput() {
    const config = configFromModel(store.model);
    out.replaceChildren(...highlight(format === 'pretty' ? JSON.stringify(config, null, 2) : toAppSettingValue(config)));
    out.classList.toggle('wrap', format === 'setting');

    const findings = store.findings;
    const errors = findings.filter((finding) => finding.level === 'error');
    const warnings = findings.filter((finding) => finding.level === 'warning');
    findingsBox.replaceChildren(
      h('p', { class: errors.length ? 'summary error' : 'summary ok' },
        errors.length
          ? `${errors.length} ${errors.length === 1 ? 'error' : 'errors'}: the host would not start with this.`
          : 'Passes the checks of the host\'s loader.',
        warnings.length ? ` ${warnings.length} ${warnings.length === 1 ? 'hint' : 'hints'}.` : ''),
      findings.length
        ? h('ul', {}, [...errors, ...warnings].map((finding) => h('li', { class: finding.level },
          h('button', { type: 'button', class: 'finding', onclick: () => focusField(finding.field) },
            h('code', {}, finding.path), ' ', finding.message))))
        : null);

    // Marks and messages at the fields; the first finding of a field is shown under it.
    form.querySelectorAll('.invalid, .warned').forEach((element) => element.classList.remove('invalid', 'warned'));
    form.querySelectorAll('[aria-invalid]').forEach((element) => element.removeAttribute('aria-invalid'));
    form.querySelectorAll('.field-msg').forEach((element) => { element.textContent = ''; element.className = 'field-msg'; });
    const shown = new Set();
    for (const finding of [...errors, ...warnings]) {
      const element = closestField(finding.field);
      if (!element) {
        continue;
      }
      element.classList.add(finding.level === 'error' ? 'invalid' : 'warned');
      if (finding.level === 'error' && element.matches('input, select')) {
        element.setAttribute('aria-invalid', 'true');
      }
      const message = element.closest('.field, .pairs')?.querySelector(':scope > .field-msg');
      if (message && !shown.has(message)) {
        shown.add(message);
        message.textContent = finding.message;
        message.classList.add(finding.level);
      }
    }
  }

  function closestField(path) {
    let current = path;
    while (current) {
      const element = form.querySelector(`[data-field="${CSS.escape(current)}"]`);
      if (element) {
        return element;
      }
      current = current.includes('.') ? current.slice(0, current.lastIndexOf('.')) : '';
    }
    return null;
  }

  function focusField(path) {
    const element = closestField(path);
    if (!element) {
      return;
    }
    element.scrollIntoView({ behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth', block: 'center' });
    (element.matches('input, select, button') ? element : element.querySelector('input, select'))?.focus({ preventScroll: true });
  }

  for (const [name, tab] of Object.entries(tabs)) {
    tab.addEventListener('click', () => {
      format = name;
      Object.values(tabs).forEach((other) => other.setAttribute('aria-selected', String(other === tab)));
      out.setAttribute('aria-labelledby', tab.id);
      renderOutput();
    });
  }

  // ----- actions -----

  root.querySelector('#copy-json').addEventListener('click', async () => {
    const copied = await copyText(out.textContent);
    say(copied ? (format === 'pretty' ? 'Copied config.json.' : 'Copied the app setting value.') : 'The browser refused the clipboard; select the text and copy it.');
  });

  root.querySelector('#download-json').addEventListener('click', () => {
    const blob = new Blob([`${JSON.stringify(configFromModel(store.model), null, 2)}\n`], { type: 'application/json' });
    const url = URL.createObjectURL(blob);
    const anchor = h('a', { href: url, download: 'config.json' });
    document.body.append(anchor);
    anchor.click();
    anchor.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
    say('Downloaded config.json. Keep it out of the repository.');
  });

  const dialog = root.querySelector('#import-dialog');
  const importText = root.querySelector('#import-text');
  const importError = root.querySelector('#import-error');
  const importFile = root.querySelector('#import-file');

  root.querySelector('#import-json').addEventListener('click', () => {
    importError.textContent = '';
    importText.value = '';
    dialog.showModal();
    importText.focus();
  });
  root.querySelector('#import-choose').addEventListener('click', () => importFile.click());
  importFile.addEventListener('change', async () => {
    const file = importFile.files?.[0];
    if (file) {
      importText.value = await file.text();
      importFile.value = '';
    }
  });
  root.querySelector('#import-apply').addEventListener('click', () => {
    let parsed;
    try {
      parsed = JSON.parse(importText.value);
    } catch (error) {
      importError.textContent = `This is not JSON: ${error.message}`;
      return;
    }
    if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) {
      importError.textContent = 'A configuration is a JSON object.';
      return;
    }
    const { model, unknown } = modelFromConfig(parsed);
    dialog.close();
    replace(model);
    say(unknown.length ? `Imported. Left out, as the host does not know them: ${unknown.join(', ')}.` : 'Imported.');
  });

  root.querySelector('#load-example').addEventListener('click', async () => {
    const example = await store.loadExample();
    if (example) {
      replace(example);
      say('Loaded the example. Replace every value that starts with "your".');
    } else {
      say('The example could not be loaded.');
    }
  });
  root.querySelector('#clear-config').addEventListener('click', () => {
    replace(emptyModel());
    say('Started empty.');
  });

  function replace(model) {
    store.model = model;
    renderForm();
    store.changed();
  }

  store.subscribe(renderOutput);
  renderForm();
  renderOutput();
}

// JSON as spans per token, built from text nodes only.
function highlight(json) {
  const parts = [];
  const token = /("(?:\\.|[^"\\])*")(\s*:)?|\b(true|false|null)\b|(-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)/g;
  let last = 0;
  for (const match of json.matchAll(token)) {
    if (match.index > last) {
      parts.push(json.slice(last, match.index));
    }
    if (match[1]) {
      parts.push(h('span', { class: match[2] ? 'j-key' : 'j-string' }, match[1]));
      if (match[2]) {
        parts.push(match[2]);
      }
    } else if (match[3]) {
      parts.push(h('span', { class: 'j-literal' }, match[3]));
    } else {
      parts.push(h('span', { class: 'j-number' }, match[4]));
    }
    last = match.index + match[0].length;
  }
  parts.push(json.slice(last));
  return parts;
}
