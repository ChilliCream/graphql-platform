import { fileURLToPath } from "node:url";
import type { StorybookConfig } from "@storybook/nextjs-vite";
import { devEnvironment } from "../scripts/i18n/outputs.mjs";
import { DEFAULT_LOCALE, LOCALES, isLocale } from "../src/i18n/config.mjs";

// `STORYBOOK_LOCALE` selects the locale of the strings and the typography
// Storybook shows. It is not `NEXT_PUBLIC_SITE_LOCALE`, because the framework
// also loads `next.config.ts` with the environment of the process and keeps
// a cache below its `distDir`, which is an output directory of the site for
// another locale.
const locale = process.env.STORYBOOK_LOCALE ?? DEFAULT_LOCALE;
if (!isLocale(locale)) {
  throw new Error(
    `STORYBOOK_LOCALE must be one of ${Object.keys(LOCALES).join(", ")}. Received: ${JSON.stringify(locale)}`,
  );
}
const localized = locale !== DEFAULT_LOCALE;

const config: StorybookConfig = {
  stories: [
    "../src/design-system/**/*.stories.@(ts|tsx|mdx)",
    "../src/components/**/*.stories.@(ts|tsx|mdx)",
    "../src/nitro/**/*.stories.@(ts|tsx|mdx)",
    "../src/og/**/*.stories.@(ts|tsx|mdx)",
    "../app/**/*.stories.@(ts|tsx|mdx)",
  ],
  staticDirs: [
    "../.storybook/static",
    { from: "../src/og/fonts", to: "/og-fonts" },
  ],
  framework: {
    name: "@storybook/nextjs-vite",
    options: {},
  },
  typescript: {
    reactDocgen: "react-docgen-typescript",
  },
  // A Storybook of another locale also loads that locale's preview file.
  previewAnnotations: (entries = []) =>
    localized
      ? [
          ...entries,
          fileURLToPath(new URL(`./preview-${locale}.ts`, import.meta.url)),
        ]
      : entries,
  async viteFinal(config) {
    const { default: tailwindcss } = await import("@tailwindcss/vite");
    config.plugins = [...(config.plugins ?? []), tailwindcss()];
    if (localized) {
      // As in `next.config.ts`: `./Footer.strings` is the file with the
      // locale's suffix when it exists. The list replaces the defaults of
      // Vite, so it repeats them.
      config.resolve = {
        ...config.resolve,
        extensions: [
          `.${locale}.ts`,
          ".mjs",
          ".js",
          ".mts",
          ".ts",
          ".jsx",
          ".tsx",
          ".json",
        ],
      };
      config.plugins.push({
        name: "site-locale",
        // The stories see the site of the locale's dev server. The framework
        // defines the `NEXT_PUBLIC_` variables of the process in a `config`
        // hook as well, and the hook of a later plugin wins.
        config: () => ({
          define: Object.fromEntries(
            Object.entries(devEnvironment(locale).variables).map(
              ([name, value]) => [`process.env.${name}`, JSON.stringify(value)],
            ),
          ),
        }),
      });
    }
    return config;
  },
};

export default config;
