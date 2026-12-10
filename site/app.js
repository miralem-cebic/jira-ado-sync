// Starts the page: one store for the configuration, shared by the builder and the setup steps.
import { emptyModel, modelFromConfig, validate } from './config.js';
import { storage } from './dom.js';
import { mountBuilder } from './builder.js';
import { mountSetup } from './setup.js';
import { mountWalkthrough } from './walkthrough.js';

const MODEL_KEY = 'jira-ado-sync.config.v1';

// The Pages workflow copies the example next to the page; a local server at the repository root serves it from config/.
const EXAMPLE_URLS = ['config/config.example.json', '../config/config.example.json'];

async function loadExample() {
  for (const url of EXAMPLE_URLS) {
    try {
      const response = await fetch(url, { cache: 'no-cache' });
      if (response.ok) {
        return modelFromConfig(await response.json()).model;
      }
    } catch {
      // Try the next location.
    }
  }
  return null;
}

function createStore(model) {
  const listeners = [];
  const store = {
    model,
    findings: [],
    errors: 0,
    loadExample,
    subscribe(listener) {
      listeners.push(listener);
    },
    changed() {
      store.findings = validate(store.model);
      store.errors = store.findings.filter((finding) => finding.level === 'error').length;
      storage.write(MODEL_KEY, store.model);
      listeners.forEach((listener) => listener());
    },
  };
  store.findings = validate(model);
  store.errors = store.findings.filter((finding) => finding.level === 'error').length;
  return store;
}

// A saved model is read back through the same import as a pasted configuration, so an old or edited one cannot break
// the page; it is a model, not a configuration, so it is checked for its shape first.
function savedModel() {
  const saved = storage.read(MODEL_KEY, null);
  if (!saved || typeof saved !== 'object' || !Array.isArray(saved.mappings) || !saved.jira || !saved.azureDevOps) {
    return null;
  }
  const base = emptyModel();
  return {
    jira: { ...base.jira, ...pickStrings(saved.jira, base.jira) },
    azureDevOps: { ...base.azureDevOps, ...pickStrings(saved.azureDevOps, base.azureDevOps) },
    features: { ...base.features, ...pickBooleans(saved.features ?? {}, base.features) },
    mappings: saved.mappings.filter((mapping) => mapping && typeof mapping === 'object').map((mapping) => ({
      jiraProject: str(mapping.jiraProject),
      adoProject: str(mapping.adoProject),
      areaPath: str(mapping.areaPath),
      statuses: rows(mapping.statuses),
      ignoreJiraStates: Array.isArray(mapping.ignoreJiraStates) ? mapping.ignoreJiraStates.map(str) : [],
      createInAdo: {
        enabled: mapping.createInAdo?.enabled === true,
        jiraLabel: str(mapping.createInAdo?.jiraLabel),
        workItemTypes: rows(mapping.createInAdo?.workItemTypes),
      },
    })),
  };
}

const str = (value) => (typeof value === 'string' ? value : '');
const rows = (value) => (Array.isArray(value) ? value.filter((row) => row && typeof row === 'object').map((row) => ({ jira: str(row.jira), ado: str(row.ado) })) : []);
const pickStrings = (source, keys) => Object.fromEntries(Object.keys(keys).filter((key) => typeof source[key] === 'string').map((key) => [key, source[key]]));
const pickBooleans = (source, keys) => Object.fromEntries(Object.keys(keys).filter((key) => typeof source[key] === 'boolean').map((key) => [key, source[key]]));

async function start() {
  const model = savedModel() ?? (await loadExample()) ?? emptyModel();
  const store = createStore(model);

  mountWalkthrough(document.querySelector('#how'));
  mountSetup(document.querySelector('#setup'), store);
  mountBuilder(document.querySelector('#configure'), store);
  highlightNavigation();
}

// Marks the link of the section in view.
function highlightNavigation() {
  const links = new Map([...document.querySelectorAll('nav a[href^="#"]')].map((link) => [link.getAttribute('href').slice(1), link]));
  const observer = new IntersectionObserver((entries) => {
    for (const entry of entries) {
      if (entry.isIntersecting) {
        links.forEach((link, id) => link.toggleAttribute('aria-current', id === entry.target.id));
      }
    }
  }, { rootMargin: '-40% 0px -55% 0px' });
  links.forEach((_, id) => {
    const section = document.getElementById(id);
    if (section) {
      observer.observe(section);
    }
  });
}

start();
