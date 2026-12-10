// "How it works": the step-through of one change across the diagram, the descriptions of its parts, and the engine
// playground. The texts follow README.md, docs/DESIGN.md and the ADRs they link.
import { h, rich } from './dom.js';

const REPO = 'https://github.com/miralem-cebic/jira-ado-sync/blob/main/';
const adr = (number, title) => ({
  label: `ADR ${number}: ${title}`,
  href: `${REPO}docs/adr/${ADR_FILES[number]}`,
});
const doc = (label, path) => ({ label, href: REPO + path });

const ADR_FILES = {
  '0003': '0003-receive-changes-by-webhook.md',
  '0004': '0004-acknowledge-and-enqueue-deliveries.md',
  '0005': '0005-outbound-retry-strategy.md',
  '0006': '0006-webhook-authentication.md',
  '0007': '0007-webhook-receiver-status-codes.md',
  '0009': '0009-maximum-webhook-body-size.md',
  '0010': '0010-delivery-queue-retry-and-poison.md',
  '0012': '0012-tolerate-unmapped-jira-states.md',
  '0013': '0013-create-ado-work-items-for-labelled-jira-issues.md',
  '0016': '0016-lease-pairs-and-keep-newer-target-changes.md',
  '0018': '0018-keep-a-parked-jira-issue-parked.md',
  '0019': '0019-remember-the-newest-event-of-each-side.md',
  '0020': '0020-give-a-target-write-a-deadline-shorter-than-its-lease.md',
};

const decideStep = (extra) => ({
  title: 'The engine decides',
  body: [
    ...extra,
    'The engine is plain code without HTTP, storage or a clock. It stops at the first check that applies: the sync\'s own change (echo), a status without a mapping, an unchanged set of synced fields (hash check), a change older than the last one of the pair (last write wins). Otherwise it writes only the fields that changed. Try it below the diagram.',
  ],
  nodes: ['proc', 'engine'],
  edges: ['e-proc-engine'],
  refs: [doc('DESIGN.md: loop prevention and conflict policy', 'docs/DESIGN.md#6-loop-prevention'), adr('0019', 'Remember the newest event of each side')],
});

const saveStep = {
  title: 'Save the new state',
  body: [
    'The hash of the synced fields, a hash per field and the time of the change go into the pair\'s row, with the ETag the lease returned. That ends the lease.',
    'If another writer changed the row meanwhile, the save fails and the change is decided again from the new state. The same delivery twice never writes twice.',
  ],
  nodes: ['proc', 'table'],
  edges: ['e-proc-table'],
  refs: [doc('DESIGN.md: data model', 'docs/DESIGN.md#4-data-model')],
};

