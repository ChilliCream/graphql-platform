import { schemaId, type JsonLdNode } from "@/src/helpers/structuredData";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import {
  IMAGE_PLACEHOLDER_SRC,
  reachableImageSrc,
} from "@/src/image-optimization/manifest";
import records from "./authors.json";
import strings from "./authors.strings";
import { canonicalUrl } from "@/src/i18n/translated";

export interface AuthorProfile {
  readonly slug: string;
  readonly name: string;
  readonly bio: string;
  readonly externalUrl: string;
  readonly imageUrl: string;
  readonly profileLinks: readonly AuthorProfileLink[];
}

export interface AuthorProfileLink {
  readonly provider: "github" | "linkedin" | "x";
  readonly url: string;
}

export const AUTHORS_PATH = "/authors";

/**
 * The authors currently named in blog frontmatter. Keep this list limited to
 * identities that already have a matching public profile URL in the content.
 * The records are in `authors.json`, which is also the inventory of the
 * routes below `/authors` (`src/i18n/routes.mjs`). The biography of each
 * record is the entry of its slug in the string set.
 */
export const AUTHOR_PROFILES: readonly AuthorProfile[] = records.map(
  ({ slug, name, externalUrl, imageUrl, profileLinks }) => ({
    slug,
    name,
    bio: strings[slug as keyof typeof strings].bio,
    externalUrl,
    imageUrl: reachableImageSrc(imageUrl),
    profileLinks: profileLinks as AuthorProfileLink[],
  }),
);

export function authorPageUrl(author: AuthorProfile): string {
  return `${AUTHORS_PATH}/${author.slug}`;
}

export function authorPersonId(author: AuthorProfile): string {
  return schemaId(authorPageUrl(author), "person");
}

export function findAuthorProfile(
  name: string | null,
  externalUrl: string | null,
): AuthorProfile | null {
  if (!name || !externalUrl) {
    return null;
  }

  return (
    AUTHOR_PROFILES.find(
      (author) => author.name === name && author.externalUrl === externalUrl,
    ) ?? null
  );
}

export function createAuthorPersonNode(author: AuthorProfile): JsonLdNode {
  return {
    "@type": "Person",
    "@id": authorPersonId(author),
    name: author.name,
    description: author.bio,
    url: canonicalUrl(authorPageUrl(author)),
    ...(author.imageUrl === IMAGE_PLACEHOLDER_SRC
      ? {}
      : { image: toAbsoluteUrl(author.imageUrl) }),
    sameAs: author.profileLinks.map(({ url }) => url),
  };
}
