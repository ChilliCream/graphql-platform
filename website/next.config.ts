import path from "node:path";
import type { NextConfig } from "next";
import { PHASE_DEVELOPMENT_SERVER } from "next/constants";
import createMDX from "@next/mdx";
import { DEFAULT_LOCALE, resolveSite } from "./src/i18n/config.mjs";
import { rehypePluginSpecs, remarkPluginSpecs } from "./src/mdx-plugins";

const exportToc = path.resolve(process.cwd(), "src/recma/exportToc.mjs");

const site = resolveSite();

/**
 * A build of another locale resolves an import to the file with the locale's
 * suffix when it exists. `./Footer.strings` is then `Footer.strings.zh-cn.ts`,
 * and the English file never enters that build. The list replaces the
 * defaults of Turbopack, so it repeats them.
 */
function resolveExtensions(): string[] {
  return [
    `.${site.locale}.ts`,
    ".tsx",
    ".ts",
    ".jsx",
    ".js",
    ".mjs",
    ".json",
    ".node",
  ];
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
  const development = phase === PHASE_DEVELOPMENT_SERVER;
  const exportDirectory = distDir(development);

  return {
    output: "export",
    // A build does not check the route types a dev server of another locale
    // left behind: see tsconfig.build.json.
    typescript: {
      tsconfigPath: development ? "tsconfig.json" : "tsconfig.build.json",
    },
    ...(site.basePath ? { basePath: site.basePath } : {}),
    ...(exportDirectory ? { distDir: exportDirectory } : {}),
    ...(site.locale === DEFAULT_LOCALE
      ? {}
      : { turbopack: { resolveExtensions: resolveExtensions() } }),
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
