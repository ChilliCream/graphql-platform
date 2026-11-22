// For more info, see https://github.com/storybookjs/eslint-plugin-storybook#configuration-flat-config-format
import storybook from "eslint-plugin-storybook";

import { defineConfig, globalIgnores } from "eslint/config";
import nextVitals from "eslint-config-next/core-web-vitals";
import nextTs from "eslint-config-next/typescript";
import { hardcodedCopyConfig } from "./scripts/i18n/eslint-no-hardcoded-copy.mjs";

const eslintConfig = defineConfig([
  ...nextVitals,
  ...nextTs,
  // Override default ignores of eslint-config-next.
  globalIgnores([
    "test-results/**",
    // Default ignores of eslint-config-next:
    ".next/**",
    ".next-*/**",
    "out/**",
    "out-*/**",
    "build/**",
    "storybook-static/**",
    "next-env.d.ts",
  ]),
  ...storybook.configs["flat/recommended"],
  {
    rules: {
      // Guards a Pages Router constraint: `beforeInteractive` belongs in
      // `pages/_document.js`. This site is App Router only, and the rule
      // already exempts files under `app/`, so it only ever fires on
      // components that live in `src/` by convention.
      "@next/next/no-before-interactive-script-outside-document": "off",
      // A leading underscore marks a binding that exists only to be skipped: a
      // marker component's unread props, or a key destructured to omit it.
      "@typescript-eslint/no-unused-vars": [
        "warn",
        { argsIgnorePattern: "^_", varsIgnorePattern: "^_" },
      ],
    },
  },
  {
    // A string set is the default export of its module and nothing else, so
    // a name for the object adds nothing (see docs/website-i18n.md).
    files: ["**/*.strings.ts", "**/*.strings.*.ts"],
    rules: {
      "import/no-anonymous-default-export": "off",
    },
  },
  // Copy belongs in the string set next to a TSX file. While the copy is
  // being extracted, "converted" makes this an error only in a file that
  // has its string set (`Name.strings.ts` next to `Name.tsx`). Once every
  // file is extracted, "all" makes it an error everywhere.
  hardcodedCopyConfig("converted"),
]);

export default eslintConfig;
