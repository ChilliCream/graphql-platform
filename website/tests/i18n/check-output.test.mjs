import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { listSiteRoutes } from "../../scripts/built-pages.mjs";
import { checkOutput } from "../../scripts/i18n/check-output.mjs";
import { resolveSite } from "../../src/i18n/config.mjs";

const SWITCH_OFF = { siteUrl: "https://chillicream.com" };
const PREFIXED = { ...SWITCH_OFF, publishZhCn: "true" };
const STANDALONE = { ...PREFIXED, zhCnUrl: "https://chillicream.cn" };

const STRINGS = 'export default {\n  title: "Title",\n};\n';
const DOCUMENT = "---\ntitle: Title\n---\n\nBody\n";
const NOTICE = "<p data-translation-notice>尚未翻译</p>";
const ENGLISH_BODY = '<div lang="en" data-untranslated-body>Body</div>';
const ENGLISH_SWITCHER =
  '<a lang="en" hrefLang="en" data-language-switcher href="https://chillicream.com/pricing">English</a>';
const REDIRECT =
  '<!DOCTYPE html><html id="__next_error__"><head></head><body><script>"NEXT_REDIRECT;replace;/platform/release-safety;308;"</script></body></html>';

/**
 * A project with five routes. `/blog` and the post are translated, `/`,
 * `/pricing` and the pricing variant, which consolidates to `/pricing`, are
 * not.
 */
const SOURCES = {
  "app/page.tsx": "",
  "app/blog/page.tsx": "",
  "app/blog/page.strings.ts": STRINGS,
  "app/blog/page.strings.zh-cn.ts": STRINGS,
  "app/blog/[...slug]/page.tsx": "",
  "app/(content)/pricing/page.tsx": "",
  "app/(content)/pricing/plans/page.tsx": "",
  "app/(content)/platform/continuous-integration/page.tsx": "",
  "content/blog/2024-01-01-post.md": DOCUMENT,
  "content-zh-cn/blog/2024-01-01-post.md": DOCUMENT,
  "src/components/MobileDrawer.strings.ts":
    'export default {\n  close: "Close menu",\n};\n',
  "src/components/MobileDrawer.strings.zh-cn.ts":
    'import type source from "./MobileDrawer.strings";\n\nexport default {\n  close: "关闭菜单",\n} satisfies typeof source;\n',
};

/** A script of the client JavaScript of each site, with a string it ships. */
const ENGLISH_SCRIPT = 'a.exports={close:"Close menu"}';
const CHINESE_SCRIPT = 'a.exports={close:"关闭菜单"}';

const ENGLISH_URL = "https://chillicream.com";

/** The routes of the Chinese sitemap: translated and indexable. */
const ALTERNATE_ROUTES = ["/blog", "/blog/2024-01-01-post"];

function alternatesOf(route, chineseUrl) {
  return {
    en: `${ENGLISH_URL}${route}`,
    "zh-CN": `${chineseUrl}${route}`,
    "x-default": `${ENGLISH_URL}${route}`,
  };
}

function feedLink(chineseUrl) {
  return `<link rel="alternate" type="application/rss+xml" href="${chineseUrl}/blog/rss.xml"/>`;
}

/**
 * A built page. `openGraph` is its `og:locale` followed by its alternates,
 * `alternates` its `hreflang` links and `language` the `inLanguage` of its
 * page node. Each is left out when absent. `graph` replaces the graph of
 * the structured data.
 */
function page({
  lang,
  canonical,
  body = "",
  head = "",
  openGraph = [],
  alternates = {},
  language,
  graph = [
    { "@id": `${canonical}#webpage`, url: canonical, inLanguage: language },
  ],
}) {
  const [locale, ...alternateLocales] = openGraph;
  return (
    `<!DOCTYPE html><html lang="${lang}"><head>` +
    (canonical ? `<link rel="canonical" href="${canonical}"/>` : "") +
    Object.entries(alternates)
      .map(
        ([hreflang, href]) =>
          `<link rel="alternate" hrefLang="${hreflang}" href="${href}"/>`,
      )
      .join("") +
    (locale ? `<meta property="og:locale" content="${locale}"/>` : "") +
    alternateLocales
      .map(
        (alternate) =>
          `<meta property="og:locale:alternate" content="${alternate}"/>`,
      )
      .join("") +
    `${head}</head><body>` +
    (language
      ? `<script id="page-structured-data" type="application/ld+json">${JSON.stringify(
          { "@graph": graph },
        )}</script>`
      : "") +
    `${body}</body></html>`
  );
}

/**
 * A page of the English site. While Chinese is published at `chineseUrl` it
 * carries `og:locale` and, for a route of the Chinese sitemap, the
 * alternate-language links.
 */
function englishPage(route, chineseUrl, overrides = {}) {
  return page({
    lang: "en",
    canonical: `${ENGLISH_URL}${route}`,
    language: "en",
    ...(chineseUrl
      ? {
          openGraph: ["en_US"],
          alternates: ALTERNATE_ROUTES.includes(route)
            ? alternatesOf(route, chineseUrl)
            : {},
        }
      : {}),
    ...overrides,
  });
}

/** A page of the Chinese site at `chineseUrl` that is translated. */
function translatedPage(route, chineseUrl, overrides = {}) {
  return page({
    lang: "zh-CN",
    canonical: `${chineseUrl}${route}`,
    openGraph: ["zh_CN", "en_US"],
    alternates: alternatesOf(route, chineseUrl),
    language: "zh-CN",
    head: route === "/blog" ? feedLink(chineseUrl) : "",
    ...overrides,
  });
}

