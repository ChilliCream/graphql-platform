// Which routes the site has, from the files that define them. A page with a
// dynamic segment matches any path, so the routes it is exported for are
// listed here, from the same files and constants its `generateStaticParams`
// reads. The translation status and the link resolver ask this module, and
// `i18n:check-output` compares it with the routes a build exported.
// Plain ESM on node built-ins and gray-matter.
import fs from "node:fs";
import path from "node:path";
import matter from "gray-matter";
import {
  COLLECTION_NAMES,
  CONTENT_DIRECTORY,
  documentRoute,
  routeDocument,
} from "./documents.mjs";

/** Last segment of the routes that prerender a 404 document of a section. */
export const NOT_FOUND_SEGMENT = "404";

/** Number of items on a page of the blog and comparison archives. */
export const ARCHIVE_PAGE_SIZE = 9;

/** The records of the authors, whose slugs are the routes below `/authors`. */
const AUTHORS_FILE = "src/data/authors.json";

/**
 * The numbers of the pages of an archive after its first page.
 *
 * @param {number} itemCount
 * @returns {number[]}
 */
export function archivePageNumbers(itemCount) {
  const pages = Math.ceil(itemCount / ARCHIVE_PAGE_SIZE);
  return Array.from(
    { length: Math.max(0, pages - 1) },
    (_, index) => index + 2,
  );
}

/**
 * The Markdown files of a collection that are documents of a route, as paths
 * relative to the project root, sorted.
 *
 * @param {string} collection Directory of the collection below `content/`.
 * @param {string} projectRoot
 * @returns {string[]}
 */
