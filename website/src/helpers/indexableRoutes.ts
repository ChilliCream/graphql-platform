import fs from "node:fs";
import path from "node:path";
import {
  AUTHOR_PROFILES,
  AUTHORS_PATH,
  authorPageUrl,
} from "@/src/data/authors";
import { POSTS_PER_PAGE } from "@/src/helpers/blogPaging";
import {
  BLOG_ROOT,
  blogUrlForStem,
  listBlogPosts,
} from "@/src/helpers/blogPaths";
import { listBlogPostSummaries } from "@/src/helpers/blogPosts";
import {
  COMPARISON_COLLECTION,
  COMPARISON_ROOT,
  listComparisons,
  listComparisonSummaries,
} from "@/src/helpers/comparisonCollection";
import { urlForEntry } from "@/src/helpers/contentCollection";
import { listVideos, VIDEOS_PATH } from "@/src/helpers/videos";
import { routeDocument } from "@/src/i18n/documents.mjs";
import { REDIRECT_ROUTES } from "@/src/i18n/translations.mjs";

export interface IndexableRoute {
  /** Path of the route without base path, e.g. `/pricing`. */
  readonly path: string;
  /**
   * Absolute path of the English Markdown file of the route. Its history, or
   * that of its translation, dates the route. Absent for a route without a
   * verifiable modification date.
   */
  readonly file?: string;
  /**
   * Absolute path of the English Markdown file a page of the `(content)`
   * group renders (legal, licensing). The English sitemap gives such a page
   * no date. The sitemap of another locale dates it by its translation.
   */
  readonly document?: string;
}

// Marketing / legal / product pages live in the `(content)` route group, so
// their on-disk folder names map 1:1 to URL paths (the group itself is elided).
const CONTENT_PAGES_ROOT = path.join(process.cwd(), "app", "(content)");
const DOCS_CONTENT_ROOT = path.join(process.cwd(), "content", "docs");

// Pages that exist for a user flow but should not be indexed.
const EXCLUDED_PATHS = new Set([
  "/benchmarks/graphql-federation/synthetic",
  "/benchmarks/graphql-federation/burst-traffic",
  "/services/support/thank-you",
  ...REDIRECT_ROUTES,
]);

/**
 * The routes that are indexable and their own canonical target, in the
 * English site. The sitemap of each locale and the alternate-language links
 * are built from this one list. Throws when a path is listed twice.
 */
export function listIndexableRoutes(): IndexableRoute[] {
  const routes = [
    ...rootPages(),
    ...staticPages(),
    ...docsPages(),
    ...blogArchivePages(),
    ...blogPosts(),
    ...comparisonArchivePages(),
    ...comparisonArticles(),
    ...videoPages(),
    ...authorPages(),
  ];

  const paths = routes.map((route) => route.path);
  if (new Set(paths).size !== paths.length) {
    throw new Error("The indexable routes contain duplicate paths.");
  }

  return routes;
}

// Pages that live outside the `(content)` route group: the homepage and the
// docs hub page. Blog indexes are listed with the other blog archives.
function rootPages(): IndexableRoute[] {
  return [{ path: "/" }, { path: "/docs" }];
}

// These pages carry no file: their visible content commonly lives in
// imported components, so the commit date of `page.tsx` alone is not an
// accurate modification date. A page that renders a Markdown document names
// that document.
function staticPages(): IndexableRoute[] {
  return walk(CONTENT_PAGES_ROOT)
    .filter((file) => path.basename(file) === "page.tsx")
    .map((file) => {
      const rel = path.relative(CONTENT_PAGES_ROOT, path.dirname(file));
      return rel === "" ? "/" : `/${rel.split(path.sep).join("/")}`;
    })
    .filter((urlPath) => !EXCLUDED_PATHS.has(urlPath))
    .map((urlPath) => {
      const document = routeDocument(urlPath, process.cwd());
      return {
        path: urlPath,
        ...(document === null
          ? {}
          : { document: path.join(process.cwd(), document) }),
      };
    });
}

function docsPages(): IndexableRoute[] {
  return walk(DOCS_CONTENT_ROOT)
    .filter((file) => /\.mdx?$/.test(file))
    .map((file) => {
      const parts = path
        .relative(DOCS_CONTENT_ROOT, file)
        .replace(/\.mdx?$/, "")
        .split(path.sep);
      const slug =
        parts[parts.length - 1] === "index" ? parts.slice(0, -1) : parts;
      return { file, slug };
    })
    .filter(({ slug }) => slug.length > 0)
    .map(({ file, slug }) => ({ path: `/docs/${slug.join("/")}`, file }));
}

/** Every indexable, self-canonical blog listing page. */
function blogArchivePages(): IndexableRoute[] {
  return archivePages("/blog", listBlogPostSummaries().length);
}

function blogPosts(): IndexableRoute[] {
  return listBlogPosts().map(({ parsed, rel }) => ({
    path: blogUrlForStem(parsed),
    file: path.join(BLOG_ROOT, rel),
  }));
}

/** Every indexable, self-canonical comparison listing page. */
function comparisonArchivePages(): IndexableRoute[] {
  return archivePages("/comparison", listComparisonSummaries().length);
}

function comparisonArticles(): IndexableRoute[] {
  return listComparisons().map(({ stem, rel }) => ({
    path: urlForEntry(COMPARISON_COLLECTION, stem),
    file: path.join(COMPARISON_ROOT, rel),
  }));
}

function videoPages(): IndexableRoute[] {
  return [
    { path: VIDEOS_PATH },
    ...listVideos().map((video) => ({ path: video.href, file: video.file })),
  ];
}

function authorPages(): IndexableRoute[] {
  return [
    { path: AUTHORS_PATH },
    ...AUTHOR_PROFILES.map((author) => ({ path: authorPageUrl(author) })),
  ];
}

function archivePages(basePath: string, itemCount: number): IndexableRoute[] {
  const routes = [{ path: basePath }];
  const pageCount = Math.ceil(itemCount / POSTS_PER_PAGE);
  for (let page = 2; page <= pageCount; page++) {
    routes.push({ path: `${basePath}/${page}` });
  }
  return routes;
}

function walk(dir: string): string[] {
  if (!fs.existsSync(dir)) {
    return [];
  }
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const full = path.join(dir, entry.name);
    return entry.isDirectory() ? walk(full) : [full];
  });
}