/** A page of the Chinese site that is not translated. */
function untranslatedPage(canonical, overrides = {}) {
  return page({
    lang: "zh-CN",
    canonical,
    openGraph: ["en_US"],
    language: "en",
    body: NOTICE + ENGLISH_BODY,
    ...overrides,
  });
}

function sitemap(urls) {
  return `<urlset>${urls.map((url) => `<url><loc>${url}</loc></url>`).join("")}</urlset>`;
}

function robots(sitemaps) {
  return `User-Agent: *\nAllow: /\n\n${sitemaps.map((url) => `Sitemap: ${url}\n`).join("")}`;
}

/** The web manifest of a site at a path of its origin. */
function manifest(pathname) {
  return JSON.stringify({
    start_url: pathname,
    ...(pathname === "/" ? {} : { scope: pathname }),
  });
}

function feed(urls) {
  return `<rss><channel><link>x</link>${urls.map((url) => `<item><title>t</title><link>${url}</link></item>`).join("")}</channel></rss>`;
}

/**
 * The English site of the project, as the files of its output directory.
 * `chineseUrl` is the URL of the Chinese site while it is published, and
 * `sitemaps` are the sitemaps of the English origin.
 */
function englishOutput(chineseUrl, sitemaps = [`${ENGLISH_URL}/sitemap.xml`]) {
  const url = ENGLISH_URL;
  return {
    "out/index.html": englishPage("/", chineseUrl),
    "out/404.html": page({
      lang: "en",
      openGraph: chineseUrl ? ["en_US"] : [],
    }),
    "out/blog.html": englishPage("/blog", chineseUrl),
    "out/blog/404.html": page({
      lang: "en",
      openGraph: chineseUrl ? ["en_US"] : [],
    }),
    "out/blog/2024-01-01-post.html": englishPage(
      "/blog/2024-01-01-post",
      chineseUrl,
    ),
    "out/pricing.html": englishPage("/pricing", chineseUrl),
    "out/pricing/plans.html": englishPage("/pricing/plans", chineseUrl, {
      canonical: `${url}/pricing`,
    }),
    "out/platform/continuous-integration.html": REDIRECT,
    "out/sitemap.xml": sitemap([
      `${url}/`,
      `${url}/blog`,
      `${url}/blog/2024-01-01-post`,
      `${url}/pricing`,
    ]),
    "out/robots.txt": robots(sitemaps),
    "out/_next/static/chunks/app.js": ENGLISH_SCRIPT,
    "out/blog/opengraph-image-1a2b3c": "card of the blog",
  };
}

/**
 * The Chinese site of the project in the directory `root`, with its sitemap
 * at `sitemapFile`.
 */
function chineseOutput(root, url, sitemapFile) {
  return {
    [`${root}/index.html`]: untranslatedPage(`${ENGLISH_URL}/`),
    [`${root}/404.html`]: page({ lang: "zh-CN", openGraph: ["zh_CN"] }),
    [`${root}/blog.html`]: translatedPage("/blog", url),
    [`${root}/blog/404.html`]: page({ lang: "zh-CN", openGraph: ["zh_CN"] }),
    [`${root}/blog/2024-01-01-post.html`]: translatedPage(
      "/blog/2024-01-01-post",
      url,
    ),
    [`${root}/blog/rss.xml`]: feed([`${url}/blog/2024-01-01-post`]),
    [`${root}/pricing.html`]: untranslatedPage(`${ENGLISH_URL}/pricing`),
    [`${root}/pricing/plans.html`]: untranslatedPage(`${ENGLISH_URL}/pricing`),
    [`${root}/platform/continuous-integration.html`]: REDIRECT,
    [`${root}/manifest.webmanifest`]: manifest(new URL(url).pathname),
    [`${root}/_next/static/chunks/app.js`]: CHINESE_SCRIPT,
    [`${root}/blog/opengraph-image-1a2b3c`]: "card of the blog",
    [sitemapFile]: sitemap([`${url}/blog`, `${url}/blog/2024-01-01-post`]),
  };
}

const PREFIXED_URL = "https://chillicream.com/zh-cn";
const STANDALONE_URL = "https://chillicream.cn";

const PREFIXED_OUTPUT = {
  ...englishOutput(PREFIXED_URL, [
    `${ENGLISH_URL}/sitemap.xml`,
    `${ENGLISH_URL}/sitemap-zh-cn.xml`,
  ]),
  ...chineseOutput("out/zh-cn", PREFIXED_URL, "out/sitemap-zh-cn.xml"),
};

const STANDALONE_OUTPUT = {
  ...englishOutput(STANDALONE_URL),
  ...chineseOutput("out-zh-cn", STANDALONE_URL, "out-zh-cn/sitemap.xml"),
  "out-zh-cn/robots.txt": robots([`${STANDALONE_URL}/sitemap.xml`]),
};

function project(files) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-"));
  for (const [file, content] of Object.entries({ ...SOURCES, ...files })) {
    const absolute = path.join(root, file);
    fs.mkdirSync(path.dirname(absolute), { recursive: true });
    fs.writeFileSync(absolute, content);
  }
  return root;
}

test("the routes of a site leave out the site of another locale under a prefix", async () => {
  const root = project(PREFIXED_OUTPUT);
  const routes = [
    "/",
    "/404",
    "/blog",
    "/blog/2024-01-01-post",
    "/blog/404",
    "/platform/continuous-integration",
    "/pricing",
    "/pricing/plans",
  ];

  assert.deepEqual(
    await listSiteRoutes(root, resolveSite({ ...PREFIXED, locale: "en" })),
    routes,
  );
  assert.deepEqual(
    await listSiteRoutes(root, resolveSite({ ...PREFIXED, locale: "zh-cn" })),
    routes,
  );
});