const SCENARIOS = {
  jira: [
    {
      title: 'Someone changes an issue in Jira',
      body: [
        'Jira sends a webhook for *Issue updated* (or *Issue created*) to `POST /api/webhooks/jira`. It signs the body with the shared secret: an HMAC-SHA256 in the header `X-Hub-Signature`.',
        'Changes arrive by webhook, not by polling, so they come in seconds and cost no requests while nothing happens.',
      ],
      nodes: ['jira', 'jiraIn'],
      edges: ['e-jira-in'],
      refs: [adr('0003', 'Receive changes by webhook'), adr('0006', 'Webhook authentication')],
    },
    {
      title: 'The receiver only stores and enqueues',
      body: [
        'It checks the signature in constant time and refuses bodies over 2 MiB. It stores the raw body in the blob container `raw-deliveries`, puts a message on the queue `sync-deliveries` and answers `202`.',
        'No sync work happens in the request, so Jira never waits, and a delivery that Jira sends again is harmless. A missing or wrong signature gets `401`.',
      ],
      nodes: ['jiraIn', 'blob', 'queue'],
      edges: ['e-jiraIn-storage'],
      refs: [adr('0004', 'Acknowledge and enqueue deliveries'), adr('0007', 'Response codes'), adr('0009', 'Maximum body size')],
    },
    {
      title: 'The queue triggers the processor',
      body: [
        'The processor reads the stored body and parses it. A webhook body is untrusted: the parser returns nothing for a shape it does not understand instead of throwing.',
        'A message that keeps failing is retried about ten times, one minute apart, and then moves to the poison queue, from where it can be replayed.',
      ],
      nodes: ['queue', 'proc', 'blob'],
      edges: ['e-queue-proc', 'e-proc-blob'],
      refs: [adr('0010', 'Retry window and poison queue')],
    },
    {
      title: 'Find the pair',
      body: [
        'The processor loads the linked pair from the table `SyncItems` by the Jira key: the work item id, the hashes of the fields at the last sync, the time of the last change and a lease.',
        'Without a pair nothing is synced, unless the issue carries the label of its mapping. Then the work item is created with the mapped type and the tag `jira:<key>`, and the pair is stored.',
      ],
      nodes: ['proc', 'table'],
      edges: ['e-proc-table'],
      refs: [adr('0013', 'Create the ADO work item for labelled Jira issues')],
    },
    decideStep(['The change, the stored state and the project mapping go into the engine.']),
    {
      title: 'Write Azure DevOps, under a lease',
      body: [
        'The processor leases the pair for five minutes, so no second processor writes it at the same time. The write has four minutes; a write still running then is cancelled and retried.',
        'It reads the work item\'s revision, leaves out a field that someone changed in Azure DevOps after the event, and sends a PATCH with a `/rev` test, so a write that raced another change fails. It writes with the Function\'s managed identity.',
      ],
      nodes: ['proc', 'ado', 'table'],
      edges: ['e-proc-ado', 'e-proc-table'],
      refs: [adr('0016', 'Lease a pair and keep newer target changes'), adr('0020', 'A write deadline shorter than its lease'), adr('0005', 'Outbound retry strategy')],
    },
    saveStep,
    {
      title: 'The echo comes back, and stops',
      body: [
        'Azure DevOps reports the sync\'s own write with its service hook, and the delivery takes the same way in. The engine sees that the sync\'s identity made the change and drops it as `EchoSuppressed`.',
        'Should the identity not match, the hash check stops it: the fields equal the stored hash, so the result is `NoChange`. Both guards are required, and neither is ever weakened.',
      ],
      nodes: ['ado', 'adoIn', 'queue', 'proc', 'engine'],
      edges: ['e-ado-in', 'e-adoIn-storage', 'e-queue-proc', 'e-proc-engine'],
      refs: [doc('DESIGN.md: loop prevention', 'docs/DESIGN.md#6-loop-prevention')],
    },
  ],
  ado: [
    {
      title: 'Someone changes a work item',
      body: [
        'The service hook of the project sends *Work item updated* (or *Work item created*) to `POST /api/webhooks/ado`, with basic authentication over HTTPS.',
        'Service hooks belong to a project, so each mapped project has its own two subscriptions. They send all resource details, so an empty description can be told from a missing one.',
      ],
      nodes: ['ado', 'adoIn'],
      edges: ['e-ado-in'],
      refs: [doc('README: Azure DevOps service hook', 'README.md#azure-devops-service-hook'), adr('0006', 'Webhook authentication')],
    },
    {
      title: 'The receiver only stores and enqueues',
      body: [
        'It checks the basic-auth credentials before it reads the body, and compares them as hashes. Then it stores the raw body, enqueues it and answers `202`, like the Jira receiver.',
      ],
      nodes: ['adoIn', 'blob', 'queue'],
      edges: ['e-adoIn-storage'],
      refs: [adr('0004', 'Acknowledge and enqueue deliveries'), adr('0007', 'Response codes')],
    },
    {
      title: 'The queue triggers the processor',
      body: [
        'The processor reads the stored body and parses the `workitem.updated` or `workitem.created` delivery. A shape it does not understand is skipped, never thrown.',
      ],
      nodes: ['queue', 'proc', 'blob'],
      edges: ['e-queue-proc', 'e-proc-blob'],
      refs: [adr('0010', 'Retry window and poison queue')],
    },
    {
      title: 'Find the pair',
      body: [
        'The processor finds the pair by the work item id, through an index row next to the pair: two point reads, no scan.',
        'A work item without a pair is not synced (`NotLinked`): work items are not created in Jira.',
      ],
      nodes: ['proc', 'table'],
      edges: ['e-proc-table'],
      refs: [doc('DESIGN.md: data model', 'docs/DESIGN.md#4-data-model')],
    },
    decideStep([
      'The ADO state is translated back to a Jira status through the one-to-one `statusMap`. While the issue is parked in an ignored status such as *On Hold*, the change carries no status, so title and description still reach Jira and the issue stays parked.',
    ]),
    {
      title: 'Write Jira, under a lease',
      body: [
        'Under the lease, the processor reads the issue with its changelog in one request and leaves out a field that someone changed in Jira after the event. It updates title and description, and moves the status with a transition of the workflow.',
        'It writes with the API token of a dedicated service account. The whole write has four minutes, a minute less than the lease.',
      ],
      nodes: ['proc', 'jira', 'table'],
      edges: ['e-proc-jira', 'e-proc-table'],
      refs: [adr('0016', 'Lease a pair and keep newer target changes'), adr('0020', 'A write deadline shorter than its lease'), adr('0018', 'Keep a parked Jira issue parked')],
    },
    saveStep,
    {
      title: 'The echo comes back, and stops',
      body: [
        'Jira reports the write with its webhook. Its actor is the sync\'s service account, so the engine drops it as `EchoSuppressed`; the hash check is the second guard.',
        'That is why the service account must be a dedicated one: every change of that account is taken for the sync\'s own.',
      ],
      nodes: ['jira', 'jiraIn', 'queue', 'proc', 'engine'],
      edges: ['e-jira-in', 'e-jiraIn-storage', 'e-queue-proc', 'e-proc-engine'],
      refs: [doc('DESIGN.md: loop prevention', 'docs/DESIGN.md#6-loop-prevention')],
    },
  ],
};

