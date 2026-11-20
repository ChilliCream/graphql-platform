import path from "node:path";
import type { NextConfig } from "next";
import { PHASE_DEVELOPMENT_SERVER } from "next/constants";
import createMDX from "@next/mdx";
import {
  DEFAULT_LOCALE,
  localeResolveExtensions,
  resolveSite,
} from "./src/i18n/config.mjs";
import { rehypePluginSpecs, remarkPluginSpecs } from "./src/mdx-plugins";

const exportToc = path.resolve(process.cwd(), "src/recma/exportToc.mjs");

const site = resolveSite();

function distDir(development: boolean): string | undefined {
  if (development) {
    // A dev server locks its `distDir`, so each locale's server has its own.
    return site.locale === DEFAULT_LOCALE ? undefined : `.next-${site.locale}`;
  }
  // A site served under a prefix is exported into the matching directory of
  // `out/`, next to the site at the root. With `output: "export"` a custom
  // `distDir` names the export destination and build artifacts stay in `.next`.
  return site.basePath ? `out${site.basePath}` : undefined;
}

function createConfig(phase: string): NextConfig {
  const exportDirectory = distDir(phase === PHASE_DEVELOPMENT_SERVER);

  return {
    output: "export",
    ...(site.basePath ? { basePath: site.basePath } : {}),
    ...(exportDirectory ? { distDir: exportDirectory } : {}),
    ...(site.locale === DEFAULT_LOCALE
      ? {}
      : {
          turbopack: {
            resolveExtensions: localeResolveExtensions(site.locale),
          },
        }),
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