test("an English output without another locale passes while the switch is off", async () => {
  assert.deepEqual(await checkOutput(project(englishOutput()), SWITCH_OFF), []);
});

test("output of either Chinese layout fails while the switch is off", async () => {
  const problems = await checkOutput(
    project({
      ...englishOutput(),
      ...chineseOutput("out/zh-cn", PREFIXED_URL, "out/sitemap-zh-cn.xml"),
      "out-zh-cn/index.html": "",
    }),
    SWITCH_OFF,
  );

  assert.deepEqual(problems, [
    'out/zh-cn exists, but the locale "zh-cn" is not published.',
    'out/sitemap-zh-cn.xml exists, but the locale "zh-cn" is not published.',
    'out-zh-cn exists, but the locale "zh-cn" is not published.',
  ]);
});

test("an English site that refers to the Chinese site fails while the switch is off", async () => {
  const url = "https://chillicream.com";
  const problems = await checkOutput(
    project({
      ...englishOutput(),
      "out/index.html": page({
        lang: "en",
        canonical: `${url}/`,
        head: `<link rel="alternate" hreflang="zh-CN" href="${url}/zh-cn"/>`,
      }),
      "out/blog.html": page({
        lang: "en",
        canonical: `${url}/blog`,
        body: '<a data-language-switcher href="https://chillicream.cn/blog">简体中文</a>',
      }),
      "out/pricing.html": page({
        lang: "en",
        canonical: `${url}/pricing`,
        body: '<a href="/zh-cn/pricing">简体中文</a>',
      }),
      "out/pricing/plans.html": page({
        lang: "en",
        canonical: `${url}/pricing`,
        openGraph: ["en_US"],
      }),
      "out/sitemap.xml": sitemap([`${url}/`, `${url}/zh-cn/blog`]),
      "out/robots.txt": robots([
        `${url}/sitemap.xml`,
        `${url}/sitemap-zh-cn.xml`,
      ]),
    }),
    SWITCH_OFF,
  );

  assert.deepEqual(problems, [
    'out/sitemap.xml refers to the "zh-cn" site, which is not published.',
    '/: the English page refers to the "zh-cn" site, which is not published.',
    '/blog: the English page refers to the "zh-cn" site, which is not published.',
    '/pricing: the English page refers to the "zh-cn" site, which is not published.',
    '/pricing/plans: the English page refers to the "zh-cn" site, which is not published.',
    "out/robots.txt names the sitemap https://chillicream.com/sitemap-zh-cn.xml, which no published site of its origin has.",
  ]);
});

test("a link to a path of the same name on another host is not a reference to the Chinese site", async () => {
  const problems = await checkOutput(
    project({
      ...englishOutput(),
      "out/pricing.html": page({
        lang: "en",
        canonical: "https://chillicream.com/pricing",
        body: '<a href="https://learn.microsoft.com/zh-cn/dotnet">.NET</a>',
      }),
    }),
    SWITCH_OFF,
  );

  assert.deepEqual(problems, []);
});

test("a Chinese site under a prefix that follows the translation status passes", async () => {
  assert.deepEqual(await checkOutput(project(PREFIXED_OUTPUT), PREFIXED), []);
});

test("a Chinese site on an origin of its own that follows the translation status passes", async () => {
  assert.deepEqual(
    await checkOutput(project(STANDALONE_OUTPUT), STANDALONE),
    [],
  );
});

test("output of the layout that is not configured fails", async () => {
  const problems = await checkOutput(
    project({ ...PREFIXED_OUTPUT, ...STANDALONE_OUTPUT }),
    STANDALONE,
  );

  assert.deepEqual(problems, [
    'out/zh-cn exists, but the "zh-cn" site is built to out-zh-cn.',
    'out/sitemap-zh-cn.xml exists, but the "zh-cn" site is built to out-zh-cn.',
  ]);
});

test("a Chinese site with other routes than the English site fails", async () => {
  const root = project(PREFIXED_OUTPUT);
  fs.rmSync(path.join(root, "out/zh-cn/pricing.html"));
  fs.writeFileSync(path.join(root, "out/zh-cn/extra.html"), "");

  assert.deepEqual(await checkOutput(root, PREFIXED), [
    '/extra: the "zh-cn" site has a route the English site does not have.',
    '/pricing: the "zh-cn" site misses this route of the English site.',
  ]);
});

test("the English sitemap lists no page of the Chinese site while it is published", async () => {
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/sitemap.xml": sitemap([
        "https://chillicream.com/",
        "https://chillicream.com/blog",
        "https://chillicream.com/blog/2024-01-01-post",
        "https://chillicream.com/pricing",
        "https://chillicream.com/zh-cn/pricing",
      ]),
    }),
    PREFIXED,
  );

  assert.deepEqual(problems, [
    "/zh-cn/pricing: the English sitemap lists a route the English site does not have.",
  ]);
});

