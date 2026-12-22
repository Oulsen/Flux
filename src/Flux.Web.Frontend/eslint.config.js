// Correctness and size checks for the SPA (docs/CODING-STANDARDS.md, W5). Every
// finding is a warning, and `npm run lint` passes `--max-warnings 0`, so any of them
// fails CI; svelte-check stays the type gate. Layout is .editorconfig's job, not this one.
import js from '@eslint/js';
import { defineConfig } from 'eslint/config';
import svelte from 'eslint-plugin-svelte';
import globals from 'globals';
import ts from 'typescript-eslint';
import svelteConfig from './svelte.config.js';

/** The same rules at warning, so a finding reports without failing the run. Rules a preset turns off stay off. */
function asWarnings(configs) {
  const off = (level) => level === 'off' || level === 0;
  const warn = (setting) => {
    const [level, ...options] = Array.isArray(setting) ? setting : [setting];
    return off(level) ? setting : ['warn', ...options];
  };

  return [configs].flat().map((config) =>
    config.rules
      ? { ...config, rules: Object.fromEntries(Object.entries(config.rules).map(([rule, setting]) => [rule, warn(setting)])) }
      : config,
  );
}

export default defineConfig(
  ...asWarnings(js.configs.recommended),
  ...asWarnings(ts.configs.recommendedTypeChecked),
  ...asWarnings(svelte.configs.recommended),
  {
    linterOptions: { reportUnusedDisableDirectives: 'warn' },
    languageOptions: {
      globals: { ...globals.browser },
      parserOptions: {
        projectService: true,
        tsconfigRootDir: import.meta.dirname,
        extraFileExtensions: ['.svelte'],
      },
    },
  },
  {
    files: ['**/*.svelte', '**/*.svelte.ts'],
    languageOptions: {
      parserOptions: { parser: ts.parser, svelteConfig },
    },
  },
  {
    // The size limits of C3. A switch counts once, so a message dispatcher is
    // measured by its cases' bodies rather than by how many messages there are.
    rules: {
      complexity: ['warn', { max: 15, variant: 'modified' }],
      'max-depth': ['warn', 3],
      'max-lines-per-function': ['warn', { max: 60, skipBlankLines: true, skipComments: true }],
    },
  },
  {
    // node:test's test() returns a promise the runner tracks itself; awaiting
    // each call would only serialise the file.
    files: ['**/*.test.ts'],
    languageOptions: { globals: { ...globals.node } },
    rules: { '@typescript-eslint/no-floating-promises': 'off' },
  },
  {
    files: ['*.config.js', '*.config.ts'],
    languageOptions: { globals: { ...globals.node } },
  },
  {
    // Untyped JavaScript the tsconfig does not cover: the type-aware rules have
    // nothing to read there and would report every value as `any`.
    files: ['**/*.js'],
    ...ts.configs.disableTypeChecked,
  },
);
