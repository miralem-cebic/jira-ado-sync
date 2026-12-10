// The logic of the configuration builder: a form model, the configuration it writes, and the checks of the host's
// loader (src/JiraAdoSync.Core/Config/SyncConfigLoader.cs and ProjectMapping.cs). No DOM and no I/O, so that
// site/config.test.mjs tests it with node:test. The configuration holds no secrets: it names the app settings that do.

const JIRA_FIELDS = ['siteUrl', 'authMode', 'apiTokenSetting', 'accountEmail', 'serviceAccountId', 'webhookSecretSetting'];
const ADO_FIELDS = ['organization', 'authMode', 'patSetting', 'serviceIdentity', 'webhookUserSetting', 'webhookPasswordSetting'];
const FEATURES = ['title', 'description', 'status', 'assignee'];
const MAPPING_FIELDS = ['jiraProject', 'adoProject', 'areaPath', 'statusMap', 'ignoreJiraStates', 'createInAdo'];
const CREATION_FIELDS = ['jiraLabel', 'workItemTypes'];
const TOP_FIELDS = ['$schema', 'jira', 'azureDevOps', 'conflictPolicy', 'features', 'projectMappings'];

// An app setting name on Linux: letters, digits and underscores. Anything else is likely a pasted secret.
const SETTING_NAME = /^[A-Za-z_][A-Za-z0-9_]*$/;
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** A model with every field empty, as a new configuration starts. */
export function emptyModel() {
  return {
    jira: {
      siteUrl: '',
      authMode: 'apiToken',
      apiTokenSetting: '',
      accountEmail: '',
      serviceAccountId: '',
      webhookSecretSetting: '',
    },
    azureDevOps: {
      organization: '',
      authMode: 'managedIdentity',
      patSetting: '',
      serviceIdentity: '',
      webhookUserSetting: '',
      webhookPasswordSetting: '',
    },
    features: { title: true, description: true, status: true, assignee: false },
    mappings: [blankMapping()],
  };
}

/** A mapping to add in the form: the statuses of Jira's default workflow and the states of the Agile process. */
export function newMapping() {
  return {
    ...blankMapping(),
    statuses: [
      { jira: 'To Do', ado: 'New' },
      { jira: 'In Progress', ado: 'Active' },
      { jira: 'Done', ado: 'Closed' },
    ],
  };
}

function blankMapping() {
  return {
    jiraProject: '',
    adoProject: '',
    areaPath: '',
    statuses: [{ jira: '', ado: '' }],
    ignoreJiraStates: [],
    createInAdo: { enabled: false, jiraLabel: 'sync-ado', workItemTypes: [{ jira: 'Story', ado: 'User Story' }] },
  };
}

/**
 * Reads a configuration into the form model. Properties the builder does not know are left out and listed in
 * `unknown`, as the host's loader would reject them.
 */
export function modelFromConfig(config) {
  const unknown = [];
  const source = isObject(config) ? config : {};
  collectUnknown(source, TOP_FIELDS, '', unknown);

  const model = emptyModel();
  const jira = isObject(source.jira) ? source.jira : {};
  collectUnknown(jira, JIRA_FIELDS, 'jira.', unknown);
  for (const field of JIRA_FIELDS) {
    model.jira[field] = text(jira[field], model.jira[field]);
  }

  const ado = isObject(source.azureDevOps) ? source.azureDevOps : {};
  collectUnknown(ado, ADO_FIELDS, 'azureDevOps.', unknown);
  for (const field of ADO_FIELDS) {
    model.azureDevOps[field] = text(ado[field], model.azureDevOps[field]);
  }

  // A missing feature defaults to true in the loader.
  const features = isObject(source.features) ? source.features : {};
  collectUnknown(features, FEATURES, 'features.', unknown);
  for (const field of FEATURES) {
    model.features[field] = typeof features[field] === 'boolean' ? features[field] : true;
  }

  const mappings = Array.isArray(source.projectMappings) ? source.projectMappings : [];
  model.mappings = mappings.map((mapping, index) => mappingFromConfig(mapping, `projectMappings[${index}].`, unknown));
  return { model, unknown };
}

