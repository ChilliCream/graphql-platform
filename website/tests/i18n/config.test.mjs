import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import {
  LOCALES,
  SHARED_PUBLIC_DIRECTORIES,
  SHARED_PUBLIC_FILES,
  isSharedPublicPath,
  resolveLink,
  resolveSearchUrls,
  resolveSite,
  searchHitPath,
  textLanguageTag,
} from "../../src/i18n/config.mjs";

const PUBLIC_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
  "public",
);

test("the English site is served from the root of its origin", () => {
  assert.deepEqual(resolveSite({ siteUrl: "https://chillicream.com" }), {
    locale: "en",
    urls: { en: "https://chillicream.com", "zh-cn": null },
    url: "https://chillicream.com",
    origin: "https://chillicream.com",
    basePath: "",
    outputDirectory: "out",
  });
});

test("the English site falls back to production and to the dev origin", () => {
  assert.equal(resolveSite({}).url, "https://chillicream.com");
  assert.equal(resolveSite({ development: true }).url, "http://localhost:3002");
  assert.equal(
    resolveSite({ development: true, port: "4000" }).url,
    "http://localhost:4000",
  );
});

test("the Chinese site is served under /zh-cn of the English origin", () => {
  assert.deepEqual(
    resolveSite({
      locale: "zh-cn",
      siteUrl: "https://chillicream.com",
      publishZhCn: "true",
    }),
    {
      locale: "zh-cn",
      urls: {
        en: "https://chillicream.com",
        "zh-cn": "https://chillicream.com/zh-cn",
      },
      url: "https://chillicream.com/zh-cn",
      origin: "https://chillicream.com",
      basePath: "/zh-cn",
      outputDirectory: "out/zh-cn",
    },
  );
});

test("a Chinese site on its own origin is standalone and has its own output", () => {
  const site = resolveSite({
    locale: "zh-cn",
    siteUrl: "https://chillicream.com",
    zhCnUrl: "https://chillicream.cn/",
    publishZhCn: "true",
  });

  assert.deepEqual(site, {
    locale: "zh-cn",
    urls: { en: "https://chillicream.com", "zh-cn": "https://chillicream.cn" },
    url: "https://chillicream.cn",
    origin: "https://chillicream.cn",
    basePath: "",
    outputDirectory: "out-zh-cn",
  });
});

test("a Chinese site URL is /zh-cn of the English origin or another origin", () => {
  const environment = {
    siteUrl: "https://chillicream.com",
    publishZhCn: "true",
  };

  assert.throws(
    () => resolveSite({ ...environment, zhCnUrl: "https://chillicream.com" }),
    {
      message:
        'NEXT_PUBLIC_SITE_URL_ZH_CN must be https://chillicream.com/zh-cn or an origin of its own without a path. Received: "https://chillicream.com"',
    },
  );
  assert.throws(
    () => resolveSite({ ...environment, zhCnUrl: "https://chillicream.cn/zh" }),
    {
      message:
        'NEXT_PUBLIC_SITE_URL_ZH_CN must be https://chillicream.com/zh-cn or an origin of its own without a path. Received: "https://chillicream.cn/zh"',
    },
  );
});

test("the English site advertises the Chinese site only when it is published", () => {
  assert.equal(resolveSite({ publishZhCn: "false" }).urls["zh-cn"], null);
  assert.equal(
    resolveSite({ publishZhCn: "true" }).urls["zh-cn"],
    "https://chillicream.com/zh-cn",
  );
});

test("building a locale that is not published fails", () => {
  assert.throws(() => resolveSite({ locale: "zh-cn" }), {
    message:
      'The locale "zh-cn" is not published. Set NEXT_PUBLIC_PUBLISH_ZH_CN=true to build it.',
  });
});

test("an unknown locale and invalid URLs are rejected", () => {
  assert.throws(() => resolveSite({ locale: "fr" }), {
    message: 'NEXT_PUBLIC_SITE_LOCALE must be one of en, zh-cn. Received: "fr"',
  });
  assert.throws(() => resolveSite({ siteUrl: "https://chillicream.com/x" }), {
    message:
      'NEXT_PUBLIC_SITE_URL must be an origin without credentials, a path, a query, or a fragment. Received: "https://chillicream.com/x"',
  });
  assert.throws(
    () => resolveSite({ publishZhCn: "true", zhCnUrl: "ftp://chillicream.cn" }),
    {
      message:
        'NEXT_PUBLIC_SITE_URL_ZH_CN must use http or https. Received: "ftp://chillicream.cn"',
    },
  );
});

