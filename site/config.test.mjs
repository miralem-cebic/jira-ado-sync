// Tests of the configuration builder's logic (site/config.js), run with `node --test site/config.test.mjs`.
// The shipped example is the reference: the .NET tests check it against the schema and the loader, so a builder that
// reproduces it exactly writes what the host accepts. The validation mirrors the rules of SyncConfigLoader.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import {
  configFromModel,
  emptyModel,
  modelFromConfig,
  newMapping,
  toAppSettingValue,
  validate,
} from './config.js';

const example = JSON.parse(await readFile(new URL('../config/config.example.json', import.meta.url), 'utf8'));

function exampleModel() {
  return modelFromConfig(example).model;
}

function errorsAt(model, path) {
  return validate(model).filter((finding) => finding.level === 'error' && finding.path === path);
}

test('the shipped example survives a round trip through the builder', () => {
  const { $schema, ...expected } = example;
  assert.deepEqual(configFromModel(exampleModel()), expected);
});

test('the shipped example has no errors', () => {
  assert.deepEqual(validate(exampleModel()).filter((finding) => finding.level === 'error'), []);
});

test('an empty model lists the required fields', () => {
  const paths = validate(emptyModel()).filter((finding) => finding.level === 'error').map((finding) => finding.path);
  for (const path of [
    'jira.siteUrl',
    'jira.apiTokenSetting',
    'jira.accountEmail',
    'jira.serviceAccountId',
    'jira.webhookSecretSetting',
    'azureDevOps.organization',
    'azureDevOps.serviceIdentity',
    'azureDevOps.webhookUserSetting',
    'azureDevOps.webhookPasswordSetting',
    'projectMappings[0]',
    'projectMappings[0].statusMap',
  ]) {
    assert.ok(paths.includes(path), `missing error for ${path}: ${paths.join(', ')}`);
  }
});

test('the Jira site must be an absolute https URL', () => {
  const model = exampleModel();
  model.jira.siteUrl = 'http://your-site.atlassian.net';
  assert.equal(errorsAt(model, 'jira.siteUrl').length, 1);
});

test('pat needs patSetting, and managedIdentity never writes one', () => {
  const model = exampleModel();
  model.azureDevOps.authMode = 'pat';
  model.azureDevOps.patSetting = '';
  assert.equal(errorsAt(model, 'azureDevOps.patSetting').length, 1);

  model.azureDevOps.patSetting = 'ADO_PAT';
  assert.equal(configFromModel(model).azureDevOps.patSetting, 'ADO_PAT');

  model.azureDevOps.authMode = 'managedIdentity';
  assert.equal('patSetting' in configFromModel(model).azureDevOps, false);
});

test('at least one project mapping is required', () => {
  const model = exampleModel();
  model.mappings = [];
  assert.equal(errorsAt(model, 'projectMappings').length, 1);
});

test('a Jira project is mapped once, compared exactly as the loader does', () => {
  const model = exampleModel();
  model.mappings.push({ ...structuredClone(model.mappings[0]), jiraProject: 'proj' });
  assert.equal(errorsAt(model, 'projectMappings[1].jiraProject').length, 0);

  model.mappings[1].jiraProject = 'PROJ';
  assert.equal(errorsAt(model, 'projectMappings[1].jiraProject').length, 1);
});

test('the status map is one-to-one, ADO states compared without case', () => {
  const model = exampleModel();
  model.mappings[0].statuses.push({ jira: 'Review', ado: 'active' });
  assert.equal(errorsAt(model, 'projectMappings[0].statusMap').length, 1);
});

test('a Jira status is listed once in the status map', () => {
  const model = exampleModel();
  model.mappings[0].statuses.push({ jira: 'Done', ado: 'Removed' });
  assert.equal(errorsAt(model, 'projectMappings[0].statusMap.Done').length, 1);
});

test('a status is either mapped or ignored, not both', () => {
  const model = exampleModel();
  model.mappings[0].ignoreJiraStates.push('Done');
  assert.equal(errorsAt(model, 'projectMappings[0]').length, 1);
});

test('an ignored status is listed once', () => {
  const model = exampleModel();
  model.mappings[0].ignoreJiraStates.push('On Hold');
  assert.equal(errorsAt(model, 'projectMappings[0].ignoreJiraStates[2]').length, 1);
});

test('the creation label is one word and at least one issue type is mapped', () => {
  const model = exampleModel();
  model.mappings[0].createInAdo.jiraLabel = 'sync ado';
  model.mappings[0].createInAdo.workItemTypes = [];
  assert.equal(errorsAt(model, 'projectMappings[0].createInAdo.jiraLabel').length, 1);
  assert.equal(errorsAt(model, 'projectMappings[0].createInAdo.workItemTypes').length, 1);
});

test('a disabled creation writes no createInAdo and is not checked', () => {
  const model = exampleModel();
  model.mappings[0].createInAdo = { enabled: false, jiraLabel: '', workItemTypes: [] };
  assert.equal('createInAdo' in configFromModel(model).projectMappings[0], false);
  assert.equal(errorsAt(model, 'projectMappings[0].createInAdo.jiraLabel').length, 0);
});

test('a setting name that looks like a secret is a warning', () => {
  const model = exampleModel();
  model.jira.apiTokenSetting = 'ATATT3xFfGF0aBcD+eFgH/iJkL=';
  const findings = validate(model).filter((finding) => finding.path === 'jira.apiTokenSetting');
  assert.deepEqual(findings.map((finding) => finding.level), ['warning']);
});

test('importing reports the properties the builder does not know', () => {
  const { unknown } = modelFromConfig({ ...example, extra: 1, jira: { ...example.jira, token: 'x' } });
  assert.deepEqual(unknown.sort(), ['extra', 'jira.token']);
});

test('a new mapping starts with the usual statuses and no creation', () => {
  const mapping = newMapping();
  assert.ok(mapping.statuses.length > 0);
  assert.equal(mapping.createInAdo.enabled, false);
});

test('the app setting value is one line and parses back to the same configuration', () => {
  const config = configFromModel(exampleModel());
  const value = toAppSettingValue(config);
  assert.equal(value.includes('\n'), false);
  assert.deepEqual(JSON.parse(value), config);
});

test('rows the form left empty are not written', () => {
  const model = exampleModel();
  model.mappings[0].statuses.push({ jira: '', ado: '  ' });
  model.mappings[0].createInAdo.workItemTypes.push({ jira: '', ado: '' });
  const { $schema, ...expected } = example;
  assert.deepEqual(configFromModel(model), expected);
  assert.deepEqual(validate(model).filter((finding) => finding.level === 'error'), []);
});

test('a missing field of a mapping points at that field', () => {
  const model = exampleModel();
  model.mappings[0].adoProject = '';
  const [finding] = errorsAt(model, 'projectMappings[0]');
  assert.equal(finding.field, 'mappings.0.adoProject');
});