test("a page that is not translated needs the notice, an English body and the English canonical URL", async () => {
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/zh-cn/pricing.html": untranslatedPage(
        "https://chillicream.com/zh-cn/pricing",
        { lang: "en", body: "" },
      ),
      "out/zh-cn/pricing/plans.html": untranslatedPage(
        "https://chillicream.com/pricing/plans",
        { body: NOTICE + NOTICE + ENGLISH_BODY },
      ),
      "out/zh-cn/index.html": page({ lang: "zh-CN", body: NOTICE }),
      "out/sitemap-zh-cn.xml": sitemap([
        "https://chillicream.com/zh-cn/blog",
        "https://chillicream.com/zh-cn/blog/2024-01-01-post",
        "https://chillicream.com/zh-cn/pricing",
      ]),
    }),
    PREFIXED,
  );

  assert.deepEqual(problems, [
    "/: the page has no canonical link, or more than one.",
    '/pricing: <html lang> is "en", expected "zh-CN".',
    "/pricing: the page is not translated and shows 0 notices, expected 1.",
    '/pricing: the page is not translated and its body is not in one element with data-untranslated-body and lang="en".',
    "/pricing: the page is not translated and its canonical URL is https://chillicream.com/zh-cn/pricing, expected https://chillicream.com/pricing.",
    '/pricing: the page is not translated and is listed in the "zh-cn" sitemap.',
    "/pricing/plans: the page is not translated and shows 2 notices, expected 1.",
    "/pricing/plans: the page is not translated and its canonical URL is https://chillicream.com/pricing/plans, expected https://chillicream.com/pricing.",
  ]);
});

test("the English link of the language switcher does not stand for the English body", async () => {
  const problem =
    'the page is not translated and its body is not in one element with data-untranslated-body and lang="en".';
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      // The body lost its language, and the switcher still has its own.
      "out/zh-cn/pricing.html": untranslatedPage(
        "https://chillicream.com/pricing",
        {
          body: `${ENGLISH_SWITCHER}${NOTICE}<div data-untranslated-body>Body</div>`,
        },
      ),
      // The body lost the element around it.
      "out/zh-cn/pricing/plans.html": untranslatedPage(
        "https://chillicream.com/pricing",
        { body: `${ENGLISH_SWITCHER}${NOTICE}<div>Body</div>` },
      ),
    }),
    PREFIXED,
  );

  assert.deepEqual(problems, [
    `/pricing: ${problem}`,
    `/pricing/plans: ${problem}`,
  ]);
});

test("a page of a site under a prefix links to no page outside of it", async () => {
  const links =
    '<a href="/pricing">Pricing</a><a href="/zh-cn/blog">博客</a><a href="/zh-cn">首页</a>' +
    '<a href="/zh-cn#top">顶部</a><a href="/images/logo.png">Logo</a>' +
    '<a href="//cdn.example.com/x">CDN</a><a href="/zh-cnx">x</a><a href="/pricing">Again</a>';
  const head =
    '<link rel="stylesheet" href="/_next/static/chunks/a.css"/><link rel="manifest" href="/manifest.webmanifest"/>';
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/zh-cn/blog.html": translatedPage("/blog", PREFIXED_URL, {
        head: feedLink(PREFIXED_URL) + head,
        body: links,
      }),
      "out/zh-cn/404.html": page({ lang: "zh-CN", body: links }),
    }),
    PREFIXED,
  );

  const message =
    "these links leave the site under /zh-cn: /manifest.webmanifest, /pricing, /zh-cnx. Link to a page with next/link or the design-system Link.";
  assert.deepEqual(problems, [
    "/404: these links leave the site under /zh-cn: /pricing, /zh-cnx. Link to a page with next/link or the design-system Link.",
    `/blog: ${message}`,
  ]);
});

test("a site on an origin of its own links to its pages from the root", async () => {
  const root = project(STANDALONE_OUTPUT);
  fs.writeFileSync(
    path.join(root, "out-zh-cn/blog.html"),
    translatedPage("/blog", STANDALONE_URL, {
      body: '<a href="/pricing">价格</a>',
    }),
  );

  assert.deepEqual(await checkOutput(root, STANDALONE), []);
});

test("a translated page needs its own canonical URL, no notice and its place in the sitemap", async () => {
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/zh-cn/blog.html": translatedPage("/blog", PREFIXED_URL, {
        canonical: "https://chillicream.com/blog",
        body: NOTICE,
      }),
      "out/zh-cn/blog/2024-01-01-post.html": translatedPage(
        "/blog/2024-01-01-post",
        PREFIXED_URL,
        { alternates: {} },
      ),
      "out/blog/2024-01-01-post.html": englishPage(
        "/blog/2024-01-01-post",
        PREFIXED_URL,
        { alternates: {} },
      ),
      "out/sitemap-zh-cn.xml": sitemap(["https://chillicream.com/zh-cn/blog"]),
    }),
    PREFIXED,
  );

  assert.deepEqual(problems, [
    "/blog: the page is translated and shows the notice.",
    "/blog: the page is translated and its canonical URL is https://chillicream.com/blog, expected https://chillicream.com/zh-cn/blog.",
    '/blog/2024-01-01-post: the page is translated and is missing from the "zh-cn" sitemap.',
  ]);
});

test("a translated variant of a page that is not translated is its own canonical page", async () => {
  const output = {
    ...PREFIXED_OUTPUT,
    "app/(content)/pricing/plans/page.strings.ts": STRINGS,
    "app/(content)/pricing/plans/page.strings.zh-cn.ts": STRINGS,
  };
  const canonical = (url) =>
    checkOutput(
      project({
        ...output,
        "out/zh-cn/pricing/plans.html": translatedPage(
          "/pricing/plans",
          PREFIXED_URL,
          { canonical: url, alternates: {} },
        ),
      }),
      PREFIXED,
    );

  assert.deepEqual(
    await canonical("https://chillicream.com/zh-cn/pricing/plans"),
    [],
  );
  assert.deepEqual(await canonical("https://chillicream.com/zh-cn/pricing"), [
    "/pricing/plans: the page is translated and its canonical URL is https://chillicream.com/zh-cn/pricing, expected https://chillicream.com/zh-cn/pricing/plans.",
  ]);
});

