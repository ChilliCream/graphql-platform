import fs from "node:fs";
import path from "node:path";
import {
  DEFAULT_LOCALE,
  isSharedPublicPath,
  readEnvironment,
  sitePath,
} from "../i18n/config.mjs";
import {
  CONTENT_DIRECTORY,
  documentRoute,
  isCollection,
  routeDocument,
} from "../i18n/documents.mjs";
import { routePage } from "../i18n/routes.mjs";

// The collections whose pages link to each other with relative Markdown links.
const CONTENT_ROOTS = ["content/docs", "content/blog", "content/videos"];
const RULE_ID = "remark-rewrite-md-links";
const REDIRECTS_FILE = "nginx/conf.d/redirects.conf";
const REDIRECT_RULE =
  /^rewrite\s+"?(\^[^"\s]+)"?\s+(\/\S*)\s+(?:permanent|redirect);/;

export default function remarkRewriteMdLinks() {
  return (tree, file) => {
    const sourcePath = file?.path;
    if (!sourcePath) {
      return;
    }

    const sourceDir = path.dirname(sourcePath);
    const cwd = file.cwd ?? process.cwd();

    // Pages authored under content/ must use relative markdown links, not
    // hard-coded root-absolute /blog/, /docs/, or /videos/ URLs.
    const sourceRel = path.relative(cwd, sourcePath).split(path.sep).join("/");
    const sourceUnderContent = CONTENT_ROOTS.some(
      (r) => sourceRel === r || sourceRel.startsWith(`${r}/`),
    );

    const publicDir = path.join(cwd, "public");
    const englishBuild =
      (readEnvironment().locale ?? DEFAULT_LOCALE) === DEFAULT_LOCALE;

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
          setDestination(checkRooted(target, false));
          // An image is a file of public/, which every site serves itself.
          // A site of another locale would otherwise load it from the
          // English host.
          if (isImage && !englishBuild) {
            node.url = target;
          }
        }
        return;
      }

      if (node.url.startsWith("/")) {
        setDestination(checkRooted(node.url, true));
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
        file.fail(
          `Broken ${isImage ? "image" : "link"} "${node.url}" — a relative target is a Markdown file under ${CONTENT_DIRECTORY}/ or a file of public/`,
          node,
          RULE_ID,
        );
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

      if (!missing) {
        node.url = `${route}${query}${fragment}`;
        return;
      }
      const moved = redirected(cwd, route, query, fragment);
      if (moved === null) {
        file.fail(
          `Broken markdown link "${node.url}" — file not found at ${path.relative(cwd, absResolved)}, and the redirects of ${route} in ${REDIRECTS_FILE} do not lead to a page`,
          node,
          RULE_ID,
        );
      }
      node.url = moved;

      // The page a link leads to where that is not the link as it is
      // written: the path of an absolute URL, after the redirects of nginx.
      // The check of fragments reads it.
      function setDestination(destination) {
        if (isLink && destination !== null && destination !== node.url) {
          node.data = { ...node.data, destination };
        }
      }

      /**
       * Checks a root-relative target: a file of public/ exists, and a link
       * to a page names a route that a document or a page in app/ renders.
       * `authored` is false for a target that was written as an absolute
       * URL, which the rule for relative links does not cover, and which
       * may name a route that nginx redirects to a page. Returns the path of
       * the page the link leads to, or `null` for a file.
       */
      function checkRooted(target, authored) {
        const [, pathPart, query = "", fragment = ""] =
          /^([^#?]*)(\?[^#]*)?(#.*)?$/.exec(target);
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
          return null;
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

        if (routeExists(cwd, pathPart)) {
          return target;
        }
        const moved = authored
          ? null
          : redirected(cwd, pathPart, query, fragment);
        if (moved === null) {
          file.fail(
            `Broken link "${node.url}" — no document under ${CONTENT_DIRECTORY}/ and no page in app/ renders ${pathPart}` +
              (authored
                ? ""
                : `, and the redirects of ${REDIRECTS_FILE} do not lead to a page`),
            node,
            RULE_ID,
          );
        }
        return moved;
      }
    });
  };
}

/**
 * The page the redirects of a route lead to, with the query and the fragment
 * of the link, as a browser follows a redirect: a fragment of the target
 * replaces the one of the link, and the queries are joined. `null` when the
 * redirects do not lead to a page.
 */
function redirected(cwd, route, query, fragment) {
  const target = redirectTarget(cwd, route);
  if (target === null) {
    return null;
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
 * The page the site redirects a route to that has no page anymore, from the
 * `rewrite` rules nginx serves. Redirects are followed until a route with a
 * page is reached. `null` when no rule matches, when the redirects end at a
 * route without a page, or when they run in a circle.
 */
function redirectTarget(cwd, url) {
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
    if (routeExists(cwd, next)) {
      return next;
    }
    visited.add(next);
    current = next;
  }
}

/**
 * Whether a root-relative route is a link target: a document of a
 * collection, by the mapping the loaders use, or a page in `app/` that is
 * exported for the route. Below a collection a page with a dynamic segment
 * counts for its documents alone: an archive page or a tag archive is no
 * link target.
 */
function routeExists(cwd, route) {
  const pathPart = route.split(/[#?]/, 1)[0];
  if (routeDocument(pathPart, cwd) !== null) {
    return true;
  }
  const page = routePage(pathPart, cwd);
  return (
    page !== null &&
    !(
      page.includes("[") && isCollection(pathPart.split("/").filter(Boolean)[0])
    )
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

function walk(node, fn) {
  fn(node);
  if (Array.isArray(node.children)) {
    for (const child of node.children) {
      walk(child, fn);
    }
  }
}
