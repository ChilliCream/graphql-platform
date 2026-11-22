// The decisions of the checks that run against a container
// (`check-nginx.mjs`, `check-hydration.mjs`). They take what a request or a
// browser returned and make no request themselves, so tests can call them.

/**
 * @typedef {object} Served A site as the container serves it.
 * @property {import("../../src/i18n/config.mjs").Site} site
 * @property {string} prefix Path of the site in the container, `""` at the
 *   root.
 */

/**
 * Path in the container of a page of a served site, from its public URL.
 * `null` for a URL that is not a page of the site.
 *
 * @param {string} url
 * @param {Served} served
 */
export function servedPath(url, served) {
  const { origin, pathname } = new URL(url);
  const { basePath } = served.site;
  if (
    origin !== served.site.origin ||
    (pathname !== basePath && !pathname.startsWith(`${basePath}/`))
  ) {
    return null;
  }
  return `${served.prefix}${pathname.slice(basePath.length)}` || "/";
}

/**
 * What is wrong with an alternate-language link (`hreflang`) of a served
 * page, or `null`. A link to a page the container serves must answer 200
 * without a redirect. A link to a page it does not serve, which is an
 * English page seen from a Chinese origin, must be a route of the English
 * output.
 *
 * @param {string} href
 * @param {object} context
 * @param {string | null} context.path Path of the link's target in the
 *   container, `null` when the container does not serve it.
 * @param {number} [context.status] Status the container answers `path` with.
 * @param {import("../../src/i18n/config.mjs").Site} context.english
 * @param {Set<string>} context.englishRoutes Routes of the English output.
 * @returns {string | null}
 */
export function alternateLinkProblem(
  href,
  { path, status, english, englishRoutes },
) {
  if (path !== null) {
    return status === 200
      ? null
      : `the alternate-language link ${href} answers ${status} at ${path}.`;
  }
  const { origin, pathname } = new URL(href);
  return origin === english.origin && englishRoutes.has(pathname)
    ? null
    : `the alternate-language link ${href} is not a page of ${english.outputDirectory}.`;
}

/**
 * What is wrong with the language switcher in one place of a page that was
 * loaded in a browser, the header or the footer. React does not correct an
 * attribute that differs from what it renders while it hydrates in
 * production, and reports no error for it. The DOM then still has the served
 * `href`. The check therefore compares the served links with the `href`
 * React rendered each link with.
 *
 * @param {object} switcher
 * @param {string} switcher.place Where the links are, e.g. `header`.
 * @param {string[]} switcher.expected The links the place must have.
 * @param {string[]} switcher.served `href` of each link of the place in the
 *   served HTML.
 * @param {(string | null)[]} switcher.hydrated The `href` React rendered each
 *   link of the place with after hydration, `null` for a link React did not
 *   hydrate.
 * @returns {string[]}
 */
export function switcherProblems({ place, expected, served, hydrated }) {
  const problems = [];
  if (list(served) !== list(expected)) {
    problems.push(
      `the served language switcher of the ${place} links to ${list(served)}, expected ${list(expected)}.`,
    );
  }
  if (list(hydrated) !== list(served)) {
    problems.push(
      `React renders the language switcher of the ${place} with links to ${list(hydrated)} after hydration, the served HTML has ${list(served)}.`,
    );
  }
  return problems;
}

/**
 * What is wrong with the language switcher of the navigation drawer, which
 * React renders in the browser once the drawer is opened, or `null`.
 *
 * @param {object} switcher
 * @param {string[]} switcher.expected The links the drawer must have.
 * @param {(string | null)[]} switcher.rendered The `href` React rendered each
 *   link of the open drawer with.
 * @returns {string | null}
 */
export function drawerSwitcherProblem({ expected, rendered }) {
  return list(rendered) === list(expected)
    ? null
    : `the language switcher of the open navigation drawer links to ${list(rendered)}, expected ${list(expected)}.`;
}

/** @param {(string | null)[]} links */
function list(links) {
  return (
    links.map((link) => link ?? "a link React did not hydrate").join(" ") ||
    "none"
  );
}