test("paths into public/ are shared, page paths are not", () => {
  assert.equal(isSharedPublicPath("/images/nitro/nitro-app.png"), true);
  assert.equal(isSharedPublicPath("/_optimized/images/a.avif"), true);
  assert.equal(isSharedPublicPath("/docs/fusion"), false);
  assert.equal(isSharedPublicPath("/"), false);
  // A file at the top of public/, also with a query or a fragment.
  assert.equal(isSharedPublicPath(`/${SHARED_PUBLIC_FILES[0]}`), true);
  assert.equal(isSharedPublicPath(`/${SHARED_PUBLIC_FILES[0]}?v=1#top`), true);
  assert.equal(isSharedPublicPath("/robots.txt"), false);
});

test("every directory of public/ is listed as shared", () => {
  const directories = fs
    .readdirSync(PUBLIC_ROOT, { withFileTypes: true })
    .filter((entry) => entry.isDirectory())
    .map((entry) => entry.name);

  assert.deepEqual(
    directories.filter((name) => !SHARED_PUBLIC_DIRECTORIES.includes(name)),
    [],
  );
});

test("the files at the top of public/ are the ones listed as shared", () => {
  // A hidden file (`.DS_Store`) is no file of the site.
  const files = fs
    .readdirSync(PUBLIC_ROOT, { withFileTypes: true })
    .filter((entry) => entry.isFile() && !entry.name.startsWith("."))
    .map((entry) => entry.name);

  assert.deepEqual(files.sort(), [...SHARED_PUBLIC_FILES].sort());
});

test("authored links resolve to pages, shared files and external targets", () => {
  const site = resolveSite({
    locale: "zh-cn",
    siteUrl: "https://staging.example",
    publishZhCn: "true",
  });

  assert.deepEqual(
    [
      "/docs/nitro#apis",
      "https://chillicream.com/services/support",
      "https://www.chillicream.com",
      "https://staging.example/pricing?plan=team",
      "/images/blog/a.png",
      "https://chillicream.com/resources/nitro-icon.png",
      "https://github.com/ChilliCream/graphql-platform",
      "//cdn.example/a.js",
      "mailto:contact@chillicream.com",
      "//chillicream.com/docs/nitro",
      "//www.chillicream.com/images/blog/a.png",
      "//staging.example/pricing",
      `/${SHARED_PUBLIC_FILES[0]}`,
    ].map((href) => resolveLink(href, site)),
    [
      { kind: "page", href: "/docs/nitro#apis" },
      { kind: "page", href: "/services/support" },
      { kind: "page", href: "/" },
      { kind: "page", href: "/pricing?plan=team" },
      { kind: "file", href: "/images/blog/a.png" },
      { kind: "file", href: "/resources/nitro-icon.png" },
      {
        kind: "external",
        href: "https://github.com/ChilliCream/graphql-platform",
      },
      { kind: "external", href: "//cdn.example/a.js" },
      { kind: "external", href: "mailto:contact@chillicream.com" },
      // A protocol-relative URL on the site leads into it like an absolute one.
      { kind: "page", href: "/docs/nitro" },
      { kind: "file", href: "/images/blog/a.png" },
      { kind: "page", href: "/pricing" },
      { kind: "file", href: `/${SHARED_PUBLIC_FILES[0]}` },
    ],
  );
});

test("an element has the language of the strings it renders", () => {
  assert.equal(textLanguageTag(["阅读文档"], "zh-cn"), "zh-CN");
  assert.equal(textLanguageTag(["Nitro", "阅读文档"], "zh-cn"), "zh-CN");
  assert.equal(textLanguageTag(["Read the docs"], "zh-cn"), "en");
  assert.equal(textLanguageTag(["阅读文档"], "en"), undefined);
});

test("an entry that is not translated yet is English inside a Chinese set", () => {
  const strings = { title: "注意", added: "A new paragraph" };

  assert.equal(textLanguageTag([strings.title], "zh-cn"), "zh-CN");
  assert.equal(textLanguageTag([strings.added], "zh-cn"), "en");
});

test("only the Chinese site is on a restricted network", () => {
  assert.equal(LOCALES.en.restrictedNetwork, false);
  assert.equal(LOCALES["zh-cn"].restrictedNetwork, true);
});

const PREFIXED_SEARCH = resolveSearchUrls({});
const STANDALONE_SEARCH = resolveSearchUrls({
  searchUrlZhCn: "https://chillicream.cn",
});