test("a listed redirect route must redirect and a 404 document shows no notice", async () => {
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/zh-cn/platform/continuous-integration.html": page({
        lang: "zh-CN",
      }),
      "out/zh-cn/404.html": page({ lang: "zh-CN", body: NOTICE }),
    }),
    PREFIXED,
  );

  assert.deepEqual(problems, [
    "/404: a 404 document shows the notice of a page that is not translated.",
    "/platform/continuous-integration: the route is listed in REDIRECT_ROUTES, but its page does not redirect.",
  ]);
});

test("a page of the Chinese site loads nothing from another host", async () => {
  const consent =
    '<link rel="preconnect" href="https://consent.cookiebot.com"/>';
  const loads =
    '<img src="https://i.ytimg.com/vi/abcdefghijk/hqdefault.jpg"/>' +
    '<img srcset="/images/a.png 1x, https://avatars.githubusercontent.com/u/1?v=4 2x"/>' +
    '<iframe src="//player.example/embed/abcdefghijk"></iframe>';
  // A link to click, text, code and the React payload request nothing, and
  // neither do the files of the origin itself.
  const harmless =
    "<p>googletagmanager</p>" +
    '<a href="https://raw.githubusercontent.com/ChilliCream/x/main/a.json">GitHub</a>' +
    '<code>&lt;script src="https://www.googletagmanager.com/gtm.js"&gt;</code>' +
    '<script>self.__next_f.push([1,"https://www.youtube-nocookie.com/embed/abcdefghijk"])</script>' +
    '<img src="/images/a.png"/><img src="data:image/gif;base64,AAAA"/>' +
    '<script src="/zh-cn/_next/static/chunks/main.js"></script>';
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/pricing.html": englishPage("/pricing", PREFIXED_URL, {
        head: consent,
        body: loads,
      }),
      "out/zh-cn/pricing.html": untranslatedPage(`${ENGLISH_URL}/pricing`, {
        body: NOTICE + ENGLISH_BODY + loads + harmless,
      }),
      "out/zh-cn/blog.html": translatedPage("/blog", PREFIXED_URL, {
        body: harmless,
      }),
      "out/zh-cn/404.html": page({
        lang: "zh-CN",
        openGraph: ["zh_CN"],
        head: consent,
        body: '<script src="https://www.googletagmanager.com/gtm.js"></script>',
      }),
    }),
    PREFIXED,
  );

  const reason =
    'The "zh-cn" site loads nothing from another host, because its readers cannot rely on one.';
  assert.deepEqual(problems, [
    `/404: the page loads from consent.cookiebot.com, www.googletagmanager.com. ${reason}`,
    `/pricing: the page loads from avatars.githubusercontent.com, i.ytimg.com, player.example. ${reason}`,
  ]);
});

test("the manifest of a site under a prefix starts at the prefix and is scoped to it", async () => {
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/zh-cn/manifest.webmanifest": JSON.stringify({ start_url: "/zh-cn" }),
    }),
    PREFIXED,
  );

  assert.deepEqual(problems, [
    'out/zh-cn/manifest.webmanifest: "scope" is undefined, expected "/zh-cn".',
  ]);
});

test("the manifest of a site at the root of its origin names no scope", async () => {
  const problems = await checkOutput(
    project({
      ...STANDALONE_OUTPUT,
      "out-zh-cn/manifest.webmanifest": JSON.stringify({
        start_url: "/zh-cn",
        scope: "/zh-cn",
      }),
    }),
    STANDALONE,
  );

  assert.deepEqual(problems, [
    'out-zh-cn/manifest.webmanifest: "start_url" is "/zh-cn", expected "/".',
    'out-zh-cn/manifest.webmanifest: "scope" is "/zh-cn", expected undefined.',
  ]);
});

test("both pages of a route of the Chinese sitemap carry the same alternate-language links, and no other page carries one", async () => {
  const links = alternatesOf("/pricing", PREFIXED_URL);
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/blog.html": englishPage("/blog", PREFIXED_URL, { alternates: {} }),
      "out/zh-cn/blog/2024-01-01-post.html": translatedPage(
        "/blog/2024-01-01-post",
        PREFIXED_URL,
        {
          alternates: {
            ...alternatesOf("/blog/2024-01-01-post", PREFIXED_URL),
            "zh-CN": "https://chillicream.com/blog/2024-01-01-post",
          },
        },
      ),
      "out/pricing.html": englishPage("/pricing", PREFIXED_URL, {
        alternates: links,
      }),
      "out/zh-cn/pricing.html": untranslatedPage(
        "https://chillicream.com/pricing",
        { alternates: links },
      ),
    }),
    PREFIXED,
  );

  assert.deepEqual(problems, [
    "/blog: the English page has the alternate-language links none, expected en: https://chillicream.com/blog, x-default: https://chillicream.com/blog, zh-CN: https://chillicream.com/zh-cn/blog.",
    "/pricing: the English page has the alternate-language links en: https://chillicream.com/pricing, x-default: https://chillicream.com/pricing, zh-CN: https://chillicream.com/zh-cn/pricing, expected none.",
    "/blog/2024-01-01-post: the page has the alternate-language links en: https://chillicream.com/blog/2024-01-01-post, x-default: https://chillicream.com/blog/2024-01-01-post, zh-CN: https://chillicream.com/blog/2024-01-01-post, expected en: https://chillicream.com/blog/2024-01-01-post, x-default: https://chillicream.com/blog/2024-01-01-post, zh-CN: https://chillicream.com/zh-cn/blog/2024-01-01-post.",
    "/pricing: the page has the alternate-language links en: https://chillicream.com/pricing, x-default: https://chillicream.com/pricing, zh-CN: https://chillicream.com/zh-cn/pricing, expected none.",
  ]);
});