const PARTS = {
  jira: 'Jira Cloud sends a webhook for issue created and issue updated, signed with HMAC-SHA256. The sync writes back through the REST API with a dedicated service account and its API token.',
  ado: 'Each mapped project has two service hooks, work item created and updated, with basic authentication. The sync writes with the Function\'s managed identity.',
  jiraIn: 'Checks the signature, stores the body, enqueues it and answers 202. A body over 2 MiB gets 413, a wrong signature 401.',
  adoIn: 'Checks the basic-auth credentials before reading the body, then stores and enqueues like the Jira receiver.',
  proc: 'Runs for each queue message: reads the body, loads the pair, asks the engine, leases the pair, writes the other side and saves the state.',
  engine: 'Pure decision code: echo suppression, status mapping, hash check, last write wins. No HTTP, no storage, no clock, so it is tested on its own.',
  blob: 'The raw body of every delivery, kept for seven days, so a delivery from the poison queue can be replayed.',
  queue: 'Decouples answering the webhook from the sync. A failing message is retried about ten times, then moves to sync-deliveries-poison.',
  table: 'One row per linked pair: the work item id, the hashes of the synced fields, the time of the last change and the lease. Saves check the ETag.',
};

export function mountWalkthrough(root) {
  const svg = root.querySelector('.diagram svg');
  const caption = root.querySelector('#diagram-caption');
  const defaultCaption = caption.textContent;
  const title = root.querySelector('#step-title');
  const count = root.querySelector('#step-count');
  const body = root.querySelector('#step-body');
  const refs = root.querySelector('#step-refs');
  const dots = root.querySelector('#step-dots');
  const prev = root.querySelector('#step-prev');
  const next = root.querySelector('#step-next');
  const scenarioButtons = [...root.querySelectorAll('[data-scenario]')];

  let scenario = 'jira';
  let index = 0;

  function render() {
    const steps = SCENARIOS[scenario];
    const step = steps[index];
    count.textContent = `Step ${index + 1} of ${steps.length}`;
    title.textContent = step.title;
    body.replaceChildren(...step.body.map((paragraph) => h('p', {}, rich(paragraph))));
    refs.replaceChildren(...step.refs.map((ref) => h('li', {}, h('a', { href: ref.href }, ref.label))));
    dots.replaceChildren(...steps.map((_, i) => h('span', { class: i === index ? 'on' : i < index ? 'done' : '' })));
    prev.disabled = index === 0;
    next.textContent = index === steps.length - 1 ? 'Start over' : 'Next';

    svg.querySelectorAll('.node').forEach((node) => node.classList.toggle('active', step.nodes.includes(node.id.slice(2))));
    svg.querySelectorAll('.edges path').forEach((edge) => edge.classList.toggle('active', step.edges.includes(edge.id)));
    svg.classList.add('stepping');
  }

  prev.addEventListener('click', () => { index = Math.max(0, index - 1); render(); });
  next.addEventListener('click', () => {
    index = index === SCENARIOS[scenario].length - 1 ? 0 : index + 1;
    render();
  });
  for (const button of scenarioButtons) {
    button.addEventListener('click', () => {
      scenario = button.dataset.scenario;
      index = 0;
      scenarioButtons.forEach((other) => other.setAttribute('aria-checked', String(other === button)));
      render();
    });
  }
  root.addEventListener('keydown', (event) => {
    if (event.target.closest('input, textarea, select')) {
      return;
    }
    if (event.key === 'ArrowRight' && event.target.closest('.story, .diagram')) {
      next.click();
    } else if (event.key === 'ArrowLeft' && event.target.closest('.story, .diagram') && !prev.disabled) {
      prev.click();
    }
  });

  // A selected part shows its description below the diagram.
  svg.querySelectorAll('.node').forEach((node) => {
    const show = () => {
      svg.querySelectorAll('.node.selected').forEach((other) => other.classList.remove('selected'));
      node.classList.add('selected');
      caption.replaceChildren(h('strong', {}, node.getAttribute('aria-label')), ': ', PARTS[node.id.slice(2)]);
    };
    node.addEventListener('click', show);
    node.addEventListener('keydown', (event) => {
      if (event.key === 'Enter' || event.key === ' ') {
        event.preventDefault();
        show();
      }
    });
  });
  svg.addEventListener('mouseleave', () => {
    if (!svg.querySelector('.node.selected:focus')) {
      svg.querySelectorAll('.node.selected').forEach((node) => node.classList.remove('selected'));
      caption.textContent = defaultCaption;
    }
  });

  render();
  mountPlayground(root);
}

