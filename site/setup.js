// "Set it up": the steps of docs/deployment.md and the README as a checklist. Projects, label and URLs come from the
// configuration in the builder and the host field, so the commands can be copied as they are.
import { commandBlock, h, rich, storage } from './dom.js';

const REPO = 'https://github.com/miralem-cebic/jira-ado-sync/blob/main/';
const DONE_KEY = 'jira-ado-sync.setup.done.v1';
const HOST_KEY = 'jira-ado-sync.setup.host.v1';

const p = (text) => h('p', {}, rich(text));
const list = (...items) => h('ul', {}, items.map((item) => h('li', {}, typeof item === 'string' ? rich(item) : item)));
const link = (label, path) => h('a', { href: path.startsWith('#') ? path : REPO + path }, label);

function projects(model) {
  return model.mappings.filter((mapping) => mapping.jiraProject.trim() !== '');
}

const STEPS = [
  {
    id: 'prerequisites',
    title: 'Check the prerequisites',
    render: () => [
      list(
        'An Azure subscription in the Entra ID tenant that the Azure DevOps organization is connected to. Otherwise the Function\'s managed identity cannot be added to Azure DevOps.',
        'Contributor and Role Based Access Control Administrator (or Owner) on the resource group.',
        'A region with the Flex Consumption plan:',
      ),
      commandBlock('az functionapp list-flexconsumption-locations -o table'),
      list(
        'For the deployment script: the Azure CLI, the .NET SDK from `global.json`, Python 3, `zip`, `openssl` and `curl`.',
        'A Jira administrator for the webhook, and a project administrator in each mapped Azure DevOps project for the service hooks.',
      ),
    ],
  },
  {
    id: 'configuration',
    title: 'Write the configuration',
    render: ({ errors }) => [
      p('Build it below and download it as `config.json`. Keep it out of the repository; `config/config.json` is ignored by git.'),
      p('Until the Jira service account exists, `jira.serviceAccountId` may hold a placeholder: nothing is written while no pair is linked and no mapping creates work items.'),
      h('p', { class: errors === 0 ? 'ok' : 'warn' },
        errors === 0 ? 'Your configuration passes the loader\'s checks.' : `Your configuration has ${errors} ${errors === 1 ? 'error' : 'errors'}. `,
        errors === 0 ? null : link('Fix them', '#configure')),
    ],
  },
  {
    id: 'deploy',
    title: 'Deploy to Azure',
    render: () => [
      p('The script deploys `infra/main.bicep`, creates the Key Vault secrets that are missing, sets the app setting `SYNC_CONFIG_JSON` from your file after checking it, uploads the Function and ends with two requests: an unsigned delivery must get `401`, a signed one `202`.'),
      commandBlock('az login\naz account set --subscription <subscription>\nscripts/deploy-azure.sh <resource-group> <region> config.json'),
      p('The same script runs in the GitHub Actions workflow *Deploy*, logged in with OpenID Connect, and every step can be done in the portal as well.'),
      list(link('docs/deployment.md: the three ways to deploy', 'docs/deployment.md')),
      p('Copy the default domain of the Function App into the field above; the next steps use it.'),
    ],
  },
  {
    id: 'jira-account',
    title: 'Create the Jira service account',
    render: ({ model }) => [
      p('Use a dedicated account, never your personal one: the sync takes every change of that account for its own echo and drops it.'),
      list(
        `Put its e-mail into \`jira.accountEmail\` and its accountId into \`jira.serviceAccountId\`${model.jira.serviceAccountId ? '' : ' (still empty)'}.`,
        'Create an API token for it and store it as a new version of the Key Vault secret `jira-api-token` in the portal, not on a command line that keeps a history.',
        'Restart the Function App: it caches Key Vault references.',
      ),
    ],
  },
  {
    id: 'jira-webhook',
    title: 'Create the Jira webhook',
    render: ({ model, host }) => {
      const keys = projects(model).map((mapping) => mapping.jiraProject.trim());
      return [
        p('A Jira administrator creates it under *Settings*, *System*, *WebHooks*:'),
        list(
          `URL: \`https://${host}/api/webhooks/jira\``,
          'Events: *Issue created* and *Issue updated*',
          `JQL filter: \`${keys.length ? `project in (${keys.join(', ')})` : 'project in (<your Jira projects>)'}\``,
          'Secret: the value of the Key Vault secret `jira-webhook-secret`, which the deployment generated:',
        ),
        commandBlock('az keyvault secret show --vault-name <key-vault> --name jira-webhook-secret --query value -o tsv'),
        p('Jira signs each delivery with it (HMAC-SHA256 in `X-Hub-Signature`), and the Function checks the signature.'),
      ];
    },
  },
  {
    id: 'ado-identity',
    title: 'Let the managed identity into Azure DevOps',
    render: ({ model }) => {
      const areas = projects(model).map((mapping) => mapping.areaPath.trim()).filter(Boolean);
      return [
        p('The Function writes to Azure DevOps with its managed identity; the script prints its object ID as `Managed identity`.'),
        list(
          'Add the identity to the organization.',
          h('span', {}, rich('Let it create, edit and delete work items in each mapped area path, for example as a member of the project\'s Contributors'),
            areas.length ? [': ', ...areas.flatMap((area, i) => [i ? ', ' : '', h('code', {}, area)])] : '', '. It deletes only a duplicate it created itself.'),
          'After the first change the sync makes, open that delivery in the blob container `raw-deliveries`, folder `ado/`, and copy the part in angle brackets of `revisedBy.name`, a GUID, into `azureDevOps.serviceIdentity`.',
        ),
      ];
    },
  },
  {
    id: 'ado-hooks',
    title: 'Add the service hooks',
    render: ({ model, host }) => {
      const adoProjects = [...new Set(projects(model).map((mapping) => mapping.adoProject.trim()).filter(Boolean))];
      return [
        h('p', {}, rich('Service hooks belong to a project, so each mapped project needs its own: '),
          adoProjects.length ? adoProjects.flatMap((project, i) => [i ? ', ' : '', h('code', {}, project)]) : 'your mapped projects', '. In *Project settings*, *Service hooks*, create two *Web Hooks* subscriptions:'),
        list(
          'Triggers: *Work item created*, and *Work item updated*',
          `URL: \`https://${host}/api/webhooks/ado\``,
          'Authentication: *Basic*, user and password from the Key Vault secrets `ado-webhook-user` and `ado-webhook-password`',
          '*Resource details to send*: *All*. With less, the sync cannot tell an empty description from a missing one.',
        ),
      ];
    },
  },
  {
    id: 'check',
    title: 'Check the Function',
    render: ({ host }) => [
      p('An unsigned delivery must get `401`. It shows that the host started with a valid configuration:'),
      commandBlock(`curl -i -X POST "https://${host}/api/webhooks/jira" -d '{}'`),
      p('Only a signed delivery shows that the Function reads the webhook secret from Key Vault; the script sends one, and docs/deployment.md has the commands. Do not run the local smoke script against a deployed host: it sends a delivery for `PROJ-1`.'),
      list(link('docs/deployment.md: checks', 'docs/deployment.md#checks')),
    ],
  },
  {
    id: 'first-item',
    title: 'Link the first item',
    render: ({ model }) => {
      const creating = projects(model).filter((mapping) => mapping.createInAdo.enabled);
      const label = creating[0]?.createInAdo.jiraLabel || 'sync-ado';
      return [
        creating.length
          ? p(`Give an issue of a mapped type the label \`${label}\`. Its work item appears with the tag \`jira:<key>\` and a link back, and from then on the pair syncs in both directions, with or without the label.`)
          : p('None of your mappings creates work items yet (`createInAdo`). Without it the sync only touches pairs that are stored already, so turn it on for at least one mapping.'),
        list(
          h('span', {}, 'A button in Jira can set the label: ', link('docs/jira-sync-button.md', 'docs/jira-sync-button.md'), '.'),
          'Change the title on either side and watch it arrive. The log line of each delivery names the decision, for example `Written` or `EchoSuppressed`.',
          h('span', {}, 'A write that Jira or Azure DevOps refuses lands in the poison queue: ', link('the runbook', 'docs/runbooks/poison-queue.md'), ' says how to find the cause and replay it.'),
        ),
      ];
    },
  },
];

