#!/usr/bin/env node
// Writes the id of every heading into English Markdown files as a marker,
// where a heading has none:
//
//   node scripts/i18n/pin-headings.mjs <English Markdown file>...
//
// An English file that has a translation keeps an id on every heading. Run
// this after adding a heading to such a file.
import process from "node:process";
import { pinHeadingIds } from "./start-translation.mjs";

const sources = process.argv.slice(2);
if (sources.length === 0) {
  console.error(
    "Usage: node scripts/i18n/pin-headings.mjs <English Markdown file>...",
  );
  process.exit(1);
}
for (const source of sources) {
  try {
    console.log(
      (await pinHeadingIds(source)).changed
        ? `[i18n] Wrote heading ids into ${source}.`
        : `[i18n] Every heading of ${source} has its id.`,
    );
  } catch (error) {
    console.error(`[i18n] ${source}: ${error.message}`);
    process.exitCode = 1;
  }
}
