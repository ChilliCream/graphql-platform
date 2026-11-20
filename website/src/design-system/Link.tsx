import type { ComponentPropsWithoutRef } from "react";
import NextLink from "next/link";
import { DEFAULT_LOCALE, resolveLink } from "@/src/i18n/config.mjs";
import { LOCALE, SITE } from "@/src/i18n/locale";

export function Link({
  href = "",
  children,
  className = "",
  ...props
}: ComponentPropsWithoutRef<"a">) {
  const styles =
    "text-cc-accent underline decoration-cc-accent/30 underline-offset-2 hover:decoration-cc-accent";
  const merged = `${styles} ${className}`.trim();

  // Links are authored for the English site. A site in another locale maps
  // them to its own pages and to the files of `public/` at the origin root.
  const link = LOCALE === DEFAULT_LOCALE ? null : resolveLink(href, SITE);
  const pageHref = link
    ? link.kind === "page"
      ? link.href
      : null
    : href.startsWith("/")
      ? href
      : null;

  if (pageHref !== null) {
    return (
      <NextLink href={pageHref} className={merged} {...props}>
        {children}
      </NextLink>
    );
  }

  if (
    link?.kind === "file" ||
    href.startsWith("#") ||
    href.startsWith("mailto:") ||
    href.startsWith("tel:")
  ) {
    return (
      <a
        href={link?.kind === "file" ? link.href : href}
        className={merged}
        {...props}
      >
        {children}
      </a>
    );
  }

  return (
    <a
      href={href}
      target="_blank"
      rel="noopener noreferrer"
      className={merged}
      {...props}
    >
      {children}
    </a>
  );
}