test("the indexes are crawled from the sites of production", () => {
  assert.deepEqual(PREFIXED_SEARCH, {
    en: "https://chillicream.com",
    "zh-cn": "https://chillicream.com/zh-cn",
  });
  assert.deepEqual(STANDALONE_SEARCH, {
    en: "https://chillicream.com",
    "zh-cn": "https://chillicream.cn",
  });
  // A preview and a dev server search the same indexes.
  assert.deepEqual(
    resolveSearchUrls({
      siteUrl: "https://preview.example",
      zhCnUrl: "http://localhost:3003",
      publishZhCn: "true",
      development: true,
    }),
    PREFIXED_SEARCH,
  );
  assert.throws(
    () => resolveSearchUrls({ searchUrlZhCn: "https://chillicream.cn/zh" }),
    /NEXT_PUBLIC_ALGOLIA_SITE_URL_ZH_CN must be/,
  );
});

test("a search hit of the Chinese site is a path below the prefix that was crawled", () => {
  assert.deepEqual(
    [
      "https://chillicream.com/zh-cn",
      "https://chillicream.com/zh-cn/",
      "https://chillicream.com/zh-cn/docs/fusion/v16?tab=cli#install",
      "https://www.chillicream.com/zh-cn/docs/nitro/workspaces",
      "/zh-cn/blog",
      "https://chillicream.com/zh-cnx",
      "https://chillicream.com/zh-cnx/docs",
      "https://chillicream.com/docs/fusion/v16",
      "https://chillicream.com/",
      "https://chillicream.cn/zh-cn/docs/nitro/workspaces",
      "http://chillicream.com/zh-cn/docs/nitro/workspaces",
      "javascript:alert(1)",
      "https://",
    ].map((url) => searchHitPath(url, "zh-cn", PREFIXED_SEARCH)),
    [
      "/",
      "/",
      "/docs/fusion/v16?tab=cli#install",
      "/docs/nitro/workspaces",
      "/blog",
      null,
      null,
      null,
      null,
      null,
      null,
      null,
      null,
    ],
  );
});

test("a search hit of the English site is not below the prefix of another site", () => {
  assert.deepEqual(
    [
      "https://chillicream.com/",
      "https://chillicream.com/docs/fusion/v16#install",
      "https://www.chillicream.com/docs/fusion/v16",
      "https://chillicream.com/zh-cnx",
      "https://chillicream.com/zh-cn",
      "https://chillicream.com/zh-cn/docs/fusion/v16",
    ].map((url) => searchHitPath(url, "en", PREFIXED_SEARCH)),
    [
      "/",
      "/docs/fusion/v16#install",
      "/docs/fusion/v16",
      "/zh-cnx",
      null,
      null,
    ],
  );
});

test("a hit leads to the same page on the site of production and on a dev server at the root", () => {
  // The path is what the router of the build is given: Next.js adds the base
  // path of a site under a prefix, and a dev server has none.
  assert.equal(
    searchHitPath(
      "https://chillicream.com/zh-cn/docs/nitro/workspaces",
      "zh-cn",
      PREFIXED_SEARCH,
    ),
    "/docs/nitro/workspaces",
  );
  assert.equal(
    searchHitPath(
      "https://chillicream.cn/docs/nitro/workspaces#apis",
      "zh-cn",
      STANDALONE_SEARCH,
    ),
    "/docs/nitro/workspaces#apis",
  );
});

test("with a Chinese site on an origin of its own, neither site takes a hit of the other", () => {
  assert.equal(
    searchHitPath(
      "https://chillicream.com/docs/nitro/workspaces",
      "zh-cn",
      STANDALONE_SEARCH,
    ),
    null,
  );
  assert.equal(
    searchHitPath(
      "https://chillicream.cn/docs/nitro/workspaces",
      "en",
      STANDALONE_SEARCH,
    ),
    null,
  );
});

test("a hit of the English index below /zh-cn is dropped after the Chinese site moved to an origin of its own", () => {
  // The English index can still hold the pages the Chinese site had under
  // the prefix.
  assert.deepEqual(
    [
      "https://chillicream.com/zh-cn",
      "https://chillicream.com/zh-cn/docs/nitro/workspaces",
      "https://www.chillicream.com/zh-cn/pricing",
      "https://chillicream.com/zh-cnx",
    ].map((url) => searchHitPath(url, "en", STANDALONE_SEARCH)),
    [null, null, null, "/zh-cnx"],
  );
});