test("the alternate-language links of a Chinese site on an origin of its own cross the origins", async () => {
  const root = project(STANDALONE_OUTPUT);
  fs.writeFileSync(
    path.join(root, "out/blog.html"),
    englishPage("/blog", PREFIXED_URL),
  );

  assert.deepEqual(await checkOutput(root, STANDALONE), [
    "/blog: the English page has the alternate-language links en: https://chillicream.com/blog, x-default: https://chillicream.com/blog, zh-CN: https://chillicream.com/zh-cn/blog, expected en: https://chillicream.com/blog, x-default: https://chillicream.com/blog, zh-CN: https://chillicream.cn/blog.",
  ]);
});

/** The output of a preview deployment: no alternate link, no sitemap line. */
function previewOutput() {
  const withoutAlternates = (route) => ({
    [`out${route}.html`]: englishPage(route, PREFIXED_URL, { alternates: {} }),
    [`out/zh-cn${route}.html`]: translatedPage(route, PREFIXED_URL, {
      alternates: {},
    }),
  });
  return {
    ...PREFIXED_OUTPUT,
    ...withoutAlternates("/blog"),
    ...withoutAlternates("/blog/2024-01-01-post"),
    "out/robots.txt": "User-Agent: *\nDisallow: /\n\n",
  };
}

test("a preview deployment without alternate-language links and sitemap lines passes", async () => {
  assert.deepEqual(
    await checkOutput(project(previewOutput()), {
      ...PREFIXED,
      noindex: "true",
    }),
    [],
  );
});

test("a preview deployment has no alternate-language link, lists no sitemap and keeps the canonical URLs", async () => {
  const problems = await checkOutput(
    project({
      ...previewOutput(),
      "out/blog.html": englishPage("/blog", PREFIXED_URL),
      "out/zh-cn/pricing.html": untranslatedPage(
        "https://chillicream.com/zh-cn/pricing",
      ),
      "out/robots.txt": robots(["https://chillicream.com/sitemap.xml"]),
    }),
    { ...PREFIXED, noindex: "true" },
  );

  assert.deepEqual(problems, [
    "/blog: the English page has the alternate-language links en: https://chillicream.com/blog, x-default: https://chillicream.com/blog, zh-CN: https://chillicream.com/zh-cn/blog, expected none.",
    "/pricing: the page is not translated and its canonical URL is https://chillicream.com/zh-cn/pricing, expected https://chillicream.com/pricing.",
    "out/robots.txt names the sitemap https://chillicream.com/sitemap.xml, but a preview deployment lists none.",
  ]);
});

test("og:locale and the language of the page node follow the language a page is rendered in", async () => {
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/pricing.html": englishPage("/pricing", PREFIXED_URL, {
        openGraph: [],
        language: "zh-CN",
      }),
      "out/zh-cn/blog.html": translatedPage("/blog", PREFIXED_URL, {
        openGraph: ["en_US"],
        language: "en",
      }),
      "out/zh-cn/pricing.html": untranslatedPage(
        "https://chillicream.com/pricing",
        { openGraph: ["zh_CN", "en_US"], language: "zh-CN" },
      ),
    }),
    PREFIXED,
  );

  assert.deepEqual(problems, [
    '/pricing: the English page has the og:locale "", expected "en_US".',
    '/pricing: the English page has the inLanguage "zh-CN" on its page node, expected "en".',
    '/blog: the page has the og:locale "en_US", expected "zh_CN".',
    '/blog: the page has the og:locale:alternate "", expected "en_US".',
    '/blog: the page has the inLanguage "en" on its page node, expected "zh-CN".',
    '/pricing: the page has the og:locale "zh_CN", expected "en_US".',
    '/pricing: the page has the og:locale:alternate "en_US", expected "".',
    '/pricing: the page has the inLanguage "zh-CN" on its page node, expected "en".',
  ]);
});

test("structured data of a page needs a page node with a language and the canonical URL", async () => {
  const blog = `${PREFIXED_URL}/blog`;
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      // No structured data at all is the state of a 404 document.
      "out/index.html": englishPage("/", PREFIXED_URL, { language: undefined }),
      "out/pricing.html": englishPage("/pricing", PREFIXED_URL, {
        graph: [
          {
            "@id": `${ENGLISH_URL}/pricing#webpage`,
            url: `${ENGLISH_URL}/pricing`,
          },
        ],
      }),
      "out/zh-cn/blog.html": translatedPage("/blog", PREFIXED_URL, {
        graph: [{ "@id": `${blog}#breadcrumb` }],
      }),
      "out/zh-cn/blog/2024-01-01-post.html": translatedPage(
        "/blog/2024-01-01-post",
        PREFIXED_URL,
        {
          graph: [{ "@id": `${blog}#webpage`, url: blog, inLanguage: "zh-CN" }],
        },
      ),
      // A page that is not translated describes the English page.
      "out/zh-cn/pricing.html": untranslatedPage(`${ENGLISH_URL}/pricing`, {
        graph: [
          {
            "@id": `${PREFIXED_URL}/pricing#webpage`,
            url: `${PREFIXED_URL}/pricing`,
            inLanguage: "en",
          },
        ],
      }),
    }),
    PREFIXED,
  );

  assert.deepEqual(problems, [
    '/pricing: the English page has no inLanguage on its page node, expected "en".',
    "/blog: the page has structured data without a page node (#webpage).",
    `/blog/2024-01-01-post: the page has the url "${blog}" on its page node, expected the canonical URL ${blog}/2024-01-01-post.`,
    `/blog/2024-01-01-post: the page has the @id "${blog}#webpage" on its page node, expected the canonical URL ${blog}/2024-01-01-post.`,
    `/pricing: the page has the url "${PREFIXED_URL}/pricing" on its page node, expected the canonical URL ${ENGLISH_URL}/pricing.`,
    `/pricing: the page has the @id "${PREFIXED_URL}/pricing#webpage" on its page node, expected the canonical URL ${ENGLISH_URL}/pricing.`,
  ]);
});

