import Link from "next/link";
import type { ReactNode } from "react";
import { COMPANY_SOCIAL_LINKS } from "@/src/helpers/companyLinks";
import { GITHUB_REPO_URL } from "@/src/helpers/github";
import { BlogIcon } from "@/src/icons/Blog";
import { ChilliCreamText } from "@/src/icons/ChilliCreamText";
import { GitHubIcon } from "@/src/icons/GitHub";
import { LinkedInIcon } from "@/src/icons/LinkedIn";
import { SlackIcon } from "@/src/icons/Slack";
import { XIcon } from "@/src/icons/X";
import { YouTubeIcon } from "@/src/icons/YouTube";
import { OTHER_LOCALES, textLanguage } from "@/src/i18n/locale";
import { Rich } from "@/src/i18n/Rich";
import { format } from "@/src/i18n/richText";

import strings from "./Footer.strings";
import { GitHubStarButton } from "./GitHubStarButton";
import { LanguageSwitcher } from "./LanguageSwitcher";

const tools = {
  blog: "/blog",
  github: GITHUB_REPO_URL,
  linkedIn: COMPANY_SOCIAL_LINKS.linkedIn,
  shop: "https://store.chillicream.com",
  slack: "https://slack.chillicream.com/",
  youtube: COMPANY_SOCIAL_LINKS.youtube,
  x: COMPANY_SOCIAL_LINKS.x,
};

const { platform, services, documentation, company, social } = strings;

const products: { path: string; title: string }[] = [
  { path: "nitro", title: documentation.nitro },
  { path: "fusion", title: documentation.fusion },
  { path: "hotchocolate", title: documentation.hotChocolate },
  { path: "strawberryshake", title: documentation.strawberryShake },
  { path: "mocha", title: documentation.mocha },
  { path: "skills", title: documentation.skills },
];

const basicPages: { path: string; title: string }[] = [
  { path: "legal/acceptable-use-policy", title: company.acceptableUsePolicy },
  { path: "legal/cookie-policy", title: company.cookiePolicy },
  { path: "legal/privacy-policy", title: company.privacyPolicy },
  { path: "legal/terms-of-service", title: company.termsOfService },
  { path: "licensing/chillicream-license", title: company.license },
];

