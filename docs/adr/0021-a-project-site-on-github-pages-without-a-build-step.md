# 21. A project site on GitHub Pages, without a build step

Date: 2026-12-10 · Status: accepted

## Context

How the sync works and how to set it up is spread over the README, `docs/DESIGN.md`, `docs/deployment.md` and twenty
ADRs. The configuration (`SYNC_CONFIG_JSON`, ADR 0014) is written by hand from `config.example.json`, and its mistakes
show only when `--check-config` or the host reads it: a status that is both mapped and ignored, two Jira statuses on one
ADO state, a secret pasted where the name of its app setting belongs. Someone who sets up the sync needs one place to
understand it, follow the steps and write a configuration that starts.

## Decision

1. A static site in `site/`, published by the workflow `Pages` with GitHub Pages at
   `https://miralem-cebic.github.io/jira-ado-sync/` when it changes on `main`. It has three parts: the architecture as a
   step-through of one change, with the engine's order of checks to try; the setup steps as a checklist that fills in
   URLs, projects and the label from the configuration; and a builder for the configuration.
2. Plain HTML, CSS and JavaScript modules: no framework, no package, no build step. The workflow copies the files and
   `config.example.json` and `config.schema.json` into the artifact, and nothing else.
3. The builder's logic is a module without DOM (`site/config.js`). It mirrors the rules of `SyncConfigLoader` and
   `ProjectMapping.Validate` and adds warnings for likely mistakes. `site/config.test.mjs` tests it with the built-in
   `node:test`; CI and the workflow run it. The shipped example is its reference: the .NET tests check that example
   against the schema and the loader, and the builder must reproduce it exactly.
4. Everything stays in the browser. The configuration holds no secrets, the page sends nothing anywhere, and it keeps
   the form and the checklist in `localStorage`. Text is set as text, never as HTML, and a Content Security Policy
   allows only the page's own scripts and styles.
5. The texts follow the README and the design documents; the repository stays the reference.

## Consequences

- One public page explains the sync and leads through the setup, and a configuration that passes the builder's checks
  starts the host. `--check-config` stays the final check before a configuration is applied.
- A change of the loader's rules or of the schema changes `site/config.js` in the same pull request. The round trip of
  the example catches a new or renamed property; a new rule needs its own test there.
- A change of the setup or the architecture updates the page with the documents it follows.
- Node.js runs the builder's tests in CI; it adds no package. The site needs Pages turned on once, with the source
  "GitHub Actions" (Settings, Pages).
- GitHub Pages sets no headers of our own. The Content Security Policy is a `<meta>` element without `unsafe-inline`,
  HSTS comes from the preloaded `github.io` domain, and framing cannot be refused without a header; the page has no
  login and sends nothing, so a framed copy can do no harm. The baseline profile stays `surface: api`: it describes the
  Function, and the site is documentation next to it, not a surface of the product.
