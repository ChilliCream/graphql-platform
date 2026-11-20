import path from "node:path";
import type { NextConfig } from "next";
import { PHASE_DEVELOPMENT_SERVER } from "next/constants";
import createMDX from "@next/mdx";
import { DEFAULT_LOCALE, resolveSite } from "./src/i18n/config.mjs";
import { liveStringSets } from "./src/i18n/translations.mjs";
import { rehypePluginSpecs, remarkPluginSpecs } from "./src/mdx-plugins";

const exportToc = path.resolve(process.cwd(), "src/recma/exportToc.mjs");

const stringsLoader = path.resolve(process.cwd(), "src/i18n/stringsLoader.mjs");

const site = resolveSite();

/**
 * Routes every string set through the loader that swaps in the translations
 * the build uses. A rule key without a `/` matches by file name.
 */
function stringSetRules(): NonNullable<
  NonNullable<NextConfig["turbopack"]>["rules"]
> {
  return {
    "*.strings.ts": {
      loaders: [
        {
          loader: stringsLoader,
          options: {
            locale: site.locale,
            live: liveStringSets(site.locale, process.cwd()),
          },
        },
      ],
      as: "*.ts",
    },
  };
}

function distDir(development: boolean): string | undefined {
  if (development) {
    // A dev server locks its `distDir`, so each locale's server has its own.
    return site.locale === DEFAULT_LOCALE ? undefined : `.next-${site.locale}`;
  }
  // With `output: "export"` a custom `distDir` names the export destination
  // and build artifacts stay in `.next`.
  return site.outputDirectory === "out" ? undefined : site.outputDirectory;
}

function createConfig(phase: string): NextConfig {
  const exportDirectory = distDir(phase === PHASE_DEVELOPMENT_SERVER);

  return {
    output: "export",
    ...(site.basePath ? { basePath: site.basePath } : {}),
    ...(exportDirectory ? { distDir: exportDirectory } : {}),
    ...(site.locale === DEFAULT_LOCALE
      ? {}
      : { turbopack: { rules: stringSetRules() } }),
    images: {
      unoptimized: true,
    },
    pageExtensions: ["ts", "tsx", "md", "mdx"],
    serverExternalPackages: [
      "rehype-mermaid",
      "mermaid-isomorphic",
      "playwright",
      "playwright-core",
    ],
  };
}

const withMDX = createMDX({
  extension: /\.(md|mdx)$/,
  options: {
    format: "mdx",
    remarkPlugins: [...remarkPluginSpecs],
    rehypePlugins: [...rehypePluginSpecs],
    recmaPlugins: [exportToc],
  },
});

export default function config(phase: string): NextConfig {
  return withMDX(createConfig(phase));
}
