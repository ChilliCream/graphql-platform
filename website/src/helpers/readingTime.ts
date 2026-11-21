const WORDS_PER_MINUTE = 200;
const HAN_CHARACTERS_PER_MINUTE = 400;
const HAN_CHARACTER = /\p{Script=Han}/gu;
const HEADING_ID_MARKER = /\{\/\*(?:\s*#[\w-]+)+\s*\*\/\}/g;

/**
 * Strips markdown / MDX scaffolding (frontmatter, code fences, JSX tags, image
 * and link syntax) before counting words. The result drives a coarse "N min
 * read" estimate at @WORDS_PER_MINUTE — matches the gatsby-remark-reading-time
 * heuristic the legacy site used. The id a heading carries (`{/* #id *\/}`)
 * is not text. Chinese is written without spaces between words, so each Han
 * character counts as a word of its own, read at @HAN_CHARACTERS_PER_MINUTE.
 */
export function estimateReadingTime(source: string): {
  minutes: number;
  text: string;
  words: number;
} {
  const text = source
    .replace(/^---\n[\s\S]*?\n---\n?/, "")
    .replace(HEADING_ID_MARKER, " ")
    .replace(/```[\s\S]*?```/g, " ")
    .replace(/`[^`]*`/g, " ")
    .replace(/<[^>]+>/g, " ")
    .replace(/!\[[^\]]*]\([^)]*\)/g, " ")
    .replace(/\[([^\]]+)]\([^)]*\)/g, "$1")
    .replace(/[#>*_~|-]+/g, " ");

  const characters = text.match(HAN_CHARACTER)?.length ?? 0;
  const words = text
    .replace(HAN_CHARACTER, " ")
    .split(/\s+/)
    .filter((w) => /[\p{L}\p{N}]/u.test(w)).length;

  const minutes = Math.max(
    1,
    Math.round(
      words / WORDS_PER_MINUTE + characters / HAN_CHARACTERS_PER_MINUTE,
    ),
  );
  return {
    minutes,
    text: `${minutes} min read`,
    words: words + characters,
  };
}
