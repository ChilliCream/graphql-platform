import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import {
  copyBuildInputs,
  listBuildInputs,
} from "../../scripts/i18n/worktree.mjs";

function project(files) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-worktree-"));
  for (const [file, content] of Object.entries(files)) {
    const absolute = path.join(root, file);
    fs.mkdirSync(path.dirname(absolute), { recursive: true });
    fs.writeFileSync(absolute, content);
  }
  return root;
}

test("a worktree gets the build inputs that exist and the .env files", () => {
  const root = project({
    "node_modules/next/package.json": "{}",
    "public/_optimized/a.webp": "image",
    "git-metadata.generated.json": "{}",
    ".env.local": "A=1",
    ".envrc.example": "",
    "out/index.html": "",
    "package.json": "{}",
  });

  assert.deepEqual(listBuildInputs(root), [
    "node_modules",
    "public/_optimized",
    "git-metadata.generated.json",
    ".env.local",
  ]);
});

test("the build inputs are copied with their links, next to what is checked out", () => {
  const root = project({
    "node_modules/.store/next/package.json": '{"name":"next"}',
    "public/_optimized/a.webp": "image",
    ".env": "A=1",
  });
  fs.symlinkSync(
    path.join(".store", "next"),
    path.join(root, "node_modules", "next"),
  );
  // What git checked out in the worktree stays as it is.
  const target = project({ "public/images/a.png": "source" });

  assert.deepEqual(copyBuildInputs(root, target), [
    "node_modules",
    "public/_optimized",
    ".env",
  ]);
  assert.equal(
    fs.readlinkSync(path.join(target, "node_modules", "next")),
    path.join(".store", "next"),
  );
  assert.equal(
    fs.readFileSync(
      path.join(target, "node_modules", "next", "package.json"),
      "utf8",
    ),
    '{"name":"next"}',
  );
  assert.equal(
    fs.readFileSync(path.join(target, "public/_optimized/a.webp"), "utf8"),
    "image",
  );
  assert.equal(
    fs.readFileSync(path.join(target, "public/images/a.png"), "utf8"),
    "source",
  );
});
