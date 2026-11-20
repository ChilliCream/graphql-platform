import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import {
  SHARED_PUBLIC_DIRECTORIES,
  isSharedPublicPath,
  localeResolveExtensions,
  resolveSite,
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
    },
  );
});

test("a Chinese site URL without a path makes the site standalone", () => {
  const site = resolveSite({
    locale: "zh-cn",
    siteUrl: "https://chillicream.com",
    zhCnUrl: "https://chillicream.cn/",
    publishZhCn: "true",
  });

  assert.equal(site.url, "https://chillicream.cn");
  assert.equal(site.origin, "https://chillicream.cn");
  assert.equal(site.basePath, "");
  assert.equal(site.urls.en, "https://chillicream.com");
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

test("a locale's module variants resolve before the shared modules", () => {
  assert.deepEqual(localeResolveExtensions("zh-cn").slice(0, 4), [
    ".zh-cn.tsx",
    ".zh-cn.ts",
    ".tsx",
    ".ts",
  ]);
});