export function mountSetup(root, store) {
  const steps = root.querySelector('#setup-steps');
  const hostInput = root.querySelector('#host');
  const bar = root.querySelector('#setup-bar');
  const progress = root.querySelector('#setup-progress');
  const done = new Set(storage.read(DONE_KEY, []));
  const open = new Set(['prerequisites']);

  hostInput.value = storage.read(HOST_KEY, '');
  hostInput.addEventListener('input', () => {
    storage.write(HOST_KEY, hostInput.value.trim());
    render();
  });

  function host() {
    // A pasted URL works too: only the host name is used.
    return hostInput.value.trim().replace(/^https?:\/\//, '').replace(/\/.*$/, '') || '<host>';
  }

  function render() {
    const context = { model: store.model, errors: store.errors, host: host() };
    steps.replaceChildren(...STEPS.map((step, index) => {
      const checkbox = h('input', {
        type: 'checkbox',
        checked: done.has(step.id),
        'aria-label': `${step.title}: done`,
        onchange: (event) => {
          if (event.target.checked) {
            done.add(step.id);
            open.delete(step.id);
            const following = STEPS[index + 1];
            if (following && !done.has(following.id)) {
              open.add(following.id);
            }
          } else {
            done.delete(step.id);
          }
          storage.write(DONE_KEY, [...done]);
          render();
        },
      });
      const details = h('details', { open: open.has(step.id), ontoggle: () => { if (details.open) open.add(step.id); else open.delete(step.id); } },
        h('summary', {}, h('span', { class: 'step-number' }, String(index + 1)), h('span', { class: 'step-name' }, step.title)),
        h('div', { class: 'step-content' }, step.render(context)));
      return h('li', { class: done.has(step.id) ? 'done' : '' }, checkbox, details);
    }));

    const count = STEPS.filter((step) => done.has(step.id)).length;
    bar.style.width = `${Math.round((count / STEPS.length) * 100)}%`;
    progress.textContent = `${count} of ${STEPS.length} done`;
  }

  store.subscribe(render);
  render();
}
