import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";

const SCRIPT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
  "scripts",
  "generate-git-metadata.mjs",
);

const SOURCE = "content/docs/fusion/index.md";
const TRANSLATION = "content-zh-cn/docs/fusion/index.md";

/** A repository whose commits each write files as one author on one day. */
function repository() {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-git-metadata-"));
  const git = (args, env = {}) => {
    const result = spawnSync("git", args, {
      cwd: root,
      encoding: "utf8",
      env: { ...process.env, ...env },
    });
    assert.equal(result.status, 0, result.stderr);
  };
  git(["init", "--quiet"]);
  return {
    root,
    commit(author, day, files) {
      for (const [file, content] of Object.entries(files)) {
        fs.mkdirSync(path.dirname(path.join(root, file)), { recursive: true });
        fs.writeFileSync(path.join(root, file), content);
      }
      const date = `2026-01-${day}T12:00:00+00:00`;
      git(["add", "."]);
      git(["commit", "--quiet", "--no-gpg-sign", "-m", `Change by ${author}`], {
        GIT_AUTHOR_NAME: author,
        GIT_AUTHOR_EMAIL: "author@example.com",
        GIT_AUTHOR_DATE: date,
        GIT_COMMITTER_NAME: author,
        GIT_COMMITTER_EMAIL: "author@example.com",
        GIT_COMMITTER_DATE: date,
      });
    },
    metadata() {
      const result = spawnSync(process.execPath, [SCRIPT], {
        cwd: root,
        encoding: "utf8",
      });
      assert.equal(result.status, 0, result.stderr);
      return JSON.parse(
        fs.readFileSync(path.join(root, "git-metadata.generated.json"), "utf8"),
      );
    },
  };
}

test("a commit that only writes heading ids is not the last change of a page", () => {
  const { commit, metadata } = repository();
  commit("Ann", "01", { [SOURCE]: "# Setup\n\nText\n\n## Use\n" });
  commit("Bob", "02", {
    [SOURCE]: "# Setup {/* #setup */}\n\nText\n\n## Use {/* #use */}\n",
    [TRANSLATION]: "# 安装 {/* #setup */}\n\n文本\n\n## 使用 {/* #use */}\n",
  });

  assert.deepEqual(metadata(), {
    [SOURCE]: { date: "2026-01-01T12:00:00Z", author: "Ann" },
    [TRANSLATION]: { date: "2026-01-02T12:00:00Z", author: "Bob" },
  });
});

test("a commit that changes the text of a heading with its id is the last change", () => {
  const { commit, metadata } = repository();
  commit("Ann", "01", { [SOURCE]: "# Setup\n\nText\n" });
  commit("Bob", "02", { [SOURCE]: "# Set up {/* #setup */}\n\nText\n" });

  assert.deepEqual(metadata(), {
    [SOURCE]: { date: "2026-01-02T12:00:00Z", author: "Bob" },
  });
});

test("a commit that changes an id, adds an alias or edits marker text in code is the last change", () => {
  const changes = [
    // The anchor of the section changes.
    ["# Setup {/* #setup */}\n", "# Setup {/* #install */}\n"],
    ["# Setup\n", "# Setup {/* #install */}\n"],
    // The section answers another anchor.
    ["# Setup {/* #setup */}\n", "# Setup {/* #setup #install */}\n"],
    // The text of a code block is rendered.
    [
      "# Setup {/* #setup */}\n\n```md\n## Use\n```\n",
      "# Setup {/* #setup */}\n\n```md\n## Use {/* #use */}\n```\n",
    ],
  ];
  for (const [before, after] of changes) {
    const { commit, metadata } = repository();
    commit("Ann", "01", { [SOURCE]: before });
    commit("Bob", "02", { [SOURCE]: after });

    assert.deepEqual(
      metadata(),
      { [SOURCE]: { date: "2026-01-02T12:00:00Z", author: "Bob" } },
      after,
    );
  }
});

test("a commit that writes the ids below frontmatter is not the last change", () => {
  const { commit, metadata } = repository();
  commit("Ann", "01", {
    [SOURCE]: "---\ntitle: Setup\n---\n\n# Setup\n\n## Setup\n",
  });
  commit("Bob", "02", {
    [SOURCE]:
      "---\ntitle: Setup\n---\n\n# Setup {/* #setup */}\n\n## Setup {/* #setup-2 */}\n",
  });

  assert.deepEqual(metadata(), {
    [SOURCE]: { date: "2026-01-01T12:00:00Z", author: "Ann" },
  });
});

test("a later change of the translation dates the translation alone", () => {
  const { commit, metadata } = repository();
  commit("Ann", "01", {
    [SOURCE]: "# Setup {/* #setup */}\n",
    [TRANSLATION]: "# 安装 {/* #setup */}\n",
  });
  commit("Bob", "03", { [TRANSLATION]: "# 设置 {/* #setup */}\n" });

  assert.deepEqual(metadata(), {
    [SOURCE]: { date: "2026-01-01T12:00:00Z", author: "Ann" },
    [TRANSLATION]: { date: "2026-01-03T12:00:00Z", author: "Bob" },
  });
});
