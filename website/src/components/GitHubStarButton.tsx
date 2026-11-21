"use client";

import { GitHubIcon } from "@/src/icons/GitHub";

import { GITHUB_REPO_URL, GITHUB_STARGAZERS_URL } from "@/src/helpers/github";
import { useGitHubStarCount } from "@/src/helpers/useGitHubStarCount";
import { textLanguage } from "@/src/i18n/locale";
import { format } from "@/src/i18n/richText";
import strings from "./GitHubStarButton.strings";

export function GitHubStarButton() {
  const count = useGitHubStarCount();
  const stargazers = count
    ? format(strings.stargazers, { count: count.toLocaleString("en-US") })
    : "";

  return (
    <span className="border-cc-card-border bg-cc-hover text-cc-heading inline-flex items-stretch overflow-hidden rounded-md border text-xs font-medium">
      <a
        href={GITHUB_REPO_URL}
        target="_blank"
        rel="noopener noreferrer"
        className="hover:bg-cc-ink-faint focus-visible:bg-cc-ink-faint focus-visible:outline-cc-accent inline-flex items-center gap-1.5 rounded-l-md px-2 py-1 no-underline transition-colors focus-visible:outline-2 focus-visible:-outline-offset-2"
        aria-label={strings.starLabel}
        {...textLanguage(strings.starLabel, strings.star)}
      >
        <GitHubIcon className="text-cc-heading h-3.5 w-3.5 fill-current" />
        {strings.star}
      </a>
      {!!count && (
        <a
          href={GITHUB_STARGAZERS_URL}
          target="_blank"
          rel="noopener noreferrer"
          className="border-cc-card-border text-cc-heading hover:bg-cc-ink-faint focus-visible:bg-cc-ink-faint focus-visible:outline-cc-accent inline-flex items-center rounded-r-md border-l px-2 py-1 tabular-nums no-underline transition-colors focus-visible:outline-2 focus-visible:-outline-offset-2"
          aria-label={stargazers}
          {...textLanguage(stargazers)}
        >
          {count.toLocaleString("en-US")}
        </a>
      )}
    </span>
  );
}
