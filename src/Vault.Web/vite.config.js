import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vite';

const proxy = { '/v1': { target: process.env.VAULT_API_URL || 'http://localhost:5010' } };
const webRoot = fileURLToPath(new URL('../Vault.Api/src/Vault.Api.Web/wwwroot/', import.meta.url));

export default defineConfig(({ mode }) => ({
  server: { proxy },
  preview: { proxy },
  ...(mode === 'backend' && { build: { outDir: webRoot, emptyOutDir: true } }),
}));