test("a node of the structured data names the page of its @id on one site", async () => {
  const english = `${ENGLISH_URL}/pricing`;
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/zh-cn/pricing.html": untranslatedPage(english, {
        graph: [
          { "@id": `${english}#webpage`, url: english, inLanguage: "en" },
          // The url of another page, and of the same page on the same site.
          {
            "@id": `${english}#offer`,
            url: `${PREFIXED_URL}/blog`,
            itemOffered: { "@id": `${english}#product`, url: english },
          },
          {
            "@id": `${english}#service`,
            url: `${PREFIXED_URL}/pricing`,
            provider: {
              "@id": `${ENGLISH_URL}/blog#blog`,
              url: `${PREFIXED_URL}/blog`,
            },
          },
        ],
      }),
    }),
    PREFIXED,
  );

  const message = (url, id) =>
    `/pricing: the page has the url "${url}" on the node ${id} of its structured data, which is the page of that @id on the other site. Build the url of a route with canonicalUrl(), as schemaId() does.`;
  assert.deepEqual(problems, [
    message(`${PREFIXED_URL}/pricing`, `${english}#service`),
    message(`${PREFIXED_URL}/blog`, `${ENGLISH_URL}/blog#blog`),
  ]);
});

test("the client JavaScript of each site ships the strings of its own locale only", async () => {
  const problems = (files) =>
    checkOutput(project({ ...PREFIXED_OUTPUT, ...files }), PREFIXED);

  // Both catalogs in the Chinese site, and the English one alone.
  assert.deepEqual(
    await problems({
      "out/zh-cn/_next/static/chunks/app.js": CHINESE_SCRIPT + ENGLISH_SCRIPT,
    }),
    [
      'out/zh-cn/_next/static: a script has "Close menu", the string "close" of src/components/MobileDrawer.strings.ts in another locale. A page ships the strings of its own locale only.',
    ],
  );
  assert.deepEqual(
    await problems({ "out/zh-cn/_next/static/chunks/app.js": ENGLISH_SCRIPT }),
    [
      'out/zh-cn/_next/static: no script has "关闭菜单", the string "close" of src/components/MobileDrawer.strings.ts in the "zh-cn" site.',
      'out/zh-cn/_next/static: a script has "Close menu", the string "close" of src/components/MobileDrawer.strings.ts in another locale. A page ships the strings of its own locale only.',
    ],
  );
  assert.deepEqual(
    await problems({
      "out/_next/static/chunks/other.js": CHINESE_SCRIPT,
    }),
    [
      'out/_next/static: a script has "关闭菜单", the string "close" of src/components/MobileDrawer.strings.ts in another locale. A page ships the strings of its own locale only.',
    ],
  );
  // Without a translated string nothing tells the two sites apart.
  assert.deepEqual(
    await problems({
      "src/components/MobileDrawer.strings.zh-cn.ts":
        'import type source from "./MobileDrawer.strings";\n\nexport default {\n  close: "Close menu",\n} satisfies typeof source;\n',
    }),
    [
      "src/components/MobileDrawer.strings.ts and src/components/MobileDrawer.strings.zh-cn.ts have no string that differs, so the client JavaScript of the two sites cannot be told apart. Name another string set of a client component in CLIENT_STRING_SET.",
    ],
  );
});

test("a share card of the Chinese site is the card of the English site", async () => {
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/zh-cn/blog/opengraph-image-1a2b3c": "card with another title",
      "out/zh-cn/pricing/opengraph-image": "card without an English one",
      "out/resources/opengraph-image-4d5e6f": "card of the resources",
    }),
    PREFIXED,
  );
  const hint =
    'is not the share card of the English site. A share card reads its text from the English source: readSourceFrontmatter() for a document, an import of "./page.strings.ts" with the extension for a page.';

  assert.deepEqual(problems, [
    `out/zh-cn/blog/opengraph-image-1a2b3c ${hint}`,
    `out/zh-cn/pricing/opengraph-image ${hint}`,
    "out/zh-cn/resources/opengraph-image-4d5e6f does not exist, and the English site has this share card.",
  ]);
});

test("the English site has exactly the routes of the inventory", async () => {
  const problems = await checkOutput(
    project({
      ...englishOutput(),
      "out/blog/never-exported.html": englishPage("/blog/never-exported"),
      "content/blog/2024-02-02-other.md": DOCUMENT,
      "app/(content)/help/page.tsx": "",
    }),
    SWITCH_OFF,
  );

  assert.deepEqual(problems, [
    "/blog/never-exported: the build exported this route, and the inventory of routes (src/i18n/routes.mjs) does not have it.",
    "/blog/2024-02-02-other: the inventory of routes (src/i18n/routes.mjs) has this route, and the build did not export it.",
    "/help: the inventory of routes (src/i18n/routes.mjs) has this route, and the build did not export it.",
  ]);
});