export function listDocuments(collection, projectRoot) {
  const directory = path.join(projectRoot, CONTENT_DIRECTORY, collection);
  if (!fs.existsSync(directory)) {
    return [];
  }
  return fs
    .readdirSync(directory, { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile())
    .map((entry) =>
      path
        .relative(projectRoot, path.join(entry.parentPath, entry.name))
        .split(path.sep)
        .join("/"),
    )
    .filter((file) => {
      const route = documentRoute(file);
      return route !== null && routeDocument(route, projectRoot) === file;
    })
    .sort();
}

/**
 * The tags of the blog posts with the number of posts that carry each one.
 *
 * @param {string} projectRoot
 * @returns {Map<string, number>}
 */
function blogTags(projectRoot) {
  const tags = new Map();
  for (const file of listDocuments("blog", projectRoot)) {
    const { data } = matter(
      fs.readFileSync(path.join(projectRoot, file), "utf8"),
    );
    const own = Array.isArray(data.tags)
      ? data.tags.filter((tag) => typeof tag === "string" && tag.length > 0)
      : [];
    for (const tag of new Set(own)) {
      tags.set(tag, (tags.get(tag) ?? 0) + 1);
    }
  }
  return tags;
}

/** The archive pages after the first one and the 404 document of a section. */
function archiveRoutes(collection, projectRoot) {
  return [
    ...archivePageNumbers(listDocuments(collection, projectRoot).length).map(
      (page) => `/${collection}/${page}`,
    ),
    `/${collection}/${NOT_FOUND_SEGMENT}`,
  ];
}

/**
 * The routes each page with a dynamic segment is exported for besides the
 * documents it renders, by the path of its `page.tsx`. A page that is not
 * listed has none that anything could ask about, so a new one is added here
 * with what its `generateStaticParams` returns.
 *
 * @type {Readonly<Record<string, (projectRoot: string) => string[]>>}
 */
const DYNAMIC_PAGES = Object.freeze({
  "app/authors/[slug]/page.tsx": (projectRoot) => {
    const file = path.join(projectRoot, AUTHORS_FILE);
    return fs.existsSync(file)
      ? JSON.parse(fs.readFileSync(file, "utf8")).map(
          ({ slug }) => `/authors/${slug}`,
        )
      : [];
  },
  "app/blog/[...slug]/page.tsx": (projectRoot) =>
    archiveRoutes("blog", projectRoot),
  "app/blog/tags/[tag]/page.tsx": (projectRoot) =>
    [...blogTags(projectRoot).keys()].map((tag) => `/blog/tags/${tag}`),
  "app/blog/tags/[tag]/[page]/page.tsx": (projectRoot) =>
    [...blogTags(projectRoot)].flatMap(([tag, count]) =>
      archivePageNumbers(count).map((page) => `/blog/tags/${tag}/${page}`),
    ),
  "app/comparison/[...slug]/page.tsx": (projectRoot) =>
    archiveRoutes("comparison", projectRoot),
  "app/docs/[...slug]/page.tsx": (projectRoot) => {
    const docs = path.join(projectRoot, CONTENT_DIRECTORY, "docs");
    const products = fs.existsSync(docs)
      ? fs
          .readdirSync(docs, { withFileTypes: true })
          .filter((entry) => entry.isDirectory())
          .map((entry) => entry.name)
      : [];
    return [
      `/docs/${NOT_FOUND_SEGMENT}`,
      ...products.map((product) => `/docs/${product}/${NOT_FOUND_SEGMENT}`),
    ];
  },
  // Every route of this page is a video, which is a document.
  "app/videos/[slug]/page.tsx": () => [],
});

/**
 * The `page.tsx` that matches the segments below a directory of `app/`.
 * Literal directories win over route groups, dynamic segments and catch-all
 * segments, in that order.
 *
 * @param {string} projectRoot
 * @param {string} directory
 * @param {string[]} segments
 * @returns {string | null}
 */
function findPage(projectRoot, directory, segments) {
  const absolute = path.join(projectRoot, directory);
  if (!fs.existsSync(absolute)) {
    return null;
  }
  const entries = fs
    .readdirSync(absolute, { withFileTypes: true })
    .filter((entry) => entry.isDirectory())
    .map((entry) => entry.name);
  const within = (names, rest) => {
    for (const name of names) {
      const page = findPage(projectRoot, `${directory}/${name}`, rest);
      if (page !== null) {
        return page;
      }
    }
    return null;
  };
  const groups = entries.filter((name) => /^\(.+\)$/.test(name));

  if (segments.length === 0) {
    const page = `${directory}/page.tsx`;
    return fs.existsSync(path.join(projectRoot, page))
      ? page
      : within(groups, segments);
  }

  const [head, ...rest] = segments;
  const catchAll = entries.find((name) => /^\[\.\.\..+\]$/.test(name));
  return (
    within(
      entries.filter((name) => name === head),
      rest,
    ) ??
    within(groups, segments) ??
    within(
      entries.filter((name) => /^\[[^.].*\]$/.test(name)),
      rest,
    ) ??
    (catchAll ? within([catchAll], []) : null)
  );
}

/**
 * The `page.tsx` that renders a route that is no document, relative to the
 * project root, or `null` when none does. A page without a dynamic segment
 * renders the route it matches. A page with one renders the routes
 * {@link DYNAMIC_PAGES} lists for it and no other path it matches.
 *
 * @param {string} routePath Path of the route without base path.
 * @param {string} projectRoot
 * @returns {string | null}
 */
export function routePage(routePath, projectRoot) {
  const segments = routePath.split("/").filter(Boolean);
  const page = findPage(projectRoot, "app", segments);
  if (page === null || !page.includes("[")) {
    return page;
  }
  if (!Object.hasOwn(DYNAMIC_PAGES, page)) {
    throw new Error(
      `${page} has a dynamic segment and is not listed in DYNAMIC_PAGES (src/i18n/routes.mjs). Add it with the routes its generateStaticParams returns.`,
    );
  }
  const route = `/${segments.join("/")}`;
  return DYNAMIC_PAGES[page](projectRoot).includes(route) ? page : null;
}

/**
 * The routes a `page.tsx` renders that are neither documents nor 404
 * documents: the route a page without a dynamic segment matches, and the
 * routes {@link DYNAMIC_PAGES} lists for a page with one. The copy of these
 * routes is what the `page.strings.ts` next to the page holds.
 *
 * @param {string} page Path of the `page.tsx`, relative to the project root.
 * @param {string} projectRoot
 * @returns {string[]}
 */
export function pageRoutes(page, projectRoot) {
  if (!page.includes("[")) {
    const segments = page
      .split("/")
      .slice(1, -1)
      .filter((segment) => !/^\(.+\)$/.test(segment));
    return [`/${segments.join("/")}`];
  }
  if (!Object.hasOwn(DYNAMIC_PAGES, page)) {
    // Reports the page that is not listed.
    routePage(`/${page.split("/").slice(1, -1).join("/")}`, projectRoot);
    return [];
  }
  return DYNAMIC_PAGES[page](projectRoot).filter(
    (route) => !route.endsWith(`/${NOT_FOUND_SEGMENT}`),
  );
}

/**
 * Every route of the site, sorted: the routes of the pages without a dynamic
 * segment, the routes {@link DYNAMIC_PAGES} lists, and the documents that a
 * page renders. A build exports exactly these and its root 404 document.
 *
 * @param {string} projectRoot
 * @returns {string[]}
 */
export function listRoutes(projectRoot) {
  const app = path.join(projectRoot, "app");
  const pages = fs.existsSync(app)
    ? fs
        .readdirSync(app, { recursive: true, withFileTypes: true })
        .filter((entry) => entry.isFile() && entry.name === "page.tsx")
        .map((entry) =>
          path
            .relative(projectRoot, path.join(entry.parentPath, entry.name))
            .split(path.sep)
            .join("/"),
        )
    : [];
  const routes = new Set();
  for (const page of pages) {
    if (!page.includes("[")) {
      const segments = page
        .split("/")
        .slice(1, -1)
        .filter((segment) => !/^\(.+\)$/.test(segment));
      routes.add(`/${segments.join("/")}`);
    } else if (Object.hasOwn(DYNAMIC_PAGES, page)) {
      DYNAMIC_PAGES[page](projectRoot).forEach((route) => routes.add(route));
    } else {
      // Reports the page that is not listed.
      routePage(`/${page.split("/").slice(1, -1).join("/")}`, projectRoot);
    }
  }
  for (const collection of COLLECTION_NAMES) {
    for (const file of listDocuments(collection, projectRoot)) {
      const route = documentRoute(file);
      if (findPage(projectRoot, "app", route.split("/").filter(Boolean))) {
        routes.add(route);
      }
    }
  }
  return [...routes].sort();
}