function mappingFromConfig(source, prefix, unknown) {
  const mapping = isObject(source) ? source : {};
  collectUnknown(mapping, MAPPING_FIELDS, prefix, unknown);
  const creation = isObject(mapping.createInAdo) ? mapping.createInAdo : null;
  if (creation) {
    collectUnknown(creation, CREATION_FIELDS, `${prefix}createInAdo.`, unknown);
  }

  return {
    jiraProject: text(mapping.jiraProject, ''),
    adoProject: text(mapping.adoProject, ''),
    areaPath: text(mapping.areaPath, ''),
    statuses: pairs(mapping.statusMap),
    ignoreJiraStates: Array.isArray(mapping.ignoreJiraStates) ? mapping.ignoreJiraStates.map((state) => text(state, '')) : [],
    createInAdo: creation
      ? { enabled: true, jiraLabel: text(creation.jiraLabel, ''), workItemTypes: pairs(creation.workItemTypes) }
      : { ...blankMapping().createInAdo },
  };
}

/** The configuration the form model describes, in the order of the example. */
export function configFromModel(model) {
  const ado = {
    organization: model.azureDevOps.organization,
    authMode: model.azureDevOps.authMode,
  };
  // patSetting is required with pat and rejected with managedIdentity.
  if (model.azureDevOps.authMode === 'pat') {
    ado.patSetting = model.azureDevOps.patSetting;
  }
  ado.serviceIdentity = model.azureDevOps.serviceIdentity;
  ado.webhookUserSetting = model.azureDevOps.webhookUserSetting;
  ado.webhookPasswordSetting = model.azureDevOps.webhookPasswordSetting;

  return {
    jira: {
      siteUrl: model.jira.siteUrl,
      authMode: model.jira.authMode,
      apiTokenSetting: model.jira.apiTokenSetting,
      accountEmail: model.jira.accountEmail,
      serviceAccountId: model.jira.serviceAccountId,
      webhookSecretSetting: model.jira.webhookSecretSetting,
    },
    azureDevOps: ado,
    conflictPolicy: 'lastWriteWins',
    features: Object.fromEntries(FEATURES.map((field) => [field, model.features[field]])),
    projectMappings: model.mappings.map(mappingToConfig),
  };
}

function mappingToConfig(mapping) {
  const result = {
    jiraProject: mapping.jiraProject,
    adoProject: mapping.adoProject,
    areaPath: mapping.areaPath,
    statusMap: toObject(mapping.statuses),
  };
  if (mapping.ignoreJiraStates.length > 0) {
    result.ignoreJiraStates = [...mapping.ignoreJiraStates];
  }
  if (mapping.createInAdo.enabled) {
    result.createInAdo = {
      jiraLabel: mapping.createInAdo.jiraLabel,
      workItemTypes: toObject(mapping.createInAdo.workItemTypes),
    };
  }
  return result;
}

// Rows of the form with both sides empty are left out; a row with one side empty stays, and validate reports it.
function toObject(rows) {
  return Object.fromEntries(rows.filter((pair) => !isBlank(pair.jira) || !isBlank(pair.ado)).map((pair) => [pair.jira, pair.ado]));
}

/** The value of the app setting SYNC_CONFIG_JSON: the configuration on one line. */
export function toAppSettingValue(config) {
  return JSON.stringify(config);
}

/**
 * The findings for a model: errors the host's loader reports too, and warnings for values that are valid but likely
 * wrong. `path` is the path the loader names; `field` is the form field, as `mappings.0.statuses.1.ado`.
 */
