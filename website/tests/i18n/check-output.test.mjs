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
const ENGLISH_BODY = '<div lang="en">Body</div>';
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
};

function page({ lang, canonical, body = "", head = "" }) {
  return (
    `<!DOCTYPE html><html lang="${lang}"><head>` +
    (canonical ? `<link rel="canonical" href="${canonical}"/>` : "") +
    `${head}</head><body>${body}</body></html>`
  );
}

function sitemap(urls) {
  return `<urlset>${urls.map((url) => `<url><loc>${url}</loc></url>`).join("")}</urlset>`;
}

function robots(sitemaps) {
  return `User-Agent: *\nAllow: /\n\n${sitemaps.map((url) => `Sitemap: ${url}\n`).join("")}`;
}

/** The English site of the project, as the files of its output directory. */
function englishOutput() {
  const url = "https://chillicream.com";
  const english = (canonical) => page({ lang: "en", canonical });
  return {
    "out/index.html": english(`${url}/`),
    "out/404.html": page({ lang: "en" }),
    "out/blog.html": english(`${url}/blog`),
    "out/blog/2024-01-01-post.html": english(`${url}/blog/2024-01-01-post`),
    "out/pricing.html": english(`${url}/pricing`),
    "out/pricing/plans.html": english(`${url}/pricing`),
    "out/platform/continuous-integration.html": REDIRECT,
    "out/sitemap.xml": sitemap([
      `${url}/`,
      `${url}/blog`,
      `${url}/blog/2024-01-01-post`,
      `${url}/pricing`,
    ]),
    "out/robots.txt": robots([`${url}/sitemap.xml`]),
  };
}

/**
 * The Chinese site of the project in the directory `root`, with its sitemap
 * at `sitemapFile`.
 */
function chineseOutput(root, url, sitemapFile) {
  const untranslated = (canonical) =>
    page({ lang: "zh-CN", canonical, body: NOTICE + ENGLISH_BODY });
  return {
    [`${root}/index.html`]: untranslated("https://chillicream.com/"),
    [`${root}/404.html`]: page({ lang: "zh-CN" }),
    [`${root}/blog.html`]: page({ lang: "zh-CN", canonical: `${url}/blog` }),
    [`${root}/blog/2024-01-01-post.html`]: page({
      lang: "zh-CN",
      canonical: `${url}/blog/2024-01-01-post`,
    }),
    [`${root}/pricing.html`]: untranslated("https://chillicream.com/pricing"),
    [`${root}/pricing/plans.html`]: untranslated(
      "https://chillicream.com/pricing",
    ),
    [`${root}/platform/continuous-integration.html`]: REDIRECT,
    [sitemapFile]: sitemap([`${url}/blog`, `${url}/blog/2024-01-01-post`]),
  };
}

const PREFIXED_OUTPUT = {
  ...englishOutput(),
  ...chineseOutput(
    "out/zh-cn",
    "https://chillicream.com/zh-cn",
    "out/sitemap-zh-cn.xml",
  ),
};

const STANDALONE_OUTPUT = {
  ...englishOutput(),
  ...chineseOutput(
    "out-zh-cn",
    "https://chillicream.cn",
    "out-zh-cn/sitemap.xml",
  ),
  "out-zh-cn/robots.txt": robots(["https://chillicream.cn/sitemap.xml"]),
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
    project({ ...PREFIXED_OUTPUT, "out-zh-cn/index.html": "" }),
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
    "out/robots.txt names the sitemap https://chillicream.com/sitemap-zh-cn.xml, which no published locale has.",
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

test("a page that is not translated needs the notice, an English body and the English canonical URL", async () => {
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/zh-cn/pricing.html": page({
        lang: "en",
        canonical: "https://chillicream.com/zh-cn/pricing",
      }),
      "out/zh-cn/pricing/plans.html": page({
        lang: "zh-CN",
        canonical: "https://chillicream.com/pricing/plans",
        body: NOTICE + NOTICE + ENGLISH_BODY,
      }),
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
    '/pricing: the page is not translated and its body has no element with lang="en".',
    "/pricing: the page is not translated and its canonical URL is https://chillicream.com/zh-cn/pricing, expected https://chillicream.com/pricing.",
    '/pricing: the page is not translated and is listed in the "zh-cn" sitemap.',
    "/pricing/plans: the page is not translated and shows 2 notices, expected 1.",
    "/pricing/plans: the page is not translated and its canonical URL is https://chillicream.com/pricing/plans, expected https://chillicream.com/pricing.",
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
      "out/zh-cn/blog.html": page({
        lang: "zh-CN",
        canonical: "https://chillicream.com/zh-cn/blog",
        head,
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
    page({
      lang: "zh-CN",
      canonical: "https://chillicream.cn/blog",
      body: '<a href="/pricing">价格</a>',
    }),
  );

  assert.deepEqual(await checkOutput(root, STANDALONE), []);
});

test("a translated page needs its own canonical URL, no notice and its place in the sitemap", async () => {
  const problems = await checkOutput(
    project({
      ...PREFIXED_OUTPUT,
      "out/zh-cn/blog.html": page({
        lang: "zh-CN",
        canonical: "https://chillicream.com/blog",
        body: NOTICE,
      }),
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
        "out/zh-cn/pricing/plans.html": page({ lang: "zh-CN", canonical: url }),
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
