import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import stringsLoader from "../../src/i18n/stringsLoader.mjs";
import {
  listStringSets,
  liveStringSets,
  translatedStringSet,
} from "../../src/i18n/translations.mjs";

function project(files) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-"));
  for (const file of files) {
    const absolute = path.join(root, file);
    fs.mkdirSync(path.dirname(absolute), { recursive: true });
    fs.writeFileSync(absolute, "export default {};\n");
  }
  return root;
}

function load(root, file, options) {
  return stringsLoader.call(
    {
      rootContext: root,
      resourcePath: path.join(root, file),
      getOptions: () => options,
    },
    "export default { home: 'Home' };\n",
  );
}

test("string sets are found under app and src, without their translations", () => {
  const root = project([
    "app/(content)/pricing/page.strings.ts",
    "app/(content)/pricing/page.strings.zh-cn.ts",
    "src/components/Footer.strings.ts",
    "src/components/Footer.tsx",
    "scripts/ignored.strings.ts",
  ]);

  assert.deepEqual(listStringSets(root), [
    "app/(content)/pricing/page.strings.ts",
    "src/components/Footer.strings.ts",
  ]);
});

test("a string set is live for a locale when its translation exists", () => {
  const root = project([
    "src/components/Footer.strings.ts",
    "src/components/Footer.strings.zh-cn.ts",
    "src/components/Header.strings.ts",
  ]);

  assert.equal(
    translatedStringSet("src/components/Footer.strings.ts", "zh-cn"),
    "src/components/Footer.strings.zh-cn.ts",
  );
  assert.deepEqual(liveStringSets("zh-cn", root), [
    "src/components/Footer.strings.ts",
  ]);
});

test("the loader swaps in a live translation and passes other sets through", () => {
  const root = project([]);
  const options = {
    locale: "zh-cn",
    live: ["src/components/Footer.strings.ts"],
  };

  assert.equal(
    load(root, "src/components/Footer.strings.ts", options),
    'export { default } from "./Footer.strings.zh-cn";\n',
  );
  assert.equal(
    load(root, "src/components/Header.strings.ts", options),
    "export default { home: 'Home' };\n",
  );
});
