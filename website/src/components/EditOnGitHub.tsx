import { GitHubIcon } from "@/src/icons/GitHub";
import { textLanguage } from "@/src/i18n/locale";
import strings from "./EditOnGitHub.strings";

type EditOnGitHubProps = {
  /** URL to the source file on github.com (web-edit view). */
  href: string;
};

export function EditOnGitHub({ href }: EditOnGitHubProps) {
  return (
    <a
      href={href}
      target="_blank"
      rel="noopener noreferrer"
      className="text-cc-ink-dim hover:text-cc-accent mt-10 inline-flex items-center gap-2 text-sm font-medium no-underline transition-colors print:hidden"
      {...textLanguage(strings.edit)}
    >
      <GitHubIcon className="h-4 w-4 fill-current" aria-hidden="true" />
      {strings.edit}
    </a>
  );
}