test("the robots.txt of each origin lists exactly the sitemaps of its sites", async () => {
  const prefixed = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/robots.txt": robots(["https://chillicream.com/sitemap.xml"]),
    }),
    PREFIXED,
  );
  const standalone = await checkOutput(
    project({
      ...STANDALONE_OUTPUT,
      "out/robots.txt": robots([
        "https://chillicream.com/sitemap.xml",
        "https://chillicream.cn/sitemap.xml",
      ]),
      "out-zh-cn/robots.txt": robots([]),
    }),
    STANDALONE,
  );

  assert.deepEqual(prefixed, [
    "out/robots.txt does not name the sitemap https://chillicream.com/sitemap-zh-cn.xml.",
  ]);
  assert.deepEqual(standalone, [
    "out/robots.txt names the sitemap https://chillicream.cn/sitemap.xml, which no published site of its origin has.",
    "out-zh-cn/robots.txt does not name the sitemap https://chillicream.cn/sitemap.xml.",
  ]);
});

test("the Chinese feed lists translated posts only, and only the blog index links to it", async () => {
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "content/blog/2024-02-02-other.md": DOCUMENT,
      "out/blog/2024-02-02-other.html": englishPage(
        "/blog/2024-02-02-other",
        PREFIXED_URL,
      ),
      "out/zh-cn/blog/2024-02-02-other.html": untranslatedPage(
        `${ENGLISH_URL}/blog/2024-02-02-other`,
      ),
      "out/zh-cn/blog/rss.xml": feed([
        "https://chillicream.com/zh-cn/blog/2024-01-01-post",
        "https://chillicream.com/zh-cn/blog/2024-02-02-other",
        "https://chillicream.com/blog/2024-01-01-post",
      ]),
      "out/zh-cn/blog.html": translatedPage("/blog", PREFIXED_URL, {
        head: "",
      }),
      "out/zh-cn/404.html": page({
        lang: "zh-CN",
        head: feedLink(PREFIXED_URL),
      }),
    }),
    PREFIXED,
  );

  const rule =
    'Only the blog index links to the feed of the "zh-cn" site, while the feed has an item.';
  assert.deepEqual(problems, [
    "out/zh-cn/blog/rss.xml lists https://chillicream.com/zh-cn/blog/2024-02-02-other, which is not translated.",
    "out/zh-cn/blog/rss.xml lists https://chillicream.com/blog/2024-01-01-post, which is not a page of https://chillicream.com/zh-cn.",
    `/404: the page links to the feeds [https://chillicream.com/zh-cn/blog/rss.xml], expected []. ${rule}`,
    `/blog: the page links to the feeds [], expected [https://chillicream.com/zh-cn/blog/rss.xml]. ${rule}`,
  ]);
});

test("the blog index of a Chinese site with an empty feed does not link to it", async () => {
  const output = {
    ...PREFIXED_OUTPUT,
    "out/zh-cn/blog/rss.xml": feed([]),
  };
  const withoutFeed = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-"));
  fs.cpSync(project(output), withoutFeed, { recursive: true });
  fs.rmSync(path.join(withoutFeed, "out/zh-cn/blog/rss.xml"));

  const rule =
    'Only the blog index links to the feed of the "zh-cn" site, while the feed has an item.';
  const linked = `/blog: the page links to the feeds [https://chillicream.com/zh-cn/blog/rss.xml], expected []. ${rule}`;
  assert.deepEqual(await checkOutput(project(output), PREFIXED), [linked]);
  assert.deepEqual(await checkOutput(withoutFeed, PREFIXED), [
    "out/zh-cn/blog/rss.xml does not exist.",
    linked,
  ]);
});

test("a Chinese site has no llms file and no Markdown sidecar, and the IndexNow manifest names none of its pages", async () => {
  const manifest = (urls) =>
    JSON.stringify(Object.fromEntries(urls.map((url) => [url, "hash"])));
  const prefixed = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/llms.txt": "",
      "out/blog.md": "",
      "out/zh-cn/llms.txt": "",
      "out/zh-cn/docs/llms-full.txt": "",
      "out/zh-cn/blog.md": "",
      "out/indexnow-manifest.json": manifest([
        "https://chillicream.com/blog",
        "https://chillicream.com/zh-cn/blog",
      ]),
    }),
    PREFIXED,
  );
  const standalone = await checkOutput(
    project({
      ...STANDALONE_OUTPUT,
      "out-zh-cn/.well-known/agent-skills/nitro/SKILL.md": "",
      "out-zh-cn/index.md": "",
      "out/indexnow-manifest.json": manifest([
        "https://chillicream.com/blog",
        "https://chillicream.cn/blog",
      ]),
    }),
    STANDALONE,
  );

  const rule =
    'exists, but the "zh-cn" site has no llms file and no Markdown sidecar.';
  assert.deepEqual(prefixed, [
    `out/zh-cn/blog.md ${rule}`,
    `out/zh-cn/docs/llms-full.txt ${rule}`,
    `out/zh-cn/llms.txt ${rule}`,
    'out/indexnow-manifest.json names https://chillicream.com/zh-cn/blog, a page of the "zh-cn" site.',
  ]);
  assert.deepEqual(standalone, [
    `out-zh-cn/index.md ${rule}`,
    'out/indexnow-manifest.json names https://chillicream.cn/blog, a page of the "zh-cn" site.',
  ]);
});