export default function Footer() {
  const year = new Date().getFullYear();
  const rights = (
    <p
      className="text-cc-ink-dim"
      {...textLanguage(format(strings.rights, { year }))}
    >
      <Rich text={strings.rights} values={{ year }} />
    </p>
  );

  return (
    <footer className="border-cc-card-border bg-cc-card-bg text-cc-ink-dim mt-10 w-full border-t px-4 pt-14 pb-14 text-sm backdrop-blur-sm">
      <div className="mx-auto flex max-w-7xl flex-col gap-12 lg:gap-8">
        <Section>
          <div className="flex flex-1 flex-col gap-6">
            <span className="text-cc-heading inline-flex leading-none">
              <ChilliCreamText className="h-8 w-auto fill-current" />
            </span>
            <address className="not-italic" {...textLanguage(strings.address)}>
              <Rich text={strings.address} />
            </address>
            <div className="flex">
              <GitHubStarButton />
            </div>
          </div>
          <div className="grid flex-4 grid-cols-2 gap-8 md:grid-cols-4">
            <LinkColumn title={platform.title}>
              <NavLink href="/platform/analytics">{platform.analytics}</NavLink>
              <NavLink href="/platform/release-safety">
                {platform.releaseSafety}
              </NavLink>
              <NavLink href="/platform/agentic-coding">
                {platform.agenticDevelopment}
              </NavLink>
              <NavLink href="/platform/graphql-federation">
                {platform.graphqlFederation}
              </NavLink>
              <NavLink href="/platform/ecosystem">{platform.ecosystem}</NavLink>
              <NavLink href="/products/nitro">{platform.nitro}</NavLink>
              <NavLink href="/products/fusion">{platform.fusion}</NavLink>
              <NavLink href="/products/mocha">{platform.mocha}</NavLink>
            </LinkColumn>
            <LinkColumn title={services.title}>
              <NavLink href="/services/advisory">{services.advisory}</NavLink>
              <NavLink href="/services/support">{services.support}</NavLink>
              <NavLink href="/services/training">{services.training}</NavLink>
            </LinkColumn>
            <LinkColumn title={documentation.title}>
              {products.map((product) => (
                <NavLink key={product.path} href={`/docs/${product.path}`}>
                  {product.title}
                </NavLink>
              ))}
            </LinkColumn>
            <LinkColumn title={company.title}>
              <NavLink href="/services/support/contact">
                {company.contact}
              </NavLink>
              <NavLink href={tools.shop}>{company.shop}</NavLink>
              {basicPages.map((page) => (
                <NavLink key={page.path} href={`/${page.path}`}>
                  {page.title}
                </NavLink>
              ))}
            </LinkColumn>
          </div>
        </Section>
        <Section>
          <nav className="text-cc-ink-dim flex flex-row gap-4">
            <SocialLink href={tools.blog} label={social.blog}>
              <BlogIcon className="h-6 w-auto fill-current" />
            </SocialLink>
            <SocialLink href={tools.github} label={social.github}>
              <GitHubIcon className="h-7 w-auto fill-current" />
            </SocialLink>
            <SocialLink href={tools.slack} label={social.slack}>
              <SlackIcon className="h-6 w-auto fill-current" />
            </SocialLink>
            <SocialLink href={tools.youtube} label={social.youtube}>
              <YouTubeIcon className="h-6 w-auto fill-current" />
            </SocialLink>
            <SocialLink href={tools.x} label={social.x}>
              <XIcon className="h-6 w-auto fill-current" />
            </SocialLink>
            <SocialLink href={tools.linkedIn} label={social.linkedIn}>
              <LinkedInIcon className="h-6 w-auto fill-current" />
            </SocialLink>
          </nav>
        </Section>
        <Section>
          {/* A child that renders nothing would still be written into the
              React payload of the English site while no other locale is
              published. */}
          {OTHER_LOCALES.length > 0 ? (
            <>
              {rights}
              <LanguageSwitcher className="text-cc-ink-dim hover:text-cc-heading no-underline transition-colors" />
            </>
          ) : (
            rights
          )}
        </Section>
      </div>
    </footer>
  );
}

function Section({ children }: { children: ReactNode }) {
  return <div className="flex flex-col gap-8 lg:flex-row">{children}</div>;
}

function LinkColumn({
  title,
  children,
}: {
  title: string;
  children: ReactNode;
}) {
  return (
    <div className="flex min-w-36 flex-col gap-6">
      <h3
        className="text-cc-heading flex h-8 items-end text-base font-semibold"
        {...textLanguage(title)}
      >
        {title}
      </h3>
      <nav className="flex flex-col gap-2.5">{children}</nav>
    </div>
  );
}

function NavLink({ href, children }: { href: string; children: string }) {
  const className =
    "text-cc-ink-dim no-underline transition-colors hover:text-cc-heading";
  const language = textLanguage(children);

  if (href.startsWith("/")) {
    return (
      <Link href={href} className={className} {...language}>
        {children}
      </Link>
    );
  }

  if (href.startsWith("mailto:") || href.startsWith("#")) {
    return (
      <a href={href} className={className} {...language}>
        {children}
      </a>
    );
  }

  return (
    <a
      href={href}
      target="_blank"
      rel="noopener noreferrer"
      className={className}
      {...language}
    >
      {children}
    </a>
  );
}

function SocialLink({
  href,
  label,
  children,
}: {
  href: string;
  label: string;
  children: ReactNode;
}) {
  const className =
    "inline-flex items-center justify-center transition-colors hover:text-cc-heading";
  const language = textLanguage(label);

  if (href.startsWith("/")) {
    return (
      <Link href={href} aria-label={label} className={className} {...language}>
        {children}
        <span className="sr-only">{label}</span>
      </Link>
    );
  }

  return (
    <a
      href={href}
      target="_blank"
      rel="noopener noreferrer"
      aria-label={label}
      className={className}
      {...language}
    >
      {children}
      <span className="sr-only">{label}</span>
    </a>
  );
}
