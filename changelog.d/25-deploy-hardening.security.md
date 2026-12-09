- The Deploy workflow reads the values of an installation from environment secrets instead of variables, and
  `deploy-azure.sh` masks the app, host, Key Vault and identity names in GitHub Actions. Run logs of a public
  repository no longer show the configuration, tenant, subscription or names of the installation (#25).
- The Deploy workflow runs from `main` only and runs `scripts/verify.sh` before it deploys; `deploy-azure.sh`
  publishes from the lock files (#49).
- Secrets stay off command lines: `deploy-azure.sh` writes generated secrets to Key Vault through a file and signs the
  check delivery in python3 with the secret in its environment; `replay-poison.py` reads the connection string from
  `AZURE_STORAGE_CONNECTION_STRING` instead of `--connection-string` (#48).