const CHECKS = [
  { id: 'echo', name: 'Echo suppression', stop: 'EchoSuppressed' },
  { id: 'status', name: 'Status mapping', stop: 'UnmappedStatus' },
  { id: 'pair', name: 'Linked pair or label', stop: 'NotLinked' },
  { id: 'hash', name: 'Hash check', stop: 'NoChange' },
  { id: 'stale', name: 'Last write wins', stop: 'StaleEvent' },
  { id: 'write', name: 'Write the changed fields', stop: 'Written' },
];

const VERDICTS = {
  EchoSuppressed: 'The sync\'s own write came back. Nothing is written, so there is no loop.',
  UnmappedStatus: 'The status has no counterpart in the statusMap, so the change is not synced. Map it, or list it in ignoreJiraStates to sync title and description without the status.',
  Create: 'The work item is created with the mapped type and the tag jira:<key>, and the pair is stored. From then on the pair syncs in both directions.',
  NotLinked: 'Only linked pairs are synced. A Jira issue gets its work item when it carries the label of its mapping; work items are not created in Jira.',
  NoChange: 'Nothing that is synced changed, as for a delivery that came twice or an edit of another field. Its time is remembered for its side, so an older change still in the queue cannot undo it.',
  StaleEvent: 'A newer change of the pair was synced already, so this one is skipped (last write wins).',
  Written: 'The processor leases the pair, writes the fields that changed to the other side and saves the new state.',
};

const INPUTS = [
  { id: 'echo', label: 'Made by the sync\'s own identity' },
  { id: 'unmapped', label: 'Its status has no mapping and is not ignored' },
  { id: 'noPair', label: 'The item has no pair yet' },
  { id: 'labelled', label: 'The Jira issue carries the label of its mapping', jiraOnly: true },
  { id: 'unchanged', label: 'Title, description and status equal the last sync' },
  { id: 'older', label: 'It is older than the last synced change of the pair' },
];

/** The engine's order of checks (SyncEngine.Decide), and the processor's NotLinked for a change without a pair. */
export function decide(change) {
  if (change.echo) return { check: 'echo', result: 'EchoSuppressed' };
  if (change.unmapped) return { check: 'status', result: 'UnmappedStatus' };
  if (change.noPair) {
    return change.source === 'jira' && change.labelled
      ? { check: 'pair', result: 'Create' }
      : { check: 'pair', result: 'NotLinked' };
  }
  if (change.unchanged) return { check: 'hash', result: 'NoChange' };
  if (change.older) return { check: 'stale', result: 'StaleEvent' };
  return { check: 'write', result: 'Written' };
}

function mountPlayground(root) {
  const inputs = root.querySelector('#engine-inputs');
  const checks = root.querySelector('#engine-checks');
  const verdict = root.querySelector('#engine-verdict');
  const state = { source: 'jira', echo: false, unmapped: false, noPair: false, labelled: false, unchanged: false, older: false };

  const sourceGroup = h('div', { class: 'source', role: 'radiogroup', 'aria-label': 'Where the change comes from' },
    ...[['jira', 'From Jira'], ['ado', 'From Azure DevOps']].map(([value, label]) => h('label', {},
      h('input', { type: 'radio', name: 'engine-source', value, checked: value === state.source, onchange: () => { state.source = value; update(); } }),
      label)));
  const boxes = INPUTS.map((input) => {
    const box = h('input', { type: 'checkbox', onchange: (event) => { state[input.id] = event.target.checked; update(); } });
    return { input, box, label: h('label', { class: 'check' }, box, h('span', {}, input.label)) };
  });
  inputs.append(sourceGroup, ...boxes.map((entry) => entry.label));

  function update() {
    for (const { input, box, label } of boxes) {
      const disabled = (input.jiraOnly && (state.source !== 'jira' || !state.noPair));
      box.disabled = disabled;
      label.classList.toggle('disabled', disabled);
    }
    const effective = { ...state, labelled: state.labelled && state.source === 'jira' };
    const outcome = decide(effective);
    const stopAt = CHECKS.findIndex((check) => check.id === outcome.check);
    checks.replaceChildren(...CHECKS.map((check, i) => h('li', {
      class: i < stopAt ? 'passed' : i === stopAt ? (outcome.result === 'Written' || outcome.result === 'Create' ? 'write' : 'stopped') : 'skipped',
    }, h('span', { class: 'check-name' }, check.name), i === stopAt ? h('span', { class: 'check-result' }, outcome.result) : null)));
    verdict.replaceChildren(h('strong', {}, outcome.result), ' ', VERDICTS[outcome.result]);
  }

  update();
}
