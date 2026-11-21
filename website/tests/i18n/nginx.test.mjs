import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { isSharedPublicPath } from "../../src/i18n/config.mjs";

const WEBSITE_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);
const REDIRECTS = path.join(WEBSITE_ROOT, "nginx/conf.d/redirects.conf");
const SCRIPT = path.join(WEBSITE_ROOT, "nginx/zh-cn/redirects.sed");
const RULE =
  /^rewrite\s+("?)\^\/([^"\s]*)"?\s+(\/\S*)(\s+(?:permanent|redirect);.*)$/;

const rules = fs
  .readFileSync(REDIRECTS, "utf8")
  .split("\n")
  .filter((line) => line.startsWith("rewrite"))
  .map((line) => RULE.exec(line));

test("a redirect targets a file of public/ exactly when its target has a file extension", () => {
  // The image build tells a file from a page by the extension, because a
  // file is served from the root of the origin and keeps its target.
  for (const [rule, , , target] of rules) {
    assert.equal(
      /\.[A-Za-z0-9]+$/.test(target),
      isSharedPublicPath(target),
      rule,
    );
  }
});

const sed = spawnSync("sed", ["-E", "-f", SCRIPT, REDIRECTS], {
  encoding: "utf8",
});

test(
  "the image build derives a redirect of the Chinese site from every rule",
  { skip: sed.error ? "sed is not installed" : false },
  () => {
    const expected = rules.map(([, quote, pattern, target, rest]) => {
      const prefixed =
        target === "/"
          ? "/zh-cn"
          : isSharedPublicPath(target)
            ? target
            : `/zh-cn${target}`;
      return `rewrite ${quote}^/zh-cn/${pattern}${quote} ${prefixed}${rest}`;
    });

    assert.equal(sed.status, 0, sed.stderr);
    assert.deepEqual(sed.stdout.trimEnd().split("\n"), expected);
    assert.equal(expected[4], "rewrite ^/zh-cn/products/?$ /zh-cn permanent;");
    assert.equal(
      expected.at(-1),
      "rewrite ^/zh-cn/(.+)/$ /zh-cn/$1 permanent;",
    );
  },
);
