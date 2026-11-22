import fs from "node:fs";
import path from "node:path";
import { isSharedPublicPath, sitePath } from "../i18n/config.mjs";
import {
  CONTENT_DIRECTORY,
  documentRoute,
  isCollection,
  routeDocument,
} from "../i18n/documents.mjs";

// The collections whose pages link to each other with relative Markdown links.
const CONTENT_ROOTS = ["content/docs", "content/blog", "content/videos"];
const RULE_ID = "remark-rewrite-md-links";
const REDIRECTS_FILE = "nginx/conf.d/redirects.conf";
const REDIRECT_RULE =
  /^rewrite\s+"?(\^[^"\s]+)"?\s+(\/\S*)\s+(?:permanent|redirect);/;
const PAGE_FILE_RE = /^page\.(tsx?|jsx?|mdx?)$/;

export default function remarkRewriteMdLinks() {
  return (tree, file) => {
    const sourcePath = file?.path;
    if (!sourcePath) {
      return;
    }

    const sourceDir = path.dirname(sourcePath);
    const cwd = file.cwd ?? process.cwd();
    const appDir = path.join(cwd, "app");

    // Pages authored under content/ must use relative markdown links, not
    // hard-coded root-absolute /blog/, /docs/, or /videos/ URLs.
    const sourceRel = path.relative(cwd, sourcePath).split(path.sep).join("/");
    const sourceUnderContent = CONTENT_ROOTS.some(
      (r) => sourceRel === r || sourceRel.startsWith(`${r}/`),
    );

    const publicDir = path.join(cwd, "public");

    // A reference definition (`[id]: ./page.md`) is the target of the
    // references that name it and is resolved like them: as an image when
    // only images use it, as a link otherwise.
    const references = { linkReference: new Set(), imageReference: new Set() };
    walk(tree, (node) => references[node.type]?.add(node.identifier));
    const isImageDefinition = (node) =>
      node.type === "definition" &&
      references.imageReference.has(node.identifier) &&
      !references.linkReference.has(node.identifier);

    walk(tree, (node) => {
      const isImage = node.type === "image" || isImageDefinition(node);
      const isLink =
        node.type === "link" || (node.type === "definition" && !isImage);
      if ((!isLink && !isImage) || typeof node.url !== "string") {
        return;
      }

      // A fragment alone stays in its document.
      if (node.url.startsWith("#")) {
        return;
      }

      // An absolute or protocol-relative URL is checked when it leads into
      // the site, where a build of another locale renders it as a link to
      // its own page. It is written as it is. Every other one is external.
      if (/^([a-z][a-z0-9+.-]*:|\/\/)/i.test(node.url)) {
        const target = sitePath(node.url);
        if (target !== null) {
          checkRooted(target, false);
        }
        return;
      }

      if (node.url.startsWith("/")) {
        checkRooted(node.url, true);
        return;
      }

      // Relative reference that resolves into public/ — rewrite to a rooted
      // URL (e.g. "../../../public/image.png" -> "/image.png"). Applies to both
      // links and image sources.
      const publicUrl = rewritePublicAsset(
        node.url,
        sourceDir,
        publicDir,
        cwd,
        file,
        node,
      );
      if (publicUrl !== null) {
        node.url = publicUrl;
        return;
      }

      const match = /^([^#?]+\.mdx?)(\?[^#]*)?(#.*)?$/i.exec(node.url);
      if (!match) {
        return;
      }

      const [, filePart, query = "", fragment = ""] = match;
      const absResolved = path.resolve(sourceDir, filePart);

      // A translation may still link to a file that moved after it was
      // made. Such a link follows the redirect of the old route, checked
      // below. Everywhere else a missing file is a broken link.
      const missing = !fs.existsSync(absResolved);
      if (missing && !file.data?.translation) {
        file.fail(
          `Broken markdown link "${node.url}" — file not found at ${path.relative(cwd, absResolved)}`,
          node,
          RULE_ID,
        );
      }

      const rel = path.relative(cwd, absResolved).split(path.sep).join("/");
      const route = documentRoute(rel);
      if (route === null) {
        file.fail(
          `Markdown link "${node.url}" resolves to ${rel}, which is no document of a route under ${CONTENT_DIRECTORY}/`,
          node,
          RULE_ID,
        );
      }

      node.url = missing ? redirected(route) : `${route}${query}${fragment}`;

      // The target of the redirects with the query and the fragment of the
      // link, as a browser follows a redirect: a fragment of the target
      // replaces the one of the link, and the queries are joined.
      function redirected(url) {
        const target = redirectTarget(cwd, appDir, url);
        if (target === null) {
          file.fail(
            `Broken markdown link "${node.url}" — file not found at ${path.relative(cwd, absResolved)}, and the redirects of ${url} in ${REDIRECTS_FILE} do not lead to a page`,
            node,
            RULE_ID,
          );
        }
        const [, targetPath, targetQuery = "", targetFragment = ""] =
          /^([^#?]*)(\?[^#]*)?(#.*)?$/.exec(target);
        const joinedQuery =
          targetQuery && query
            ? `${targetQuery}&${query.slice(1)}`
            : targetQuery || query;
        return `${targetPath}${joinedQuery}${targetFragment || fragment}`;
      }

      /**
       * Checks a root-relative target: a file of public/ exists, and a link
       * to a page names a route that a document or a page in app/ renders.
       * `authored` is false for a target that was written as an absolute
       * URL, which the rule for relative links does not cover.
       */
      function checkRooted(target, authored) {
        const pathPart = target.split(/[#?]/, 1)[0];
        const segments = pathPart.split("/").filter(Boolean);
        const inPublic = fs
          .statSync(path.join(publicDir, ...segments), {
            throwIfNoEntry: false,
          })
          ?.isFile();

        // A file of public/ is served as it is and is no page. The inventory
        // of public/ decides, because a site under a prefix resolves the
        // link with it.
        if (isSharedPublicPath(pathPart)) {
          if (!inPublic) {
            file.fail(
              `Broken link "${node.url}" — file not found at public${pathPart}`,
              node,
              RULE_ID,
            );
          }
          return;
        }
        if (inPublic) {
          file.fail(
            `The link "${node.url}" leads to public${pathPart}, which is not listed in SHARED_PUBLIC_FILES (src/i18n/config.mjs). Add it, so the link resolves at the root of the origin`,
            node,
            RULE_ID,
          );
        }
        if (!isLink) {
          file.fail(
            `Broken image "${node.url}" — file not found at public${pathPart}`,
            node,
            RULE_ID,
          );
        }

        // Forbid root-absolute /blog/, /docs/, and /videos/ links in content
        // pages. Authors must link relatively so the URLs stay verifiable and
        // survive restructuring (the relative target is rewritten above).
        if (
          authored &&
          sourceUnderContent &&
          (segments[0] === "blog" ||
            segments[0] === "docs" ||
            (segments[0] === "videos" && segments.length > 1))
        ) {
          file.fail(
            `Root-absolute link "${node.url}" is not allowed in content pages — ` +
              `use a relative markdown link to the target file instead`,
            node,
            RULE_ID,
          );
        }

        if (!routeExists(cwd, appDir, pathPart)) {
          file.fail(
            `Broken link "${node.url}" — no document under ${CONTENT_DIRECTORY}/ and no page in app/ renders ${pathPart}`,
            node,
            RULE_ID,
          );
        }
      }
    });
  };
}

/**
 * The page the site redirects a route to that has no page anymore, from the
 * `rewrite` rules nginx serves. Redirects are followed until a route with a
 * page is reached. `null` when no rule matches, when the redirects end at a
 * route without a page, or when they run in a circle.
 */
function redirectTarget(cwd, appDir, url) {
  const file = path.join(cwd, REDIRECTS_FILE);
  if (!fs.existsSync(file)) {
    return null;
  }
  const rules = fs
    .readFileSync(file, "utf8")
    .split("\n")
    .map((line) => REDIRECT_RULE.exec(line))
    .filter(Boolean)
    .map(([, pattern, target]) => ({ pattern: new RegExp(pattern), target }));

  const visited = new Set([url]);
  for (let current = url; ;) {
    const rule = rules.find(({ pattern }) => pattern.test(current));
    if (!rule) {
      return null;
    }
    const match = rule.pattern.exec(current);
    const next = rule.target.replace(
      /\$(\d)/g,
      (_, group) => match[group] ?? "",
    );
    if (visited.has(next)) {
      return null;
    }
    if (routeExists(cwd, appDir, next)) {
      return next;
    }
    visited.add(next);
    current = next;
  }
}

/**
 * Whether a root-relative route has a page: a document of a collection, by
 * the mapping the loaders use, or a page in `app/`. Below a collection a
 * dynamic segment renders the documents and nothing else, so only a literal
 * page counts there.
 */
function routeExists(cwd, appDir, route) {
  const pathPart = route.split(/[#?]/, 1)[0];
  const segments = pathPart.split("/").filter(Boolean);
  return (
    routeDocument(pathPart, cwd) !== null ||
    appRouteExists(appDir, segments, !isCollection(segments[0]))
  );
}

/**
 * Resolve a relative URL against the source file and, if it lands inside
 * public/, return its rooted URL (path relative to public/, with a leading
 * "/"). Returns null when the target is outside public/ so the caller can fall
 * through to other handling. Fails the build for a public/ path that doesn't
 * exist on disk.
 */
function rewritePublicAsset(url, sourceDir, publicDir, cwd, file, node) {
  const m = /^([^#?]+)([#?].*)?$/.exec(url);
  if (!m) {
    return null;
  }

  const [, filePart, suffix = ""] = m;
  const absResolved = path.resolve(sourceDir, filePart);
  const relToPublic = path.relative(publicDir, absResolved);

  // Outside public/ (escapes upward or onto another drive) — not our concern.
  if (relToPublic.startsWith("..") || path.isAbsolute(relToPublic)) {
    return null;
  }

  if (!fs.existsSync(absResolved)) {
    file.fail(
      `Broken asset link "${url}" — file not found at ${path.relative(cwd, absResolved)}`,
      node,
      RULE_ID,
    );
    return null;
  }

  const urlPath = relToPublic.split(path.sep).join("/");
  return `/${urlPath}${suffix}`;
}

function appRouteExists(appDir, segments, dynamic) {
  if (!fs.existsSync(appDir)) {
    return false;
  }
  return resolveSegments(appDir, segments, dynamic);
}

function resolveSegments(dir, segments, dynamic) {
  let entries;
  try {
    entries = fs.readdirSync(dir, { withFileTypes: true });
  } catch {
    return false;
  }

  if (segments.length === 0) {
    if (entries.some((e) => e.isFile() && PAGE_FILE_RE.test(e.name))) {
      return true;
    }
    // Route groups are transparent: descend without consuming a segment.
    for (const entry of entries) {
      if (!entry.isDirectory()) continue;
      if (entry.name.startsWith("(") && entry.name.endsWith(")")) {
        if (resolveSegments(path.join(dir, entry.name), segments, dynamic)) {
          return true;
        }
      }
    }
    return false;
  }

  const [head, ...rest] = segments;

  for (const entry of entries) {
    if (!entry.isDirectory()) continue;
    const name = entry.name;
    const sub = path.join(dir, name);

    if (name === head) {
      if (resolveSegments(sub, rest, dynamic)) return true;
    } else if (name.startsWith("(") && name.endsWith(")")) {
      // Route group: transparent, does not consume a segment.
      if (resolveSegments(sub, segments, dynamic)) return true;
    } else if (
      dynamic &&
      name.startsWith("[") &&
      name.endsWith("]") &&
      !name.startsWith("[...") &&
      !name.startsWith("[[...")
    ) {
      // Dynamic single segment. Catch-all routes are intentionally ignored.
      if (resolveSegments(sub, rest, dynamic)) return true;
    }
  }

  return false;
}

function walk(node, fn) {
  fn(node);
  if (Array.isArray(node.children)) {
    for (const child of node.children) {
      walk(child, fn);
    }
  }
}
