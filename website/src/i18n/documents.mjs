// Which Markdown file renders which route. The content loaders, the
// translation status and the link resolver all read this one mapping, so a
// file is a document of a route for all of them or for none.
// Plain ESM on node built-ins.
import fs from "node:fs";
import path from "node:path";

/** Directory of the English Markdown content, relative to the project root. */
export const CONTENT_DIRECTORY = "content";

/** Stem of a blog post: `YYYY-MM-DD-slug`. The date is part of the URL. */
export const DATED_STEM = /^(\d{4})-(\d{2})-(\d{2})-(.+)$/;

/** Stem of a video: `YYYY-MM-DD-slug` with a lowercase, hyphenated slug. */
export const VIDEO_STEM = /^(\d{4})-(\d{2})-(\d{2})-[a-z0-9]+(?:-[a-z0-9]+)*$/;

const MARKDOWN = /\.mdx?$/;

/**
 * The files that can hold the document of a route, by the directory of the
 * collection below `content/`, which is also the first segment of its routes.
 * Each function takes the segments of the route below that one and returns
 * the candidates relative to the directory, the first existing one wins.
 *
 * - `docs`: a file at the path of the route, or the index of a directory,
 *   which has the route of the directory alone. `/docs` itself is a TSX page.
 * - `blog` and `comparison`: one segment, a file named after it or the file
 *   of that name in a directory of that name.
 * - `videos`: one segment, a `.md` file named after it.
 * - `legal` and `licensing`: a `.md` file at the path of the route, which a
 *   `page.tsx` renders through `createStaticPage`.
 *
 * @type {Readonly<Record<string, (segments: string[]) => string[]>>}
 */
const COLLECTIONS = Object.freeze({
  docs: (segments) =>
    segments.length === 0 || segments.at(-1) === "index"
      ? []
      : ["", "/index"].flatMap((suffix) =>
          [".md", ".mdx"].map(
            (extension) => `${segments.join("/")}${suffix}${extension}`,
          ),
        ),
  blog: (segments) => articleCandidates(segments, DATED_STEM),
  comparison: (segments) => articleCandidates(segments, /./),
  videos: ([stem, ...rest]) =>
    stem !== undefined && rest.length === 0 && VIDEO_STEM.test(stem)
      ? [`${stem}.md`]
      : [],
  legal: (segments) => pageCandidates(segments),
  licensing: (segments) => pageCandidates(segments),
});

/**
 * @param {string[]} segments
 * @param {RegExp} stemPattern
 */
function articleCandidates([stem, ...rest], stemPattern) {
  return stem !== undefined && rest.length === 0 && stemPattern.test(stem)
    ? [`${stem}.md`, `${stem}.mdx`, `${stem}/${stem}.md`, `${stem}/${stem}.mdx`]
    : [];
}

/** @param {string[]} segments */
function pageCandidates(segments) {
  return segments.length === 0 ? [] : [`${segments.join("/")}.md`];
}

/** The directories of the collections below `content/`. */
export const COLLECTION_NAMES = Object.freeze(Object.keys(COLLECTIONS));

/**
 * Whether routes below a first segment are those of a collection, whose
 * documents decide which of them exist.
 *
 * @param {string | undefined} segment First segment of a route.
 */
export function isCollection(segment) {
  return segment !== undefined && Object.hasOwn(COLLECTIONS, segment);
}

/**
 * The document of a route inside its collection: the path of the Markdown
 * file relative to the directory of the collection, or `null` when the
 * collection has no document for the segments.
 *
 * @param {string} collection Directory of the collection below `content/`.
 * @param {string[]} segments Segments of the route below the collection.
 * @param {string} projectRoot
 * @returns {string | null}
 */
export function collectionDocument(collection, segments, projectRoot) {
  if (!isCollection(collection)) {
    return null;
  }
  return (
    COLLECTIONS[collection](segments).find((candidate) =>
      fs
        .statSync(
          path.join(projectRoot, CONTENT_DIRECTORY, collection, candidate),
          { throwIfNoEntry: false },
        )
        ?.isFile(),
    ) ?? null
  );
}

/**
 * The Markdown document of a route: its file relative to the project root,
 * or `null` for a route that no document renders.
 *
 * @param {string} routePath Path of the route without base path, e.g.
 *   `/docs/nitro/workspaces`.
 * @param {string} projectRoot
 * @returns {string | null}
 */
export function routeDocument(routePath, projectRoot) {
  const [collection, ...segments] = routePath.split("/").filter(Boolean);
  if (collection === undefined) {
    return null;
  }
  const document = collectionDocument(collection, segments, projectRoot);
  return document === null
    ? null
    : `${CONTENT_DIRECTORY}/${collection}/${document}`;
}

/**
 * The route a Markdown file is the document of, by its path alone, or `null`
 * for a file that is no document of a route. The reverse of
 * {@link routeDocument}.
 *
 * @param {string} file Path relative to the project root, with `/` separators.
 * @returns {string | null}
 */
export function documentRoute(file) {
  const [directory, collection, ...rest] = file.split("/");
  if (
    directory !== CONTENT_DIRECTORY ||
    !isCollection(collection) ||
    rest.length === 0 ||
    !MARKDOWN.test(rest.at(-1))
  ) {
    return null;
  }
  const relative = rest.join("/");
  const stem = rest.at(-1).replace(MARKDOWN, "");
  // The segments a file can be the document of: the path of its directory
  // when it is the index or carries the directory's name, and its own path.
  const parent = rest.slice(0, -1);
  const routes = [
    ...(stem === "index" || stem === parent.at(-1) ? [parent] : []),
    [...parent, stem],
  ];
  const segments = routes.find((candidate) =>
    COLLECTIONS[collection](candidate).includes(relative),
  );
  return segments === undefined
    ? null
    : `/${[collection, ...segments].join("/")}`;
}
