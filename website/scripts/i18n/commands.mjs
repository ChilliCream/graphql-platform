// The command lines the scripts print for a reader to copy into a shell.

/**
 * A word of a POSIX shell command line that stands for `value` as it is. A
 * path with a route group (`app/(content)/...`) or a space needs quotes.
 *
 * @param {string} value
 */
function shellWord(value) {
  return /^[\w./:@%+=,-]+$/.test(value)
    ? value
    : `'${value.replaceAll("'", "'\\''")}'`;
}

/**
 * The command line that runs an npm script of the website with arguments.
 *
 * @param {string} script
 * @param {...string} args
 */
export function npmCommand(script, ...args) {
  return ["npm run", script, "--", ...args.map(shellWord)].join(" ");
}