export function validate(model) {
  const findings = [];
  const error = (path, field, message) => findings.push({ level: 'error', path, field, message });
  const warning = (path, field, message) => findings.push({ level: 'warning', path, field, message });

  const { jira, azureDevOps: ado } = model;
  if (!isHttpsUrl(jira.siteUrl)) {
    error('jira.siteUrl', 'jira.siteUrl', 'Must be an absolute https URL, for example https://your-site.atlassian.net.');
  }
  required(jira.accountEmail, 'jira.accountEmail', error, 'The e-mail of the Jira service account is required.');
  if (!isBlank(jira.accountEmail) && !jira.accountEmail.includes('@')) {
    warning('jira.accountEmail', 'jira.accountEmail', 'This does not look like an e-mail address.');
  }
  required(jira.serviceAccountId, 'jira.serviceAccountId', error, 'The accountId of the Jira service account is required. Its own changes are not echoed back.');
  settingName(jira.apiTokenSetting, 'jira.apiTokenSetting', error, warning);
  settingName(jira.webhookSecretSetting, 'jira.webhookSecretSetting', error, warning);

  required(ado.organization, 'azureDevOps.organization', error, 'The Azure DevOps organization is required.');
  if (/[/:]/.test(ado.organization)) {
    warning('azureDevOps.organization', 'azureDevOps.organization', 'Use the organization name, not its URL.');
  }
  if (ado.authMode === 'pat') {
    settingName(ado.patSetting, 'azureDevOps.patSetting', error, warning);
    warning('azureDevOps.authMode', 'azureDevOps.authMode', 'A personal access token is for local testing only. Use the managed identity in Azure.');
  }
  required(ado.serviceIdentity, 'azureDevOps.serviceIdentity', error, 'The unique name of the identity the sync writes as is required. Its own changes are not echoed back.');
  if (ado.authMode === 'managedIdentity' && !isBlank(ado.serviceIdentity) && !GUID.test(ado.serviceIdentity.trim())) {
    warning('azureDevOps.serviceIdentity', 'azureDevOps.serviceIdentity', 'For a managed identity this is a GUID. Read it from a stored delivery of a change the sync made.');
  }
  settingName(ado.webhookUserSetting, 'azureDevOps.webhookUserSetting', error, warning);
  settingName(ado.webhookPasswordSetting, 'azureDevOps.webhookPasswordSetting', error, warning);

  if (model.mappings.length === 0) {
    error('projectMappings', 'mappings', 'At least one project mapping is required.');
  }
  const seenProjects = new Set();
  model.mappings.forEach((mapping, index) => validateMapping(mapping, index, seenProjects, error, warning));
  return findings;
}

