#!/usr/bin/env node
// Records that a translation is in line with a snapshot of its English
// source:
//
//   node scripts/i18n/finish-translation.mjs <English source> <hash>
//
// `<hash>` is the one `start-translation.mjs` printed for the snapshot the
// translator worked from. The English file in the checkout is not read.
import process from "node:process";
import { finishTranslation } from "./start-translation.mjs";

const [source, hash] = process.argv.slice(2);
if (!source || !/^[0-9a-f]{16}$/.test(hash ?? "")) {
  console.error(
    "Usage: node scripts/i18n/finish-translation.mjs <English source> <hash>",
  );
  process.exit(1);
}
try {
  console.log(
    `[i18n] ${finishTranslation(source, hash)} records the source ${hash}.`,
  );
} catch (error) {
  console.error(`[i18n] ${error.message}`);
  process.exit(1);
}
