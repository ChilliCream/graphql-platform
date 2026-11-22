#!/usr/bin/env node
// Creates a git worktree whose `website/` can build at once:
//
//   node scripts/i18n/worktree.mjs <directory> [<commit>] [--branch <name>]
//
// A build writes `.next/` and `out/`, so two builds cannot share a checkout.
// A task that builds, and the baseline that an English output is compared
// with, each get a worktree. The command checks out `<commit>` (default
// HEAD), detached or on the new branch `<name>`, and copies what a build
// needs and git does not track from this checkout: `node_modules`, the
// optimized images, the agent skills, the git metadata and the `.env` files.
// The copy is a clone where the file system has copy-on-write, so the images
// are not stored twice. The git metadata is copied and not generated again,
// so both checkouts state the same dates and authors.
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath, pathToFileURL } from "node:url";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

/** What a build reads and git ignores, relative to `website/`. */
export const UNTRACKED_BUILD_INPUTS = Object.freeze([
  "node_modules",
  "public/_optimized",
  "public/.well-known/agent-skills",
  "git-metadata.generated.json",
]);

const ENV_FILE = /^\.env(\..+)?$/;

/**
 * The paths below a project that are copied into a worktree: the build
 * inputs that exist and the `.env` files.
 *
 * @param {string} projectRoot
 * @returns {string[]}
 */
export function listBuildInputs(projectRoot) {
  return [
    ...UNTRACKED_BUILD_INPUTS,
    ...fs.readdirSync(projectRoot).filter((name) => ENV_FILE.test(name)),
  ].filter((name) => fs.existsSync(path.join(projectRoot, name)));
}

/**
 * Copies the build inputs of one project into another, as clones where the
 * file system supports them. Symbolic links stay links, which is what the
 * layout of `node_modules` needs.
 *
 * @param {string} projectRoot
 * @param {string} target The `website/` directory of the worktree.
 * @returns {string[]} The paths that were copied.
 */
export function copyBuildInputs(projectRoot, target) {
  const inputs = listBuildInputs(projectRoot);
  for (const name of inputs) {
    fs.mkdirSync(path.dirname(path.join(target, name)), { recursive: true });
    fs.cpSync(path.join(projectRoot, name), path.join(target, name), {
      recursive: true,
      verbatimSymlinks: true,
      mode: fs.constants.COPYFILE_FICLONE,
    });
  }
  return inputs;
}

if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href
) {
  const args = process.argv.slice(2);
  const flag = args.indexOf("--branch");
  const branch = flag === -1 ? undefined : args[flag + 1];
  const [directory, commit = "HEAD"] = args.filter(
    (_, index) => flag === -1 || (index !== flag && index !== flag + 1),
  );
  if (directory === undefined || (flag !== -1 && branch === undefined)) {
    console.error(
      "Usage: npm run i18n:worktree -- <directory> [<commit>] [--branch <name>]",
    );
    process.exit(1);
  }
  const repository = execFileSync("git", ["rev-parse", "--show-toplevel"], {
    cwd: PROJECT_ROOT,
    encoding: "utf8",
  }).trim();
  const worktree = path.resolve(directory);
  execFileSync(
    "git",
    [
      "worktree",
      "add",
      ...(branch === undefined ? ["--detach"] : ["-b", branch]),
      worktree,
      commit,
    ],
    { cwd: repository, stdio: "inherit" },
  );
  const target = path.join(worktree, path.relative(repository, PROJECT_ROOT));
  const copied = copyBuildInputs(PROJECT_ROOT, target);
  console.log(
    `[i18n] ${target} is ready to build, with ${copied.join(", ")} of this checkout. Remove it with: git worktree remove ${JSON.stringify(worktree)}`,
  );
}