function validateMapping(mapping, index, seenProjects, error, warning) {
  const path = `projectMappings[${index}]`;
  const field = `mappings.${index}`;

  const missing = ['jiraProject', 'adoProject', 'areaPath'].find((key) => isBlank(mapping[key]));
  if (missing) {
    error(path, `${field}.${missing}`, 'jiraProject, adoProject and areaPath are required.');
  } else if (seenProjects.has(mapping.jiraProject)) {
    error(`${path}.jiraProject`, `${field}.jiraProject`, `'${mapping.jiraProject}' is mapped more than once.`);
  } else {
    seenProjects.add(mapping.jiraProject);
  }
  if (!isBlank(mapping.adoProject) && !isBlank(mapping.areaPath)
    && mapping.areaPath.split('\\')[0].toLowerCase() !== mapping.adoProject.toLowerCase()) {
    warning(`${path}.areaPath`, `${field}.areaPath`, `An area path starts with its project, for example ${mapping.adoProject}\\Team A.`);
  }

  const statuses = mapping.statuses.filter((pair) => !isBlank(pair.jira) || !isBlank(pair.ado));
  if (statuses.length === 0) {
    error(`${path}.statusMap`, `${field}.statuses`, 'At least one status mapping is required.');
  }
  const seenStatuses = new Set();
  const adoStates = new Map();
  mapping.statuses.forEach((pair, row) => {
    if (isBlank(pair.jira) && isBlank(pair.ado)) {
      return;
    }
    if (isBlank(pair.jira) || isBlank(pair.ado)) {
      error(`${path}.statusMap.${pair.jira}`, `${field}.statuses.${row}`, 'The Jira status and the ADO state must not be empty.');
      return;
    }
    if (seenStatuses.has(pair.jira)) {
      error(`${path}.statusMap.${pair.jira}`, `${field}.statuses.${row}.jira`, `'${pair.jira}' is listed more than once.`);
      return;
    }
    seenStatuses.add(pair.jira);
    const key = pair.ado.toLowerCase();
    if (adoStates.has(key)) {
      error(`${path}.statusMap`, `${field}.statuses.${row}.ado`,
        `Jira statuses '${adoStates.get(key)}' and '${pair.jira}' both map to ADO state '${pair.ado}'. The mapping must be one-to-one.`);
    } else {
      adoStates.set(key, pair.jira);
    }
  });

  const seenIgnored = new Set();
  mapping.ignoreJiraStates.forEach((state, row) => {
    const entryPath = `${path}.ignoreJiraStates[${row}]`;
    if (isBlank(state)) {
      error(entryPath, `${field}.ignoreJiraStates.${row}`, 'Entries must not be empty.');
    } else if (seenIgnored.has(state)) {
      error(entryPath, `${field}.ignoreJiraStates.${row}`, `'${state}' is listed more than once.`);
    } else {
      seenIgnored.add(state);
      if (seenStatuses.has(state)) {
        error(path, `${field}.ignoreJiraStates.${row}`,
          `Jira status '${state}' is both mapped and ignored. A status must appear in either statusMap or ignoreJiraStates, not both.`);
      }
    }
  });

  const creation = mapping.createInAdo;
  if (!creation.enabled) {
    return;
  }
  if (isBlank(creation.jiraLabel) || /\s/.test(creation.jiraLabel)) {
    error(`${path}.createInAdo.jiraLabel`, `${field}.createInAdo.jiraLabel`, 'One Jira label without spaces, for example sync-ado.');
  }
  const types = creation.workItemTypes.filter((pair) => !isBlank(pair.jira) || !isBlank(pair.ado));
  if (types.length === 0) {
    error(`${path}.createInAdo.workItemTypes`, `${field}.createInAdo.workItemTypes`,
      'At least one Jira issue type must be mapped to an ADO work item type.');
  }
  const seenTypes = new Set();
  creation.workItemTypes.forEach((pair, row) => {
    if (isBlank(pair.jira) && isBlank(pair.ado)) {
      return;
    }
    const typePath = `${path}.createInAdo.workItemTypes.${pair.jira}`;
    if (isBlank(pair.jira) || isBlank(pair.ado)) {
      error(typePath, `${field}.createInAdo.workItemTypes.${row}`, 'The issue type and the work item type must not be empty.');
    } else if (seenTypes.has(pair.jira)) {
      error(typePath, `${field}.createInAdo.workItemTypes.${row}.jira`, `'${pair.jira}' is listed more than once.`);
    } else {
      seenTypes.add(pair.jira);
    }
  });
}

function settingName(value, path, error, warning) {
  if (isBlank(value)) {
    error(path, path, 'Name the app setting that holds the secret. The secret itself never goes into the configuration.');
  } else if (!SETTING_NAME.test(value.trim())) {
    warning(path, path, 'This looks like a value, not the name of an app setting. Put the secret into the app setting or Key Vault, and its name here.');
  }
}

function required(value, path, error, message) {
  if (isBlank(value)) {
    error(path, path, message);
  }
}

function isHttpsUrl(value) {
  if (isBlank(value) || !/^https:\/\/[^/\s]+/.test(value)) {
    return false;
  }
  try {
    return new URL(value).protocol === 'https:';
  } catch {
    return false;
  }
}

function pairs(object) {
  return isObject(object) ? Object.entries(object).map(([jira, ado]) => ({ jira, ado: text(ado, '') })) : [];
}

function collectUnknown(object, known, prefix, unknown) {
  for (const key of Object.keys(object)) {
    if (!known.includes(key)) {
      unknown.push(prefix + key);
    }
  }
}

function text(value, fallback) {
  return typeof value === 'string' ? value : fallback;
}

function isBlank(value) {
  return typeof value !== 'string' || value.trim() === '';
}

function isObject(value) {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}
